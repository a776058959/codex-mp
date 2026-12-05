using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CodexLauncher;

/// <summary>
/// 从 provider 在线拉取可用模型列表。
///
/// 两条路，按优先级：
///   1. model_catalog_url —— Codex 专用端点，返回 {"models":[{slug,display_name,context_window,...}]}，
///      字段齐全，可以整条导入（apigoto 实测可用）
///   2. base_url + "/models" —— OpenAI 标准端点，只返回 id 列表，元数据要靠模板补
///
/// 认证：
///   - experimental_bearer_token 直接当 Bearer
///   - auth.command + auth.args：先跑命令取 token，再当 Bearer
///     命令返回 "Not signed in" 这类文本时直接判失败并把它带给用户看
/// </summary>
public static class ModelDiscovery
{
    public sealed class Fetched
    {
        public string Slug = "";
        public string DisplayName = "";
        public long ContextWindow;
        public long MaxContextWindow;
        /// <summary>从 catalog 端点拿到时保留完整条目，导入时直接用它</summary>
        public JsonObject? FullNode;

        /// <summary>
        /// 上游用自家格式描述的思考挡位，已经翻译成 Codex catalog 的写法。
        /// 拿不到就是 null——那说明这个端点根本没提供挡位信息，需要人工补。
        /// </summary>
        public JsonObject? ReasoningLevels;
        public string? DefaultReasoningLevel;

        public override string ToString() => DisplayName.Length > 0 ? $"{DisplayName}  ({Slug})" : Slug;
    }

    /// <summary>
    /// 各家的 /models 端点用不同格式描述思考挡位，这里统一翻译成 Codex catalog 要的形状：
    /// <code>
    /// "default_reasoning_level": "high",
    /// "supported_reasoning_levels": [
    ///   {"effort":"low","description":"..."},
    ///   {"effort":"high","description":"..."}
    /// ]
    /// </code>
    /// 已知两种上游格式：
    ///   DeepSeek   effort = { "supported_levels": ["low","high","max"], "default_level": "high" }
    ///   Codex 自身 supported_reasoning_levels = [{"effort":...,"description":...}]
    /// apigoto 这类只返回 {id,object,created,owned_by} 的端点没有任何挡位信息，返回 null。
    /// </summary>
    public static (JsonObject? Levels, string? Default) ParseReasoningLevels(JsonObject node)
    {
        // 已经是 Codex catalog 格式：直接用
        if (node["supported_reasoning_levels"] is JsonArray direct && direct.Count > 0)
        {
            var def = node["default_reasoning_level"] is JsonValue dv && dv.TryGetValue<string>(out var ds)
                ? ds
                : null;
            return ((JsonObject)direct.DeepClone() is { } cloned ? new JsonObject { ["supported_reasoning_levels"] = cloned } : null, def);
        }

        // DeepSeek 格式：effort = { supported_levels: [...], default_level: "..." }
        if (node["effort"] is JsonObject effort)
        {
            var levels = new JsonArray();
            if (effort["supported_levels"] is JsonArray sup)
            {
                foreach (var lv in sup)
                {
                    if (lv is JsonValue v && v.TryGetValue<string>(out var name) && name.Length > 0)
                        levels.Add(new JsonObject
                        {
                            ["effort"] = name,
                            ["description"] = DescribeEffort(name),
                        });
                }
            }
            if (levels.Count == 0) return (null, null);

            var def = effort["default_level"] is JsonValue dlv && dlv.TryGetValue<string>(out var dl) ? dl : null;
            return (new JsonObject { ["supported_reasoning_levels"] = levels }, def);
        }

        // 完全没有挡位信息
        return (null, null);
    }

    /// <summary>给挡位配一句人话说明。认不出的档位就给个通用描述，不编造能力。</summary>
    /// <summary>给挡位配一句人话说明。外部也要用，包一层 public 名字。</summary>
    public static string DescribeEffortPublic(string effort) => DescribeEffort(effort);

    static string DescribeEffort(string effort) => effort.ToLowerInvariant() switch
    {
        "none"    => "No extra reasoning",
        "minimal" => "Minimal reasoning",
        "low"     => "Fast responses with lighter reasoning",
        "medium"  => "Balanced reasoning depth",
        "high"    => "Extra high reasoning depth for complex problems",
        "xhigh"   => "Very high reasoning depth",
        "max"     => "Maximum reasoning depth for the hardest problems",
        "ultra"   => "Highest reasoning depth available",
        _         => effort,
    };

