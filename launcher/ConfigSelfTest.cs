using System.IO;
using System.Text;

namespace CodexLauncher;

/// <summary>
/// 配置读写的往返自检。
///
/// 目的：证明管理器只改目标 provider 段，config.toml 里其余的
/// MCP、plugins、hooks、marketplaces、projects 等段一个字节都不动。
///
/// 三步：
///   1. 加载后原样保存 → 文件必须逐字节相同
///   2. 改一个 provider 的字段 → 只有那一段变化
///   3. 新建一个 provider → 只在末尾追加
///
/// 全程在临时副本上做，不碰真实配置。
/// </summary>
public static class ConfigSelfTest
{
    public static int Run(string sourceFile, TextWriter log)
    {
        if (!File.Exists(sourceFile))
        {
            log.WriteLine($"源文件不存在: {sourceFile}");
            return 2;
        }

        var tempDir = Path.Combine(Path.GetTempPath(), "codex-launcher-selftest-" + Guid.NewGuid().ToString("n")[..8]);
        Directory.CreateDirectory(tempDir);
        var work = Path.Combine(tempDir, "config.toml");
        File.Copy(sourceFile, work, true);

        var original = File.ReadAllText(sourceFile, Encoding.UTF8);
        var failures = 0;

        log.WriteLine($"源文件  : {sourceFile}");
        log.WriteLine($"工作副本: {work}");
        log.WriteLine(new string('-', 60));

        // ---- 0. URL → provider id/name 推导（纯函数，不碰文件）----
        foreach (var (url, wantId) in new[]
                 {
                     ("https://api.commandcode.ai/provider/v1", "commandcode"),
                     ("https://opencode.ai/inference/go/openai/v1", "opencode"),
                     ("https://api.anthropic.com/v1", "anthropic"),
                 })
        {
            var g = ModelDiscovery.SuggestFromUrl(url);
            if (g == null)
            {
                failures++;
                log.WriteLine($"[0] 从 {url} 推不出 ID");
            }
            else if (!g.Value.Id.Equals(wantId, StringComparison.OrdinalIgnoreCase))
            {
                failures++;
                log.WriteLine($"[0] 从 {url} 推出 {g.Value.Id}，期望 {wantId}");
            }
        }
        if (ModelDiscovery.SuggestFromUrl("not a url") != null)
        {
            failures++;
            log.WriteLine("[0] 非法 URL 不应推出 ID");
        }
        log.WriteLine("[0] URL 推导 ID：通过");

        // ---- 1. 原样往返 ----
        var store = new ProviderStore(work);
        store.Save();
        var roundTrip = File.ReadAllText(work, Encoding.UTF8);
        if (roundTrip == original)
        {
            log.WriteLine("[1] 原样往返：逐字节一致");
        }
        else
        {
            failures++;
            log.WriteLine("[1] 原样往返：不一致");
            LogDiff(original, roundTrip, log);
        }

        // ---- 2. 改一个 provider ----
        File.WriteAllText(work, original, new UTF8Encoding(false));
        store = new ProviderStore(work);
        var target = store.Providers.FirstOrDefault();
        if (target == null)
        {
            log.WriteLine("[2] 跳过：文件里没有 provider 段");
        }
        else
        {
            var oldName = target.Name;
            var newName = oldName + " (selftest)";
            target.Name = newName;
            target.Changed["name"] = $"name = {ProviderStore.Esc(newName)}";
            target.IsDirty = true;
            store.Save();

            var after = File.ReadAllText(work, Encoding.UTF8);
            log.WriteLine($"[2] 改 provider \"{target.Id}\" 的 name");

            if (after == original)
            {
                failures++;
                log.WriteLine("    意外：文件没有变化，改动没写进去");
            }
            else if (after == original.Replace($"name = \"{oldName}\"", $"name = \"{newName}\""))
            {
                log.WriteLine("    只有目标那一行变化，其余（含 http_headers、注释）原样保留");
            }
            else
            {
                failures++;
                log.WriteLine("    意外：除目标字段外还有别的变化");
                LogDiff(original, after, log);
            }
        }

        // ---- 3. 新增 provider ----
        File.WriteAllText(work, original, new UTF8Encoding(false));
        store = new ProviderStore(work);
        var beforeCount = store.Providers.Count;
        var fresh = store.AddNew("selftest-provider");
        fresh.Name = "SelfTest";
        fresh.BaseUrl = "https://example.invalid/v1";
        fresh.CatalogUrl = "https://example.invalid/v1/models";
        fresh.BearerToken = "sk-selftest-token";
        fresh.IsDirty = true;
        store.Save();

        var added = File.ReadAllText(work, Encoding.UTF8);
        if (added.StartsWith(original.TrimEnd('\r', '\n')))
        {
            log.WriteLine($"[3] 新增 provider：原内容前缀未被破坏（{beforeCount} → {beforeCount + 1}）");
        }
        else
        {
            failures++;
            log.WriteLine("[3] 新增 provider：原内容被改动了");
            LogDiff(original, added, log);
        }

        // 新增段必须把每个要落盘的字段都写出来。RenderProvider 不读 Changed 字典，
        // 漏字段不会报错、只会在下次启动时表现为“配置丢了”，所以这里逐项断言。
        var freshBlock = added[added.LastIndexOf("[model_providers.selftest-provider]", StringComparison.Ordinal)..];
        foreach (var (key, want) in new[]
                 {
                     ("name", "SelfTest"),
                     ("base_url", "https://example.invalid/v1"),
                     ("wire_api", "responses"),
                     ("model_catalog_url", "https://example.invalid/v1/models"),
                     ("experimental_bearer_token", "sk-selftest-token"),
                 })
        {
            var line = freshBlock.Split('\n')
                .Select(l => l.Trim())
                .FirstOrDefault(l => l.StartsWith(key + " ", StringComparison.Ordinal) ||
                                     l.StartsWith(key + "=", StringComparison.Ordinal));
            if (line == null)
            {
                failures++;
                log.WriteLine($"[3] 新增段缺少字段 {key}");
            }
            else if (!line.Contains(want, StringComparison.Ordinal))
            {
                failures++;
                log.WriteLine($"[3] 新增段字段 {key} 的值不对：{line}");
            }
        }

        // ---- 4. 删除一个 provider ----
        File.WriteAllText(work, original, new UTF8Encoding(false));
        store = new ProviderStore(work);
        var toDelete = store.Providers.FirstOrDefault();
        if (toDelete == null)
        {
            log.WriteLine("[4] 跳过：文件里没有 provider 段");
        }
        else
        {
            var beforeText = File.ReadAllText(work, Encoding.UTF8);
            var segmentStart = toDelete.StartLine;
            var segmentEnd = toDelete.EndLine;
            store.Remove(toDelete);
            store.Save();

            var deleted = File.ReadAllText(work, Encoding.UTF8);
            // 目标段必须消失，其他内容必须逐行保留
            var la = beforeText.Replace("\r\n", "\n").Split('\n').ToList();
            var lb = deleted.Replace("\r\n", "\n").Split('\n').ToList();
            var removed = la.Skip(segmentStart).Take(segmentEnd - segmentStart + 1).ToList();
            var survives = !deleted.Contains($"[model_providers.{toDelete.Id}]");
            var restIntact = true;
            var keep = la.Take(segmentStart).Concat(la.Skip(segmentEnd + 1)).ToList();
            if (keep.Count != lb.Count) { restIntact = false; }
            else
            {
                for (int i = 0; i < keep.Count; i++)
                    if (keep[i] != lb[i]) { restIntact = false; break; }
            }

            if (survives && restIntact)
            {
                log.WriteLine($"[4] 删除 provider \"{toDelete.Id}\"：该段已移除（{removed.Count} 行），其余内容逐行不变");
            }
            else
            {
                failures++;
                log.WriteLine($"[4] 删除 provider \"{toDelete.Id}\"：不符预期（段消失={survives}，其余完好={restIntact}）");
                LogDiff(beforeText, deleted, log);
            }
        }

        // ---- [5] 思考挡位：解析、判定、补全 ----
        {
            // a) DeepSeek 格式的 effort 要能翻译成 Codex 的 supported_reasoning_levels
            var dsNode = System.Text.Json.Nodes.JsonNode.Parse("""
                {"id":"deepseek-flash","object":"model",
                 "effort":{"supported_levels":["low","high","max"],"default_level":"high"}}
                """) as System.Text.Json.Nodes.JsonObject;
            var (lv, def) = ModelDiscovery.ParseReasoningLevels(dsNode!);
            var levelsOk = lv?["supported_reasoning_levels"] is System.Text.Json.Nodes.JsonArray a5
                           && a5.Count == 3 && def == "high";
            log.WriteLine($"[5a] DeepSeek 的 effort 翻译成 Codex 挡位：{(levelsOk ? "通过（low/high/max，默认 high）" : "不符预期")}");
            if (!levelsOk) failures++;

            // b) 只给 id 的端点（apigoto）应当解析不出挡位，不能瞎猜
            var bare = System.Text.Json.Nodes.JsonNode.Parse("""{"id":"gpt-6.2-sol","object":"model","created":1,"owned_by":"x"}""") as System.Text.Json.Nodes.JsonObject;
            var (lv2, def2) = ModelDiscovery.ParseReasoningLevels(bare!);
            var bareOk = lv2 == null && def2 == null;
            log.WriteLine($"[5b] 不带挡位信息的端点不瞎猜：{(bareOk ? "通过" : "不符预期")}");
            if (!bareOk) failures++;

            // c) 判定标准：有数组但缺 default 也算缺
            var m1 = new ModelCatalog.Model { Node = System.Text.Json.Nodes.JsonNode.Parse("""
                {"slug":"p/x","supported_reasoning_levels":[{"effort":"low"},{"effort":"high"}]}
                """) as System.Text.Json.Nodes.JsonObject ?? new() };
            var m2 = new ModelCatalog.Model { Node = System.Text.Json.Nodes.JsonNode.Parse("""
                {"slug":"p/y","default_reasoning_level":"high","supported_reasoning_levels":[{"effort":"low"},{"effort":"high"}]}
                """) as System.Text.Json.Nodes.JsonObject ?? new() };
            var miss1 = !ModelCatalog.HasReasoningLevels(m1);
            var has2 = ModelCatalog.HasReasoningLevels(m2);
            var judgeOk = miss1 && has2;
            log.WriteLine($"[5c] 缺 default 也算缺挡位、齐全的判定为有：{(judgeOk ? "通过" : $"不符预期（缺={miss1} 有={has2}）")}");
            if (!judgeOk) failures++;
        }

        // ---- 收尾：报告各段数量 ----
        log.WriteLine(new string('-', 60));
        store = new ProviderStore(sourceFile);
        var sectionNames = store.Lines
            .Where(l => l.TrimStart().StartsWith('['))
            .Select(l => l.Trim())
            .ToList();
        var providers = sectionNames.Count(s => s.StartsWith("[model_providers."));
        var others = sectionNames.Count - providers;
        log.WriteLine($"源文件段总数 {sectionNames.Count}：provider {providers} 个，其他 {others} 个");
        log.WriteLine("    其他段（不被管理器触碰）:");
        foreach (var s in sectionNames.Where(s => !s.StartsWith("[model_providers.")).Take(30))
            log.WriteLine("      " + s);

        log.WriteLine(new string('-', 60));
        log.WriteLine(failures == 0 ? "结论：通过，配置读写不会破坏其他内容" : $"结论：{failures} 项失败");

        try { Directory.Delete(tempDir, true); } catch { }
        return failures == 0 ? 0 : 1;
    }

