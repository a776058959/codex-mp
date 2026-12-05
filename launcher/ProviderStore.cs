using System.IO;
using System.Text;

namespace CodexLauncher;

/// <summary>
/// 解析 config.toml 里的 [model_providers.*] 段。
/// 只做「段级」读写，不完整解析 TOML——这样文件里其他内容原样保留，
/// 不会被序列化器重排、丢注释或改引号风格。
/// </summary>
public sealed class ProviderStore
{
    public sealed class Provider
    {
        // 这些必须是属性，不能是字段——WPF 数据绑定只认属性。
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string BaseUrl { get; set; } = "";
        public string WireApi { get; set; } = "responses";
        public string CatalogUrl { get; set; } = "";
        public string AuthCommand { get; set; } = "";
        /// <summary>experimental_bearer_token：直连用的 Bearer</summary>
        public string BearerToken { get; set; } = "";
        /// <summary>该段在原文里的起始行（含 [model_providers.x] 标题行）</summary>
        public int StartLine { get; set; }
        public int EndLine { get; set; }
        /// <summary>原始行，未修改时原样写回</summary>
        public List<string> RawLines { get; set; } = new();
        public bool IsDirty { get; set; }
        /// <summary>标记删除；Save 时按行重建并跳过它</summary>
        public bool IsDeleted { get; set; }

