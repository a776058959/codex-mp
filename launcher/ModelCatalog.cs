using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CodexLauncher;

/// <summary>
/// 读写 model_catalog_json 指向的模型清单。
///
/// 真实结构是 {"models":[{...36 个字段...}]}。字段太多，不该让用户全填：
/// 界面只暴露 slug / display_name / description / context_window / max_context_window，
/// 新增时从模板克隆整条再改这几个字段——其余字段原样保留。
/// </summary>
public sealed class ModelCatalog
{
    public sealed class Model
    {
        public JsonObject Node = new();
        public string Slug => Node["slug"]?.GetValue<string>() ?? "";
        public string DisplayName => Node["display_name"]?.GetValue<string>() ?? "";
        public long ContextWindow => Node["context_window"]?.GetValue<long>() ?? 0;
        public long MaxContextWindow => Node["max_context_window"]?.GetValue<long>() ?? 0;
        public int Priority => Node["priority"]?.GetValue<int>() ?? 0;

        /// <summary>列表右侧显示的上下文长度，按 1024 进制折算</summary>
        public string ContextLabel
        {
            get
            {
                var cw = ContextWindow;
                if (cw <= 0) return "";
                if (cw >= 1024 * 1024) return $"{cw / 1024.0 / 1024.0:0.#}M ctx";
                if (cw >= 1024) return $"{cw / 1024}K ctx";
                return $"{cw} ctx";
            }
        }

        /// <summary>slug 里 '/' 之前的部分；没有前缀时返回空</summary>
        public string ProviderPrefix
        {
            get
            {
                var i = Slug.IndexOf('/');
                return i > 0 ? Slug[..i] : "";
            }
        }

        public string BareModel
        {
            get
            {
                var i = Slug.IndexOf('/');
                return i > 0 ? Slug[(i + 1)..] : Slug;
            }
        }

        public override string ToString() => DisplayName.Length > 0 ? DisplayName : Slug;
    }

    public string FilePath { get; }
    public List<Model> Models { get; } = new();
    readonly JsonObject _root = new();
    public string LoadError { get; private set; } = "";

    public ModelCatalog(string filePath)
    {
        FilePath = filePath;
        Load();
    }

    public void Load()
    {
        Models.Clear();
        LoadError = "";
        if (!File.Exists(FilePath))
        {
            _root["models"] = new JsonArray();
            return;
        }
        try
        {
            var text = File.ReadAllText(FilePath, Encoding.UTF8);
            var parsed = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            }) as JsonObject ?? new JsonObject();

            foreach (var kv in parsed) _root[kv.Key] = kv.Value?.DeepClone();