    /// <summary>逐行比较，列出原文与结果不同的行号（1 基）</summary>
    static List<int> ChangedLineNumbers(string a, string b)
    {
        var la = a.Replace("\r\n", "\n").Split('\n');
        var lb = b.Replace("\r\n", "\n").Split('\n');
        var result = new List<int>();
        var max = Math.Max(la.Length, lb.Length);
        for (int i = 0; i < max; i++)
        {
            var x = i < la.Length ? la[i] : "\u0000missing";
            var y = i < lb.Length ? lb[i] : "\u0000missing";
            if (x != y) result.Add(i + 1);
        }
        return result;
    }

    static void LogDiff(string a, string b, TextWriter log)
    {
        var la = a.Replace("\r\n", "\n").Split('\n');
        var lb = b.Replace("\r\n", "\n").Split('\n');
        log.WriteLine($"    原文 {la.Length} 行 / 结果 {lb.Length} 行");
        var shown = 0;
        for (int i = 0; i < Math.Max(la.Length, lb.Length) && shown < 12; i++)
        {
            var x = i < la.Length ? la[i] : "<无>";
            var y = i < lb.Length ? lb[i] : "<无>";
            if (x == y) continue;
            log.WriteLine($"    行 {i + 1}:");
            log.WriteLine($"      - {Trunc(x)}");
            log.WriteLine($"      + {Trunc(y)}");
            shown++;
        }
    }

    static string Trunc(string s) => s.Length <= 100 ? s : s[..100] + "…";
}