        /// <summary>
        /// 待写入的改动：键 → 完整的 "key = value" 行文本。
        /// Save 时就地替换同名键的那一行，段里其他行（http_headers、注释等）一律不动。
        /// 早先版本整段重建，会丢掉不认识的键——自检实测丢了 http_headers。
        /// </summary>
        public Dictionary<string, string> Changed { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>把改动合并进原始行；不认识的键原样保留</summary>
        public List<string> MergeLines()
        {
            var lines = new List<string>(RawLines);
            foreach (var kv in Changed)
            {
                var key = kv.Key;
                var newLine = kv.Value;
                var replaced = false;
                for (int i = 0; i < lines.Count; i++)
                {
                    var t = lines[i].TrimStart();
                    if (t.Length == 0 || t[0] == '#') continue;
                    var eq = t.IndexOf('=');
                    if (eq <= 0) continue;
                    if (!t[..eq].Trim().Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
                    // 保留原缩进
                    var indent = lines[i][..(lines[i].Length - t.Length)];
                    lines[i] = indent + newLine;
                    replaced = true;
                    break;
                }
                if (!replaced) lines.Add(newLine);
            }
            return lines;
        }

        public override string ToString() => string.IsNullOrEmpty(Name) ? Id : $"{Name} ({Id})";
    }

    public string FilePath { get; }
    public List<string> Lines { get; private set; } = new();
    public List<Provider> Providers { get; } = new();
    /// <summary>文件顶层的 model_provider / model_catalog_json 等键</summary>
    public Dictionary<string, string> TopLevel { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>原文件的行尾符。保存时按原样写回，不把 LF 改成 CRLF。</summary>
    string _newline = "\r\n";
    /// <summary>原文件末尾是否有换行。有就保留，没有就不加。</summary>
    bool _trailingNewline;

    public string Newline => _newline;
    public bool TrailingNewline => _trailingNewline;

    public ProviderStore(string filePath)
    {
        FilePath = filePath;
        Load();
    }

    public void Load()
    {
        Providers.Clear();
        TopLevel.Clear();
        _deleted.Clear();
        if (!File.Exists(FilePath))
        {
            Lines = new List<string>();
            return;
        }

        // 按原样读取，记住行尾符与末尾换行，保存时逐字节还原未改动部分
        var raw = File.ReadAllText(FilePath, Encoding.UTF8);
        _newline = raw.Contains("\r\n") ? "\r\n" : "\n";
        var normalized = raw.Replace("\r\n", "\n");
        _trailingNewline = normalized.EndsWith('\n');
        var parts = normalized.Split('\n').ToList();
        if (_trailingNewline && parts.Count > 0 && parts[^1].Length == 0)
            parts.RemoveAt(parts.Count - 1);
        Lines = parts;

        Provider? cur = null;
        bool inTop = true;

        for (int i = 0; i < Lines.Count; i++)
        {
            var line = Lines[i];
            var trimmed = line.Trim();

            if (trimmed.StartsWith("[model_providers.", StringComparison.OrdinalIgnoreCase))
            {
                // 收尾上一段
                if (cur != null)
                {
                    cur.EndLine = TrimTrailingBlank(Lines, cur.StartLine, i - 1);
                    Providers.Add(cur);
                }
                var start = trimmed.IndexOf('.') + 1;
                var end = trimmed.IndexOf(']');
                cur = new Provider
                {
                    Id = end > start ? trimmed[start..end].Trim('"', '\'', ' ') : "",
                    StartLine = i,
                };
                cur.RawLines.Add(line);
                inTop = false;
                continue;
            }

            if (trimmed.StartsWith('['))
            {
                // 其他段的开始
                if (cur != null)
                {
                    cur.EndLine = TrimTrailingBlank(Lines, cur.StartLine, i - 1);
                    Providers.Add(cur);
                    cur = null;
                }
                inTop = false;
                continue;
            }

            if (cur != null)
            {
                cur.RawLines.Add(line);
                ParseProviderKeyValue(cur, trimmed);
            }
            else if (inTop)
            {
                ParseTopLevel(trimmed);
            }
        }

        if (cur != null)
        {
            cur.EndLine = TrimTrailingBlank(Lines, cur.StartLine, Lines.Count - 1);
            Providers.Add(cur);
        }
    }

    static int TrimTrailingBlank(List<string> lines, int start, int end)
    {
        while (end > start && string.IsNullOrWhiteSpace(lines[end])) end--;
        return end;
    }

    static void ParseProviderKeyValue(Provider p, string trimmed)
    {
        if (trimmed.Length == 0 || trimmed.StartsWith('#')) return;
        var eq = trimmed.IndexOf('=');
        if (eq <= 0) return;
        var key = trimmed[..eq].Trim();
        var val = Unquote(trimmed[(eq + 1)..].Trim());
        switch (key.ToLowerInvariant())
        {
            case "name": p.Name = val; break;
            case "base_url": p.BaseUrl = val; break;
            case "wire_api": p.WireApi = val; break;
            case "model_catalog_url": p.CatalogUrl = val; break;
            case "auth": p.AuthCommand = val; break;
            case "experimental_bearer_token": p.BearerToken = val; break;
        }
    }

    void ParseTopLevel(string trimmed)
    {
        if (trimmed.Length == 0 || trimmed.StartsWith('#')) return;
        var eq = trimmed.IndexOf('=');
        if (eq <= 0) return;
        TopLevel[trimmed[..eq].Trim()] = Unquote(trimmed[(eq + 1)..].Trim());
    }

    /// <summary>去掉首尾引号（单双都算），保留内部内容</summary>
    public static string Unquote(string s)
    {
        if (s.Length >= 2 && ((s[0] == '"' && s[^1] == '"') || (s[0] == '\'' && s[^1] == '\'')))
            return s[1..^1];
        return s;
    }

    public Provider? Find(string id) =>
        Providers.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// 生成一个新的 provider 段文本。刻意用 TOML 的双引号字符串并把反斜杠转义，
    /// 这样 Windows 路径（auth.command）不会破坏语法。
    /// </summary>
    public static List<string> RenderProvider(Provider p)
    {
        // 新增提供商走这条路径，它不读 Changed 字典（那是 MergeLines 用的），
        // 所以每个要落盘的字段都必须在这里显式写一遍，漏一个就丢一个。
        var displayName = string.IsNullOrEmpty(p.Name) ? p.Id : p.Name;
        var lines = new List<string>
        {
            "",
            $"# {displayName}（由 Codex Launcher 管理）",
            $"[model_providers.{p.Id}]",
            $"name = {Esc(displayName)}",
            $"base_url = {Esc(p.BaseUrl)}",
            $"wire_api = {Esc(string.IsNullOrEmpty(p.WireApi) ? "responses" : p.WireApi)}",
        };
        if (!string.IsNullOrEmpty(p.CatalogUrl))
            lines.Add($"model_catalog_url = {Esc(p.CatalogUrl)}");
        if (!string.IsNullOrEmpty(p.AuthCommand))
            lines.Add($"auth = {p.AuthCommand}");
        if (!string.IsNullOrEmpty(p.BearerToken))
            lines.Add($"experimental_bearer_token = {Esc(p.BearerToken)}");
        return lines;
    }

    /// <summary>TOML 基本字符串：转义反斜杠与引号</summary>
    public static string Esc(string s) =>
        "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    /// <summary>把当前内存状态写回文件；先备份原文件</summary>
    /// <summary>
    /// 写一个顶层键（段头之前的那种）。有就替换那一行，没有就插到最前面。
    /// 只碰顶层，绝不进 [xxx] 段里面。会先备份。
    /// </summary>
    public void SetTopLevel(string key, string rawValue, bool backup = true)
    {
        var lines = new List<string>(Lines);
        var target = $"{key} = {rawValue}";
        var replaced = false;

        for (int i = 0; i < lines.Count; i++)
        {
            var t = lines[i].TrimStart();
            if (t.StartsWith('[')) break;            // 到达第一个段头，停止
            if (t.Length == 0 || t.StartsWith('#')) continue;

            var eq = t.IndexOf('=');
            if (eq <= 0) continue;
            if (!t[..eq].Trim().Equals(key, StringComparison.OrdinalIgnoreCase)) continue;

            lines[i] = target;
            replaced = true;
            break;
        }

        if (!replaced) lines.Insert(0, target);

        var text = string.Join(_newline, lines);
        if (_trailingNewline) text += _newline;

        if (backup && File.Exists(FilePath))
            File.Copy(FilePath, FilePath + ".bak-set-" + DateTime.Now.ToString("HHmmss"), true);

        File.WriteAllText(FilePath, text, new UTF8Encoding(false));
    }

    public void Save()
    {
        var dir = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        if (File.Exists(FilePath))
        {
            var bak = FilePath + ".bak-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
            File.Copy(FilePath, bak, overwrite: true);
        }

        // 被标记删除的段：记下它们覆盖的行区间，重建时跳过
        var deletedSpans = _deleted.Select(p => (p.StartLine, p.EndLine)).ToList();

        var output = new List<string>();
        int i = 0;
        while (i < Lines.Count)
        {
            // 落在删除区间内 → 整段跳过
            var span = deletedSpans.FirstOrDefault(s => i >= s.StartLine && i <= s.EndLine);
            if (span != default && i >= span.StartLine && i <= span.EndLine)
            {
                i = span.EndLine + 1;
                continue;
            }

            var line = Lines[i];
            var trimmed = line.Trim();
            if (trimmed.StartsWith("[model_providers.", StringComparison.OrdinalIgnoreCase))
            {
                var match = Providers.FirstOrDefault(p => p.StartLine == i);
                if (match != null)
                {
                    // 修改过就就地合并改动，没修改直接原样输出
                    output.AddRange(match.IsDirty ? match.MergeLines() : match.RawLines);
                    i = match.EndLine + 1;
                    continue;
                }
            }
            output.Add(line);
            i++;
        }

        // 新增的 provider（StartLine == -1）追加到末尾
        foreach (var fresh in Providers.Where(p => p.StartLine < 0))
            output.AddRange(RenderProvider(fresh));

        // 段内键改写：不在 [model_providers.*] 里、但需要就地改的字段
        // （目前只有 [desktop] enabled-reasoning-efforts）。做法是先在输出里定位段头，
        // 找到同名键就替换那一行，找不到就插到段头之后第一行。
        foreach (var kv in _sectionKeys)
        {
            var (section, key, rendered) = (kv.Value.Section, kv.Value.Key, kv.Value.Line);
            var header = "[" + section + "]";
            var headerIdx = output.FindIndex(l => l.Trim().Equals(header, StringComparison.OrdinalIgnoreCase));
            if (headerIdx < 0)
            {
                // 段不存在：追加到末尾（段头 + 一行）
                output.Add("");
                output.Add(header);
                output.Add(rendered);
                continue;
            }

            // 段尾：下一个段头之前
            var endIdx = output.Count;
            for (int j = headerIdx + 1; j < output.Count; j++)
                if (output[j].TrimStart().StartsWith('[')) { endIdx = j; break; }

            var keyPattern = key + " =";
            var found = -1;
            for (int j = headerIdx + 1; j < endIdx; j++)
            {
                var t = output[j].TrimStart();
                if (t.StartsWith(keyPattern, StringComparison.Ordinal) ||
                    t.StartsWith(key + "=", StringComparison.Ordinal))
                { found = j; break; }
            }

            if (found >= 0) output[found] = rendered;
            else output.Insert(headerIdx + 1, rendered);
        }

        // 用原文件的行尾符与末尾换行写回，未改动部分保持逐字节一致
        var text = string.Join(_newline, output);
        if (_trailingNewline) text += _newline;
        File.WriteAllText(FilePath, text, new UTF8Encoding(false));
        _sectionKeys.Clear();
    }

    /// <summary>
    /// 段内键改写。不在 [model_providers.*] 里、又需要就地修改的字段走这条
    /// （例如 [desktop] 的 enabled-reasoning-efforts）。
    /// 只改那一行，段的其余内容和注释原样保留。
    /// </summary>
    public void SetSectionKey(string section, string key, string renderedValue)
    {
        _sectionKeys[(section + "." + key).ToLowerInvariant()] = (section, key, key + " = " + renderedValue);
    }

    /// <summary>读段内某个键的原始值（未渲染，含方括号/引号），没有返回空</summary>
    public string GetSectionKey(string section, string key)
    {
        var want = "[" + section + "]";
        int header = -1;
        for (int i = 0; i < Lines.Count; i++)
            if (Lines[i].Trim().Equals(want, StringComparison.OrdinalIgnoreCase)) { header = i; break; }
        if (header < 0) return "";

        for (int i = header + 1; i < Lines.Count; i++)
        {
            var t = Lines[i].Trim();
            if (t.StartsWith('[')) break;
            if (t.StartsWith(key + " =", StringComparison.Ordinal) || t.StartsWith(key + "=", StringComparison.Ordinal))
            {
                var eq = t.IndexOf('=');
                return eq >= 0 ? t[(eq + 1)..].Trim() : "";
            }
        }
        return "";
    }

    /// <summary>某个段是否存在</summary>
    public bool HasSection(string section)
        => Lines.Any(l => l.Trim().Equals("[" + section + "]", StringComparison.OrdinalIgnoreCase));

    /// <summary>被标记删除的段（Save 时用，Load 后清空）</summary>
    readonly List<Provider> _deleted = new();

    /// <summary>待写入的段内键（key = "段名.键名" 小写），Save 时统一处理</summary>
    readonly Dictionary<string, (string Section, string Key, string Line)> _sectionKeys = new();

    public Provider AddNew(string id)
    {
        var p = new Provider { Id = id, StartLine = -1, IsDirty = true };
        Providers.Add(p);
        return p;
    }

    /// <summary>
    /// 标记删除。真正从文件里移除发生在 Save 时——那里按行重建，
    /// 跳过被标记的段。不在内存里做行号搬移，那部分容易算错。
    /// </summary>
    public void Remove(Provider p)
    {
        if (p.StartLine >= 0) _deleted.Add(p);
        p.IsDeleted = true;
        Providers.Remove(p);
    }
}