            if (_root["models"] is not JsonArray arr)
            {
                arr = new JsonArray();
                _root["models"] = arr;
            }
            foreach (var n in arr)
            {
                if (n is JsonObject o) Models.Add(new Model { Node = o });
            }
        }
        catch (Exception ex)
        {
            LoadError = ex.Message;
            _root["models"] = new JsonArray();
        }
    }

    /// <summary>同 slug 出现两次会被内核去重掉，界面必须能查出来</summary>
    public List<string> FindDuplicateSlugs() =>
        Models.GroupBy(m => m.Slug, StringComparer.OrdinalIgnoreCase)
              .Where(g => g.Count() > 1)
              .Select(g => g.Key)
              .ToList();

    /// <summary>
    /// 校验。这是管理器最该干的事——今天手工加前缀那次就是因为 slug 缺前缀
    /// 与另一家同名而被去重，界面上看不出任何异常。
    /// </summary>
    public List<string> Validate(IReadOnlyCollection<string> knownProviders)
    {
        var errors = new List<string>();

        foreach (var m in Models)
        {
            if (string.IsNullOrWhiteSpace(m.Slug))
            {
                errors.Add($"[{m.DisplayName}] slug 为空");
                continue;
            }
            if (m.ProviderPrefix.Length == 0)
            {
                errors.Add($"[{m.Slug}] slug 缺少供应商前缀，应为 <provider>/<model>");
            }
            else if (!knownProviders.Contains(m.ProviderPrefix, StringComparer.OrdinalIgnoreCase))
            {
                errors.Add($"[{m.Slug}] 前缀 '{m.ProviderPrefix}' 在 config.toml 里没有对应 provider");
            }
            if (m.ContextWindow > 0 && m.MaxContextWindow > 0 && m.ContextWindow > m.MaxContextWindow)
            {
                errors.Add($"[{m.Slug}] context_window({m.ContextWindow}) 大于 max_context_window({m.MaxContextWindow})");
            }
        }

        foreach (var dup in FindDuplicateSlugs())
            errors.Add($"[{dup}] slug 重复，内核去重会丢弃其中一条");

        return errors;
    }

    /// <summary>
    /// 以 template 为底稿克隆一条新模型，只改身份相关字段。
    /// 其余 30 多个字段原样继承——它们是内核必填项，漏一个就解析失败。
    /// </summary>
    public Model CloneFrom(Model template, string newSlug, string newDisplayName)
    {
        var copy = (JsonObject)template.Node.DeepClone();
        copy["slug"] = newSlug;
        copy["display_name"] = newDisplayName;
        var m = new Model { Node = copy };
        Models.Add(m);
        return m;
    }

    /// <summary>
    /// 把从 provider 在线拉到的模型导入清单。
    /// 有完整条目（catalog 端点返回的）就整条用，否则从模板克隆再补关键字段。
    /// </summary>
    public Model ImportFetched(ModelDiscovery.Fetched fetched, Model? template)
    {
        JsonObject node;
        if (fetched.FullNode != null)
        {
            node = (JsonObject)fetched.FullNode.DeepClone();
            // 端点返回的 slug 不带前缀，导入时必须加，否则会和别家同名模型撞
            node["slug"] = fetched.Slug;
            if (fetched.DisplayName.Length > 0) node["display_name"] = fetched.DisplayName;
            // description 不要沿用上游的：opencode-go 的 catalog 里写死了 "xxx · OpenCode Go"，
            // 换成别的 provider 导入同一模型时会串味。DisplayName 已经是 "模型名 · providerId"，
            // 直接复用，保证 display_name 与 description 里的供应商标识一致。
            if (fetched.DisplayName.Length > 0) node["description"] = fetched.DisplayName;
        }
        else if (template != null)
        {
            node = (JsonObject)template.Node.DeepClone();
            node["slug"] = fetched.Slug;
            node["display_name"] = fetched.DisplayName;
            // 模板可能来自另一个 provider（新 provider 下还没有模型时，取的是整个清单第一条，
            // 通常是 opencode-go）。它的 description 写死了 "· OpenCode Go"，克隆过来就串味。
            // 显示类字段一律用当前模型自己的值覆盖。
            if (fetched.DisplayName.Length > 0) node["description"] = fetched.DisplayName;
            if (fetched.ContextWindow > 0) node["context_window"] = fetched.ContextWindow;
            if (fetched.MaxContextWindow > 0) node["max_context_window"] = fetched.MaxContextWindow;
        }
        else
        {
            // 没有任何底稿，只能填最小的必填集合；内核可能因缺字段拒收，界面上会给出提示
            node = new JsonObject
            {
                ["slug"] = fetched.Slug,
                ["display_name"] = fetched.DisplayName,
                ["description"] = fetched.DisplayName,
                ["context_window"] = fetched.ContextWindow > 0 ? fetched.ContextWindow : 200000,
                ["max_context_window"] = fetched.MaxContextWindow > 0 ? fetched.MaxContextWindow : 200000,
            };
        }

        // 思考挡位：上游给了就以它为准，覆盖掉从 FullNode 或模板继承来的值。
        // 不覆盖会出现两种错：① 模板是别家模型，挡位张冠李戴（比如把 gpt 的 ultra 安到 deepseek 上）；
        // ② 上游端点不返回挡位（apigoto 只给 id/object/created/owned_by），克隆模板又恰好没挡位，
        //    界面上思考挡位选择器整个消失。
        if (fetched.ReasoningLevels != null)
        {
            node.Remove("supported_reasoning_levels");
            node["supported_reasoning_levels"] = (JsonArray)fetched.ReasoningLevels["supported_reasoning_levels"]!.DeepClone();
        }
        if (!string.IsNullOrEmpty(fetched.DefaultReasoningLevel))
        {
            node["default_reasoning_level"] = fetched.DefaultReasoningLevel;
        }
        // 上游没给、模板也没有的情况：按同 provider 的已有模型兜底，还不行就用内置一套。
        // 导入时就把挡位配好，用户不用事后专门去补——这个功能本身不是必改项。
        if (node["supported_reasoning_levels"] is not JsonArray || ((JsonArray)node["supported_reasoning_levels"]!).Count == 0)
        {
            var prefix = fetched.Slug.Contains('/') ? fetched.Slug[..fetched.Slug.IndexOf('/')] : "";
            var sibling = Models.FirstOrDefault(x =>
                x.ProviderPrefix.Equals(prefix, StringComparison.OrdinalIgnoreCase) &&
                x.Node["supported_reasoning_levels"] is JsonArray a && a.Count > 0);

            JsonArray fallback;
            if (sibling != null)
            {
                fallback = (JsonArray)((JsonArray)sibling.Node["supported_reasoning_levels"]!).DeepClone();
            }
            else
            {
                fallback = new JsonArray();
                foreach (var e in new[] { "low", "medium", "high" })
                    fallback.Add(new JsonObject
                    {
                        ["effort"] = e,
                        ["description"] = ModelDiscovery.DescribeEffortPublic(e),
                    });
            }
            node["supported_reasoning_levels"] = fallback;
        }

        if (node["default_reasoning_level"] is not JsonValue || string.IsNullOrEmpty(
                node["default_reasoning_level"] is JsonValue dv2 && dv2.TryGetValue<string>(out var ds2) ? ds2 : null))
        {
            // 有挡位却没默认值：取中间那档，和 Codex 自身 catalog 的取舍一致。
            // 缺 default_reasoning_level 会让内核解析失败，整个模型条目作废。
            if (node["supported_reasoning_levels"] is JsonArray lv && lv.Count > 0)
            {
                var mid = lv[lv.Count / 2] as JsonObject;
                if (mid?["effort"] is JsonValue ev && ev.TryGetValue<string>(out var en) && en.Length > 0)
                    node["default_reasoning_level"] = en;
            }
        }

        var m = new Model { Node = node };
        Models.Add(m);
        return m;
    }

    public void Remove(Model m) => Models.Remove(m);

    /// <summary>
    /// 检查一条模型是否带了可用的思考挡位。
    /// 判定标准就是内核的判定：supported_reasoning_levels 必须是非空数组，
    /// 且 default_reasoning_level 必须是里面某一档。缺任一项，界面上那个挡位选择器就不出现。
    /// </summary>
    public static bool HasReasoningLevels(Model m)
    {
        if (m.Node["supported_reasoning_levels"] is not JsonArray lv || lv.Count == 0) return false;
        var def = m.Node["default_reasoning_level"] is JsonValue dv && dv.TryGetValue<string>(out var ds) ? ds : null;
        if (string.IsNullOrEmpty(def)) return false;
        foreach (var x in lv)
            if (x is JsonObject o && o["effort"] is JsonValue ev && ev.TryGetValue<string>(out var en) && en == def)
                return true;
        return false;
    }

    /// <summary>列出所有缺思考挡位的模型</summary>
    public List<Model> ModelsMissingReasoning() => Models.Where(m => !HasReasoningLevels(m)).ToList();

    /// <summary>
    /// 给缺挡位的模型补一份。挡位从哪来，按可信度排：
    ///   1. 显式传入（从 provider 端点现场拉到的，最准）
    ///   2. 同 provider 下另一个已有挡位的模型（同一家能力一般一致）
    ///   3. 完全不猜——留给调用方决定要不要用通用档位
    /// 返回补成功了几条。
    /// </summary>
    public int FillReasoningLevels(IReadOnlyDictionary<string, (JsonArray Levels, string Default)> known)
    {
        var filled = 0;
        foreach (var m in ModelsMissingReasoning())
        {
            // 1. 直接给到的
            if (known.TryGetValue(m.Slug, out var k))
            {
                m.Node["supported_reasoning_levels"] = (JsonArray)k.Levels.DeepClone();
                m.Node["default_reasoning_level"] = k.Default;
                filled++;
                continue;
            }

            // 2. 同 provider 下找一条有挡位的当参照
            var prefix = m.ProviderPrefix;
            var sibling = Models.FirstOrDefault(x =>
                x != m &&
                x.ProviderPrefix.Equals(prefix, StringComparison.OrdinalIgnoreCase) &&
                HasReasoningLevels(x));
            if (sibling != null)
            {
                m.Node["supported_reasoning_levels"] =
                    (JsonArray)((JsonArray)sibling.Node["supported_reasoning_levels"]!).DeepClone();
                m.Node["default_reasoning_level"] = sibling.Node["default_reasoning_level"]!.DeepClone();
                filled++;
            }
        }
        return filled;
    }

    /// <summary>写入前的最后一步：确保每条都有 slug（缺 slug 的条目内核会整条拒收）</summary>
    public List<string> Validate()
    {
        var errors = new List<string>();
        foreach (var m in Models)
        {
            if (m.Slug.Length == 0) errors.Add("有一条模型没有 slug");
            else if (m.ProviderPrefix.Length == 0) errors.Add($"[{m.Slug}] 缺少供应商前缀，应为 <provider>/<model>");
        }
        return errors;
    }

    /// <summary>
    /// 收集清单里所有模型用到的思考挡位，按出现次数排序。
    /// 这是"从已配置模型里汇总"的本地版本——不需要联网，读现成的 catalog 就够了。
    /// </summary>
    public List<(string Effort, int Count)> CollectEfforts()
    {
        var counter = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in Models)
        {
            if (m.Node["supported_reasoning_levels"] is not JsonArray lv) continue;
            foreach (var x in lv)
                if (x is JsonObject o && o["effort"] is JsonValue ev && ev.TryGetValue<string>(out var en) && en.Length > 0)
                    counter[en] = counter.TryGetValue(en, out var c) ? c + 1 : 1;
        }
        // 次数多的排前面，次数相同按档位高低的常规顺序
        return counter
            .OrderByDescending(kv => kv.Value)
            .ThenBy(kv => EffortRank(kv.Key))
            .Select(kv => (kv.Key, kv.Value))
            .ToList();
    }

    /// <summary>把某个挡位写进所有支持它的模型？不做——这里只给排序用</summary>
    static int EffortRank(string e) => e.ToLowerInvariant() switch
    {
        "none" => 0, "off" => 0, "minimal" => 1, "low" => 2, "medium" => 3,
        "high" => 4, "xhigh" => 5, "max" => 6, "ultra" => 7, "persistent" => 8,
        _ => 99,
    };

    public void Save()
    {
        var dir = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        if (File.Exists(FilePath))
        {
            var bak = FilePath + ".bak-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
            File.Copy(FilePath, bak, overwrite: true);
        }

        var arr = new JsonArray();
        foreach (var m in Models) arr.Add(m.Node.DeepClone());
        _root["models"] = arr;

        var opts = new JsonSerializerOptions
        {
            WriteIndented = true,
            // 不转义中文，否则 display_name 里的汉字会变成 \uXXXX
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        File.WriteAllText(FilePath, _root.ToJsonString(opts), new UTF8Encoding(false));
    }
}
