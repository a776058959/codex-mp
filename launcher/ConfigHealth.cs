using System.IO;

namespace CodexLauncher;

/// <summary>
/// 配置一致性检查。管的是那种「文件语法没错、Codex 也不报错，但行为会错」的情况。
///
/// 关于 model 前缀与 model_provider 不一致这件事，判据变过两次，现在是：
///
///   * 原版内核：model_provider 是唯一的供应商来源，前缀写了别的只会误导。
///     那时不一致确实是问题，会让重启后供应商选项消失。
///
///   * 我们的多 provider 内核（retarget_from_slug 之后）：每次请求都按 slug 前缀
///     重新解析供应商并设 override，model_provider 只在"还没有任何请求"时起作用。
///     所以 model="deepseek/xxx" + model_provider="apigoto" 是完全能用的，
///     apigoto 只是新会话建好前的占位。**不再报错，只作说明。**
///
/// 真正还会出事的只有两条：model_provider 指向的段不存在，
/// 以及 model 指向的模型不在清单里。
/// </summary>
public static class ConfigHealth
{
    public sealed class Issue
    {
        // 必须是属性：WPF 数据绑定只认属性，用字段会渲染成空白
        public string Title { get; set; } = "";
        public string Detail { get; set; } = "";
        /// <summary>能自动修就给出目标值；null 表示只提醒</summary>
        public string? FixProvider { get; set; }
        /// <summary>提示级别：warn=要处理，info=知道就行</summary>
        public bool IsInfo { get; set; }

        /// <summary>标题颜色。WPF 绑定只认属性，且要能把 brush 直接给 Foreground。</summary>
        public System.Windows.Media.Brush TitleBrush =>
            IsInfo
                ? System.Windows.Media.Brushes.Gray
                : new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(0xC8, 0x8A, 0x2E));
    }

    public static List<Issue> Check(ProviderStore store)
    {
        var issues = new List<Issue>();

        store.TopLevel.TryGetValue("model", out var model);
        store.TopLevel.TryGetValue("model_provider", out var provider);
        model ??= "";
        provider ??= "";

        if (model.Length == 0 && provider.Length == 0) return issues;

        var slash = model.IndexOf('/');
        var modelPrefix = slash > 0 ? model[..slash] : "";

        // 1. 模型前缀与默认 provider 不一致 —— 多 provider 内核下不再有害，只说明
        if (modelPrefix.Length > 0 && provider.Length > 0 &&
            !modelPrefix.Equals(provider, StringComparison.OrdinalIgnoreCase))
        {
            issues.Add(new Issue
            {
                Title = "默认模型与默认供应商不同",
                Detail = $"model = \"{model}\"，前缀是 {modelPrefix}；model_provider = \"{provider}\"。\n" +
                         "这不算错：切换模型时按模型前缀决定走哪家，model_provider 只在还没有请求时兜底。" +
                         "新会话默认用哪个模型，看的是 model 这一行。",
                FixProvider = null,
                IsInfo = true,
            });
        }

        // 2. 默认 provider 在配置里不存在（openai 是内置的，不算错）
        if (provider.Length > 0 &&
            !provider.Equals("openai", StringComparison.OrdinalIgnoreCase) &&
            store.Find(provider) == null)
        {
            var suggest = store.Providers
                .FirstOrDefault(p => modelPrefix.Length > 0 &&
                                     p.Id.Equals(modelPrefix, StringComparison.OrdinalIgnoreCase))?.Id
                ?? store.Providers.FirstOrDefault()?.Id;

            issues.Add(new Issue
            {
                Title = "默认供应商在配置里不存在",
                Detail = $"model_provider = \"{provider}\"，但 config.toml 里没有 [model_providers.{provider}]。\n" +
                         $"当前可用的供应商：{string.Join("、", store.Providers.Select(p => p.Id))}",
                FixProvider = suggest,
            });
        }

        // 3. 模型清单里找不到默认模型
        var catalogPath = store.TopLevel.TryGetValue("model_catalog_json", out var cp) ? cp : "";
        if (model.Length > 0 && catalogPath.Length > 0)
        {
            try
            {
                var expanded = Environment.ExpandEnvironmentVariables(catalogPath);
                if (File.Exists(expanded))
                {
                    var cat = new ModelCatalog(expanded);
                    if (string.IsNullOrEmpty(cat.LoadError) &&
                        !cat.Models.Any(m => m.Slug.Equals(model, StringComparison.OrdinalIgnoreCase)))
                    {
                        issues.Add(new Issue
                        {
                            Title = "默认模型不在模型清单里",
                            Detail = $"model = \"{model}\"，但清单 {Path.GetFileName(expanded)} 里没有这个 slug。\n" +
                                     "启动后可能回落到内置模型。",
                            FixProvider = null,
                        });
                    }
                }
            }
            catch { /* 清单读不了不算致命，跳过 */ }
        }

        return issues;
    }

    /// <summary>把 model_provider 改成指定值；会先备份</summary>
    public static void SetProvider(ProviderStore store, string providerId)
    {
        var lines = new List<string>(store.Lines);
        var replaced = false;
        for (int i = 0; i < lines.Count; i++)
        {
            if (lines[i].TrimStart().StartsWith("model_provider", StringComparison.OrdinalIgnoreCase))
            {
                lines[i] = $"model_provider = {ProviderStore.Esc(providerId)}";
                replaced = true;
                break;
            }
        }
        if (!replaced) lines.Insert(0, $"model_provider = {ProviderStore.Esc(providerId)}");

        var text = string.Join(store.Newline, lines);
        if (store.TrailingNewline) text += store.Newline;

        if (File.Exists(store.FilePath))
            File.Copy(store.FilePath, store.FilePath + ".bak-health-" + DateTime.Now.ToString("HHmmss"), true);

        File.WriteAllText(store.FilePath, text, new System.Text.UTF8Encoding(false));
    }
}