    public sealed class Result
    {
        public bool Ok;
        public string Message = "";
        public List<Fetched> Models = new();
        /// <summary>用的是哪个端点</summary>
        public string Endpoint = "";
    }

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    /// <summary>
    /// 从一个 base_url 推导出 provider id 与显示名，省得用户手填。
    ///
    /// 规则：取主机名里最左一段有意义的标签。例如
    ///   https://api.commandcode.ai/provider/v1  →  id=commandcode    name=Commandcode
    ///   https://opencode.ai/inference/go/openai/v1 →  id=opencode    name=Opencode
    ///   https://api.anthropic.com/v1            →  id=anthropic     name=Anthropic
    ///
    /// 会跳过 api / www / v1 / openai 这类无区分度的通用标签。
    /// 推不出来时返回 null，调用方保留用户已填的值。
    /// </summary>
    public static (string Id, string Name)? SuggestFromUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return null;
        var host = uri.Host;
        if (string.IsNullOrEmpty(host)) return null;

        // 常见无区分度标签，从左往右跳过
        var generic = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "api", "www", "v1", "v2", "v3", "openai", "inference", "provider",
            "gateway", "proxy", "completions", "chat",
        };

        var parts = host.Split('.', StringSplitOptions.RemoveEmptyEntries);
        string? pick = null;
        foreach (var raw in parts)
        {
            var p = raw.Trim().ToLowerInvariant();
            if (p.Length == 0) continue;
            if (generic.Contains(p)) continue;
            // 跳过纯数字与常见 TLD
            if (p.All(char.IsDigit)) continue;
            if (p is "com" or "ai" or "net" or "org" or "io" or "cn" or "dev" or "app" or "xyz") continue;
            pick = p;
            break;
        }
        if (pick == null) return null;

        // id 只留字母数字与连字符，供 TOML 段名使用
        var id = new string(pick.Where(c => char.IsLetterOrDigit(c) || c == '-').ToArray());
        if (id.Length == 0) return null;

        var name = char.ToUpperInvariant(id[0]) + id[1..];
        return (id, name);
    }

    public static async Task<Result> FetchAsync(ProviderStore.Provider p)
    {
        var r = new Result();

        var token = ResolveToken(p, out var tokenError);
        if (token == null && tokenError != null)
        {
            r.Message = tokenError;
            return r;
        }

        // 候选端点：先 catalog，再标准 /models
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(p.CatalogUrl)) candidates.Add(p.CatalogUrl);
        if (!string.IsNullOrWhiteSpace(p.BaseUrl))
            candidates.Add(p.BaseUrl.TrimEnd('/') + "/models");

        if (candidates.Count == 0)
        {
            r.Message = "该提供商没有配置 base_url 或 model_catalog_url";
            return r;
        }

        var errors = new List<string>();
        foreach (var url in candidates)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                if (!string.IsNullOrEmpty(token))
                    req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
                req.Headers.TryAddWithoutValidation("User-Agent", "CodexLauncher/1.0");

                using var resp = await Http.SendAsync(req).ConfigureAwait(false);
                var body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);

                if (!resp.IsSuccessStatusCode)
                {
                    errors.Add($"{url} → HTTP {(int)resp.StatusCode} {Snippet(body)}");
                    continue;
                }

                var parsed = Parse(body);
                if (parsed.Count == 0)
                {
                    errors.Add($"{url} → 返回成功但没有解析出模型：{Snippet(body)}");
                    continue;
                }

                r.Ok = true;
                r.Models = parsed;
                r.Endpoint = url;
                r.Message = $"从 {url} 取到 {parsed.Count} 个模型";
                return r;
            }
            catch (Exception ex)
            {
                errors.Add($"{url} → {ex.GetType().Name}: {ex.Message}");
            }
        }

        r.Message = string.Join("\n", errors);
        return r;
    }

    /// <summary>解析两种已知格式；认不出返回空</summary>
    static List<Fetched> Parse(string body)
    {
        var list = new List<Fetched>();
        try
        {
            var node = JsonNode.Parse(body);
            if (node == null) return list;

            // Codex 格式 {"models":[...]}
            if (node["models"] is JsonArray arr)
            {
                foreach (var n in arr)
                {
                    if (n is not JsonObject o) continue;
                    var (lv, def) = ParseReasoningLevels(o);
                    list.Add(new Fetched
                    {
                        Slug = Str(o["slug"]),
                        DisplayName = Str(o["display_name"]),
                        ContextWindow = Num(o["context_window"]),
                        MaxContextWindow = Num(o["max_context_window"]),
                        FullNode = (JsonObject)o.DeepClone(),
                        ReasoningLevels = lv,
                        DefaultReasoningLevel = def,
                    });
                }
                return list;
            }

            // OpenAI 格式 {"data":[{"id":...,"name":...}]}
            // 有些端点（如 commandcode）在 name 里给了可读名，有就用它，别退回 id。
            // 有些（如 DeepSeek）在这个端点额外返回 effort，带思考挡位。
            if (node["data"] is JsonArray data)
            {
                foreach (var n in data)
                {
                    if (n is not JsonObject o) continue;
                    var id = Str(o["id"]);
                    if (id.Length == 0) continue;
                    var name = Str(o["name"]);
                    if (name.Length == 0) name = Str(o["display_name"]);
                    if (name.Length == 0) name = id;
                    var ctx = Num(o["context_length"]);
                    if (ctx == 0) ctx = Num(o["context_window"]);
                    var (lv, def) = ParseReasoningLevels(o);
                    list.Add(new Fetched
                    {
                        Slug = id,
                        DisplayName = name,
                        ContextWindow = ctx,
                        MaxContextWindow = ctx,
                        ReasoningLevels = lv,
                        DefaultReasoningLevel = def,
                    });
                }
                return list;
            }
        }
        catch { /* 解析失败按空处理，上层会把响应片段带出去 */ }
        return list;
    }

    static string Str(JsonNode? n)
    {
        try { return n?.GetValue<string>() ?? ""; } catch { return ""; }
    }

    static long Num(JsonNode? n)
    {
        try { return n?.GetValue<long>() ?? 0; } catch { return 0; }
    }

    static string Snippet(string s) => s.Length <= 160 ? s : s[..160] + "…";

    /// <summary>
    /// 取认证 token。返回 null 且 tokenError 非空表示明确失败；
    /// 两者都为 null 表示该 provider 不需要认证，直接匿名请求。
    /// </summary>
    static string? ResolveToken(ProviderStore.Provider p, out string? tokenError)
    {
        tokenError = null;

        if (!string.IsNullOrWhiteSpace(p.BearerToken))
            return p.BearerToken.Trim();

        var auth = p.AuthCommand.Trim();
        if (auth.Length == 0) return null;

        // auth = { command = "...", args = ["token"], ... } —— 取 command 与 args
        var command = ExtractTomlString(auth, "command");
        if (string.IsNullOrEmpty(command))
        {
            tokenError = "auth 配置里没有可识别的 command";
            return null;
        }
        var args = ExtractTomlStringArray(auth, "args");

        try
        {
            var psi = new ProcessStartInfo(command)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);

            // GUI 进程未必继承到用户级环境变量，而认证 CLI 通常靠它取 key
            // （opencode-console 就是读 OPENCODE_API_KEY）。这里补进去，
            // 否则会误报 "Not signed in"。
            foreach (var name in new[] { "OPENCODE_API_KEY", "OPENAI_API_KEY", "ANTHROPIC_API_KEY", "API_KEY" })
            {
                if (!string.IsNullOrEmpty(psi.Environment.TryGetValue(name, out var cur) ? cur : null))
                    continue;
                var v = Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User)
                        ?? Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.Machine);
                if (!string.IsNullOrWhiteSpace(v)) psi.Environment[name] = v;
            }

            using var proc = Process.Start(psi);
            if (proc == null)
            {
                tokenError = $"无法启动认证命令：{command}";
                return null;
            }
            var outp = proc.StandardOutput.ReadToEnd().Trim();
            var err = proc.StandardError.ReadToEnd().Trim();
            if (!proc.WaitForExit(15000))
            {
                try { proc.Kill(); } catch { }
                tokenError = $"认证命令超时：{Path.GetFileName(command)}";
                return null;
            }

            var text = outp.Length > 0 ? outp : err;
            // 命令把失败原因写在标准输出里（opencode 就是这样），别当成 token
            if (text.Contains(' ') || text.Contains('\n') || text.Length < 16)
            {
                tokenError = $"认证命令没有返回 token：{Snippet(text)}";
                return null;
            }
            return text;
        }
        catch (Exception ex)
        {
            tokenError = $"认证命令执行失败：{ex.Message}";
            return null;
        }
    }

    static string ExtractTomlString(string text, string key)
    {
        var i = text.IndexOf(key, StringComparison.OrdinalIgnoreCase);
        if (i < 0) return "";
        i = text.IndexOf('"', i);
        if (i < 0) return "";
        var j = text.IndexOf('"', i + 1);
        if (j < 0) return "";
        var raw = text[(i + 1)..j];
        return raw.Replace("\\\\", "\\");
    }

    static List<string> ExtractTomlStringArray(string text, string key)
    {
        var result = new List<string>();
        var i = text.IndexOf(key, StringComparison.OrdinalIgnoreCase);
        if (i < 0) return result;
        var open = text.IndexOf('[', i);
        if (open < 0) return result;
        var close = text.IndexOf(']', open);
        if (close < 0) return result;
        var inner = text[(open + 1)..close];
        foreach (var part in inner.Split(','))
        {
            var t = part.Trim();
            if (t.StartsWith('"') && t.EndsWith('"') && t.Length >= 2)
                result.Add(t[1..^1].Replace("\\\\", "\\"));
        }
        return result;
    }
}
