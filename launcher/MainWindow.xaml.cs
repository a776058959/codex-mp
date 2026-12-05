using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace CodexLauncher;

public partial class MainWindow : Window
{
    string? _installDir;
    string? _configFile;
    string? _catalogFile;
    ProviderStore? _providers;
    ModelCatalog? _catalog;
    ProviderStore.Provider? _editingProvider;
    ModelCatalog.Model? _editingModel;
    readonly DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromSeconds(3) };

    /// <summary>App 在 Show 之前设置，Loaded 时落到对应页</summary>
    public string? PendingPage { get; set; }

    public MainWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Closed += (_, _) => _statusTimer.Stop();
        _statusTimer.Tick += (_, _) => RefreshRunningState();
    }

    /// <summary>--page=providers|models|version|about，用于逐页验收</summary>
    public void GoToPage(string name)
    {
        switch (name.ToLowerInvariant())
        {
            case "providers": NavProviders.IsChecked = true; break;
            case "models": NavProviders.IsChecked = true; break;
            case "version": NavVersion.IsChecked = true; break;
            case "about": NavAbout.IsChecked = true; break;
            default: NavLaunch.IsChecked = true; break;
        }
    }

    void OnLoaded(object sender, RoutedEventArgs e)
    {
        _installDir = CodexPaths.FindInstallDir();
        if (_installDir == null)
        {
            SideStatus.Text = "未找到 Codex 安装目录";
            LaunchBtn.IsEnabled = false;
            EnvInstall.Text = "未找到（可在 codex-launcher.settings.json 指定，暂未实现）";
            return;
        }

        _configFile = CodexPaths.ConfigFile(_installDir);
        _catalogFile = CodexPaths.ResolveCatalogFile(_installDir);

        EnvInstall.Text = _installDir;
        EnvData.Text = CodexPaths.DataDir(_installDir);
        EnvKernel.Text = CodexPaths.KernelVersion(_installDir) ?? "读取失败";
        EnvFrontend.Text = CodexPaths.FrontendVersion(_installDir) ?? "读取失败";

        VerKernel.Text = EnvKernel.Text;
        VerFrontend.Text = EnvFrontend.Text;
        VerOrigin.Text = DetectKernelOrigin();

        RefreshRunningState();
        _statusTimer.Start();
        LoadProviders();
        LoadModels();
        LoadBackups();
        LoadHealth();
        LoadCompactPct();
        RefreshReasoningStatus();

        // 默认选中第一个 provider，让右侧详情不是空的
        if (ProviderList.Items.Count > 0 && ProviderList.SelectedIndex < 0)
            ProviderList.SelectedIndex = 0;

        // --page=... 用于验收时直接落到某一页
        if (!string.IsNullOrEmpty(PendingPage)) GoToPage(PendingPage);
    }

    string DetectKernelOrigin()
    {
        if (_installDir == null) return "";
        var exe = Path.Combine(_installDir, "_internal", "app", "resources", "codex.exe");
        if (!File.Exists(exe)) return "内核文件不存在";
        var size = new FileInfo(exe).Length;
        // 官方 0.171 内核约 408 MB，自建带补丁的约 405 MB —— 只做粗略提示，不当判据
        return $"{size / 1024 / 1024} MB";
    }

    // ---------------- 窗口按钮 ----------------
    void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void OnClose(object sender, RoutedEventArgs e) => Close();

    // ---------------- 导航 ----------------
    void OnNavChanged(object sender, RoutedEventArgs e)
    {
        if (PageLaunch == null) return;
        PageLaunch.Visibility = NavLaunch.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageProviders.Visibility = NavProviders.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageReasoning.Visibility = NavReasoning.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageVersion.Visibility = NavVersion.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageAbout.Visibility = NavAbout.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ContentScroller.ScrollToTop();

        if (NavReasoning.IsChecked == true) LoadReasoningPage();
    }

    // ---------------- 启动 ----------------
    void RefreshRunningState()
    {
        var running = CodexPaths.IsRunning();
        LaunchStateText.Text = running ? "正在运行" : "未运行";
        StateDot.Fill = running
            ? (System.Windows.Media.Brush)FindResource("SuccessBrush")
            : (System.Windows.Media.Brush)FindResource("TextFaintBrush");
        LaunchSubText.Text = running
            ? "ChatGPT.exe 进程存在。再次启动会开出新窗口，不会影响已有会话。"
            : "点击启动，环境准备与离线版自带的 Codex.cmd 完全一致。";
        LaunchBtn.Content = running ? "再启动一次" : "启动";
    }

    void OnLaunch(object sender, RoutedEventArgs e)
    {
        if (_installDir == null) return;
        try
        {
            CodexPaths.Launch(_installDir);
            LaunchSubText.Text = "已发出启动请求…";
            // 给进程一点时间起来再刷新
            Dispatcher.InvokeAsync(() =>
            {
                Thread.Sleep(1200);
                RefreshRunningState();
            }, DispatcherPriority.Background);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "启动失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ---------------- 提供商 ----------------
    void LoadProviders()
    {
        if (_configFile == null) return;
        try
        {
            _providers = new ProviderStore(_configFile);
            RefreshProviderList();
            SideStatus.Text = $"已载入 {_providers.Providers.Count} 个提供商";
        }
        catch (Exception ex)
        {
            SideStatus.Text = "读取 config.toml 失败";
            MessageBox.Show(this, ex.Message, "读取失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    void RefreshProviderList()
    {
        ProviderList.ItemsSource = null;
        ProviderList.ItemsSource = _providers?.Providers;
    }

    void OnReloadProviders(object sender, RoutedEventArgs e)
    {
        LoadProviders();
    }

    void OnAddProvider(object sender, RoutedEventArgs e)
    {
        _editingProvider = null;
        ProvId.Text = "";
        ProvName.Text = "";
        ProvBaseUrl.Text = "";
        ProvWireApi.Text = "responses";
        ProvCatalogUrl.Text = "";
        ProvAuth.Text = "";
        _tokenValue = "";
        ShowToken(false);
        ProvId.IsEnabled = true;
        ProvDeleteBtn.Visibility = Visibility.Collapsed;

        // 详情面板默认是 Collapsed，只有点左侧已有条目才会被 OnProviderSelected 打开。
        // 点「添加」时必须自己打开，否则表单根本不出现，用户无处可填。
        ProviderDetail.Visibility = Visibility.Visible;
        DetailName.Text = "新建提供商";
        DetailId.Text = "填好地址后点「获取可用模型」";
        ProviderList.SelectedItem = null;
        RefreshModelList();
    }

    void OnProviderSelected(object sender, SelectionChangedEventArgs e)
    {
        if (ProviderList.SelectedItem is not ProviderStore.Provider p) return;
        _editingProvider = p;

        DetailName.Text = p.Name.Length > 0 ? p.Name : p.Id;
        DetailId.Text = p.Id;
        ProvId.Text = p.Id;
        ProvName.Text = p.Name;
        ProvBaseUrl.Text = p.BaseUrl;
        ProvWireApi.Text = p.WireApi;
        ProvCatalogUrl.Text = p.CatalogUrl;
        ProvAuth.Text = p.AuthCommand;
        _tokenValue = p.BearerToken;
        ShowToken(false);
        ProviderDetail.Visibility = Visibility.Visible;

        // 模型跟着 provider 走：这里只列这个 provider 名下的
        RefreshModelList();
    }



    /// <summary>
    /// 从环境变量里找 key 填进来。用户级变量在当前进程里可能读不到
    /// （进程启动时没继承），所以同时查 Process / User / Machine 三处。
    /// </summary>
    void OnReadTokenFromEnv(object sender, RoutedEventArgs e)
    {
        var names = new[] { "OPENCODE_API_KEY", "OPENAI_API_KEY", "ANTHROPIC_API_KEY", "API_KEY" };
        foreach (var n in names)
        {
            var v = Environment.GetEnvironmentVariable(n);
            if (string.IsNullOrWhiteSpace(v))
                v = Environment.GetEnvironmentVariable(n, EnvironmentVariableTarget.User);
            if (string.IsNullOrWhiteSpace(v))
                v = Environment.GetEnvironmentVariable(n, EnvironmentVariableTarget.Machine);
            if (string.IsNullOrWhiteSpace(v)) continue;

            _tokenValue = v.Trim();
            ShowToken(true);
            MessageBox.Show(this, $"已从环境变量 {n} 填入（{v.Trim().Length} 字符）。",
                "已填入", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        MessageBox.Show(this,
            "这几个环境变量都没有值：" + string.Join("、", names) + "\n可以直接粘贴 key。",
            "没找到", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    /// <summary>
    /// 从该 provider 在线拉取可用模型，勾选后导入清单。
    /// 导入的 slug 会自动加上 provider 前缀——这是避免和其他家同名模型被去重的关键。
    /// </summary>
    void OnFetchProviderModels(object sender, RoutedEventArgs e)
    {
        if (_catalog == null)
        {
            MessageBox.Show(this, "模型清单还没载入。", "无法获取", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // 新增的提供商还没保存过，这里先按 URL 自动补出 id 与名字，省得用户手填；
        // 补不出来才提示去填。
        if (_editingProvider == null)
        {
            var guess = ModelDiscovery.SuggestFromUrl(ProvBaseUrl.Text);
            if (guess == null)
            {
                MessageBox.Show(this,
                    "先填一个 base_url，再点「获取可用模型」。\n\n" +
                    "会从域名自动推导提供商 ID 与名字，例如\n" +
                    "  https://api.commandcode.ai/provider/v1  →  commandcode",
                    "需要地址", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var (gid, gname) = guess.Value;
            if (ProvId.Text.Trim().Length == 0) ProvId.Text = gid;
            if (ProvName.Text.Trim().Length == 0) ProvName.Text = gname;

            var id = ProvId.Text.Trim();
            if (_providers != null && _providers.Find(id) != null)
            {
                MessageBox.Show(this,
                    $"自动推导出的 ID「{id}」已被占用，请在「高级」里改成别的 ID。",
                    "ID 重复", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            _editingProvider = _providers!.AddNew(id);
            _editingProvider.Name = ProvName.Text.Trim();
            _editingProvider.BaseUrl = ProvBaseUrl.Text.Trim();
            _editingProvider.WireApi = string.IsNullOrEmpty(ProvWireApi.Text.Trim()) ? "responses" : ProvWireApi.Text.Trim();
            _editingProvider.CatalogUrl = ProvCatalogUrl.Text.Trim();
            _editingProvider.AuthCommand = ProvAuth.Text.Trim();
            _editingProvider.BearerToken = RealToken();
            DetailName.Text = _editingProvider.Name;
            DetailId.Text = id;
            ProvId.IsEnabled = false;
        }

        // 用界面上的当前值构造临时对象，这样没点保存也能试
        var probe = new ProviderStore.Provider
        {
            Id = _editingProvider.Id,
            Name = ProvName.Text.Trim(),
            BaseUrl = ProvBaseUrl.Text.Trim(),
            CatalogUrl = ProvCatalogUrl.Text.Trim(),
            AuthCommand = ProvAuth.Text.Trim(),
            BearerToken = RealToken(),
            WireApi = ProvWireApi.Text.Trim(),
        };

        var dlg = new ImportModelsDialog(probe, _catalog.Models.Select(m => m.Slug)) { Owner = this };
        if (dlg.ShowDialog() != true)
        {
            // 用户取消，但如果刚刚请求成功过，说明认证没问题，把提示留在界面上
            return;
        }

        if (dlg.Imported.Count == 0) return;

        // 模板：取同 provider 下已有的第一条，没有就用整个清单的第一条
        var template = _catalog.Models.FirstOrDefault(m =>
                           m.ProviderPrefix.Equals(probe.Id, StringComparison.OrdinalIgnoreCase))
                       ?? _catalog.Models.FirstOrDefault();

        var added = 0;
        var skipped = new List<string>();
        foreach (var f in dlg.Imported)
        {
            if (_catalog.Models.Any(m => m.Slug.Equals(f.Slug, StringComparison.OrdinalIgnoreCase)))
            {
                skipped.Add(f.Slug);
                continue;
            }
            _catalog.ImportFetched(f, template);
            added++;
        }

        if (added == 0)
        {
            MessageBox.Show(this, $"没有新增模型。跳过了已存在的：{string.Join(", ", skipped)}",
                "未导入", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            _catalog.Save();
            RefreshModelList();
            var msg = $"已导入 {added} 个模型。";
            if (skipped.Count > 0) msg += $"\n跳过已存在的 {skipped.Count} 个。";
            MessageBox.Show(this, msg, "导入完成", MessageBoxButton.OK, MessageBoxImage.Information);
            NavProviders.IsChecked = true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "写入失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    void OnSaveProvider(object sender, RoutedEventArgs e)
    {
        if (_providers == null) return;

        // Codex 明确拒绝 auth 与 experimental_bearer_token 同时存在：
        //   "provider auth cannot be combined with experimental_bearer_token"
        // 两者都填会让整个 config.toml 加载失败、Codex 起不来，必须在这里拦住。
        if (_tokenValue.Length > 0 && ProvAuth.Text.Trim().Length > 0)
        {
            var pick = MessageBox.Show(this,
                "API Key 与「认证行」只能二选一。\n\n" +
                "两者同时存在时 Codex 会拒绝加载配置，导致启动失败。\n\n" +
                "选「是」清空认证行、只用 API Key；\n" +
                "选「否」清空 API Key、保留认证行。",
                "只能二选一", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
            if (pick == MessageBoxResult.Cancel) return;
            if (pick == MessageBoxResult.Yes) ProvAuth.Text = "";
            else ProvToken.Text = "";
        }

        var id = ProvId.Text.Trim();
        if (id.Length == 0)
        {
            MessageBox.Show(this, "ID 不能为空。", "无法保存", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (id.Any(c => char.IsWhiteSpace(c) || c is '"' or '\'' or ']' or '[' or '.'))
        {
            MessageBox.Show(this, "ID 不能含空格、引号、方括号或点号。", "无法保存", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (_editingProvider == null)
        {
            if (_providers.Find(id) != null)
            {
                MessageBox.Show(this, $"已存在同 ID 的提供商：{id}", "无法保存", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            _editingProvider = _providers.AddNew(id);
        }

        // 只记录改动过的键，保存时就地替换那一行；
        // 段里的 http_headers、注释等其他行原样保留（早先整段重建会丢它们）。
        _editingProvider.Id = id;
        _editingProvider.Name = ProvName.Text.Trim();
        _editingProvider.BaseUrl = ProvBaseUrl.Text.Trim();
        _editingProvider.WireApi = ProvWireApi.Text.Trim();
        _editingProvider.CatalogUrl = ProvCatalogUrl.Text.Trim();
        _editingProvider.AuthCommand = ProvAuth.Text.Trim();
        _editingProvider.BearerToken = _tokenValue;

        var ch = _editingProvider.Changed;
        ch["name"] = $"name = {ProviderStore.Esc(_editingProvider.Name)}";
        ch["base_url"] = $"base_url = {ProviderStore.Esc(_editingProvider.BaseUrl)}";
        ch["wire_api"] = $"wire_api = {ProviderStore.Esc(string.IsNullOrEmpty(_editingProvider.WireApi) ? "responses" : _editingProvider.WireApi)}";
        if (_editingProvider.CatalogUrl.Length > 0)
            ch["model_catalog_url"] = $"model_catalog_url = {ProviderStore.Esc(_editingProvider.CatalogUrl)}";
        if (_editingProvider.AuthCommand.Length > 0)
            ch["auth"] = $"auth = {_editingProvider.AuthCommand}";
        if (_editingProvider.BearerToken.Length > 0)
            ch["experimental_bearer_token"] = $"experimental_bearer_token = {ProviderStore.Esc(_editingProvider.BearerToken)}";

        _editingProvider.IsDirty = true;

        try
        {
            _providers.Save();
            LoadProviders();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "保存失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    void OnDeleteProvider(object sender, RoutedEventArgs e)
    {
        if (_providers == null || _editingProvider == null) return;

        // 该 provider 名下的模型必须先清掉。删了 config.toml 的段但把模型留在 catalog 里，
        // 内核会拿到一批指向不存在 provider 的模型，选中就报
        // `provider not found for model "xxx/yyy"`。
        var owned = _catalog?.Models
            .Where(m => m.ProviderPrefix.Equals(_editingProvider.Id, StringComparison.OrdinalIgnoreCase))
            .ToList() ?? new List<ModelCatalog.Model>();

        var msg = $"删除提供商 {_editingProvider.Id}？config.toml 与模型清单都会先备份。";
        if (owned.Count > 0)
        {
            msg += $"\n\n它的 {owned.Count} 个模型也会一并从 catalog 移除：\n" +
                   string.Join("\n", owned.Take(8).Select(m => "  " + m.Slug)) +
                   (owned.Count > 8 ? $"\n  …… 另外 {owned.Count - 8} 个" : "");
        }

        var r = MessageBox.Show(this, msg, "确认删除", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (r != MessageBoxResult.OK) return;

        try
        {
            _providers.Remove(_editingProvider);
            _providers.Save();

            if (owned.Count > 0 && _catalog != null)
            {
                foreach (var m in owned) _catalog.Remove(m);
                _catalog.Save();
            }

            LoadProviders();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "删除失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ---------------- 模型（归属到 provider 下） ----------------
    void LoadModels()
    {
        if (_catalogFile == null)
        {
            DetailModelCount.Text = "未找到 model_catalog_json 指向的清单文件";
            return;
        }
        _catalog = new ModelCatalog(_catalogFile);
        if (!string.IsNullOrEmpty(_catalog.LoadError))
        {
            DetailModelCount.Text = "清单解析失败：" + _catalog.LoadError;
            return;
        }
        RefreshModelList();
    }

    /// <summary>只列当前选中 provider 名下的模型</summary>
    void RefreshModelList()
    {
        if (_catalog == null) return;

        var pid = _editingProvider?.Id ?? "";
        var mine = _catalog.Models
            .Where(m => m.ProviderPrefix.Equals(pid, StringComparison.OrdinalIgnoreCase))
            .OrderBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        ModelList.ItemsSource = null;
        ModelList.ItemsSource = mine;
        DetailModelCount.Text = $"模型（{mine.Count}）";
        DetailModelEmpty.Visibility = mine.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        // 校验结果只报和这个 provider 有关的
        var known = _providers?.Providers.Select(x => x.Id).ToList() ?? new List<string>();
        var issues = _catalog.Validate(known)
            .Where(s => pid.Length == 0 || s.Contains(pid, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (issues.Count > 0)
        {
            ModelIssueList.ItemsSource = issues;
            ModelIssues.Visibility = Visibility.Visible;
        }
        else
        {
            ModelIssues.Visibility = Visibility.Collapsed;
        }
    }

    void OnReloadModels(object sender, RoutedEventArgs e)
    {
        _catalog?.Load();
        RefreshModelList();
    }

    /// <summary>
    /// 按上游 catalog 的真实声明同步模型参数。
    ///
    /// 为什么需要：本地手工调过的 context_window 可能比服务端实际给的大，
    /// Codex 按本地值计算，发到超出部分服务端才报错（表现为「上下文满了」来得很早）。
    /// 这里以 model_catalog_url 返回的值为准，同时补上 max_context_window，
    /// 并按各自窗口的 80% 设定 auto_compact_token_limit——全局阈值对 20 万和 100 万
    /// 的模型不可能同时合适。
    /// </summary>
    async void OnSyncFromUpstream(object sender, RoutedEventArgs e)
    {
        if (_catalog == null || _editingProvider == null)
        {
            MessageBox.Show(this, "先选一个提供商。", "无法同步", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var pid = _editingProvider.Id;
        var mine = _catalog.Models
            .Where(m => m.ProviderPrefix.Equals(pid, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (mine.Count == 0)
        {
            MessageBox.Show(this, "这个提供商下还没有模型。", "无法同步", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var probe = new ProviderStore.Provider
        {
            Id = pid,
            Name = ProvName.Text.Trim(),
            BaseUrl = ProvBaseUrl.Text.Trim(),
            CatalogUrl = ProvCatalogUrl.Text.Trim(),
            AuthCommand = ProvAuth.Text.Trim(),
            BearerToken = RealToken(),
            WireApi = ProvWireApi.Text.Trim(),
        };

        System.Windows.Input.Mouse.OverrideCursor = System.Windows.Input.Cursors.Wait;
        ModelDiscovery.Result r;
        try { r = await ModelDiscovery.FetchAsync(probe); }
        finally { System.Windows.Input.Mouse.OverrideCursor = null; }

        if (!r.Ok)
        {
            MessageBox.Show(this, r.Message, "上游拉取失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var plan = new List<(ModelCatalog.Model M, long Ctx, long Max)>();
        var lines = new List<string>();
        foreach (var m in mine)
        {
            var up = r.Models.FirstOrDefault(u =>
                u.Slug.Equals(m.BareModel, StringComparison.OrdinalIgnoreCase));
            if (up == null || up.ContextWindow <= 0) continue;

            var newCtx = up.ContextWindow;
            var newMax = up.MaxContextWindow > 0 ? up.MaxContextWindow : newCtx;
            if (m.ContextWindow == newCtx && m.MaxContextWindow == newMax) continue;

            plan.Add((m, newCtx, newMax));
            lines.Add($"{m.BareModel}\n    {m.ContextWindow:N0} / {m.MaxContextWindow:N0}  →  {newCtx:N0} / {newMax:N0}");
        }

        if (plan.Count == 0)
        {
            MessageBox.Show(this, $"{mine.Count} 个模型的窗口参数已与上游一致，无需改动。",
                "已是最新", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var preview = string.Join("\n\n", lines.Take(12));
        if (lines.Count > 12) preview += $"\n\n…另有 {lines.Count - 12} 个";

        var ok = MessageBox.Show(this,
            $"以下模型将按上游值修改（当前 / 最大）：\n\n{preview}\n\n" +
            "同时按各自窗口的 80% 设定自动压缩阈值。清单文件会先备份。",
            $"同步 {plan.Count} 个模型", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (ok != MessageBoxResult.OK) return;

        foreach (var (m, ctx, max) in plan)
        {
            m.Node["context_window"] = ctx;
            m.Node["max_context_window"] = max;
            m.Node["auto_compact_token_limit"] = (long)(ctx * 0.8);
        }

        try
        {
            _catalog.Save();
            RefreshModelList();
            MessageBox.Show(this, $"已同步 {plan.Count} 个模型。重启 Codex 后生效。",
                "同步完成", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "写入失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>新增模型：以当前 provider 名下第一条（没有就取全清单第一条）为底稿克隆</summary>
    void OnAddModel(object sender, RoutedEventArgs e)
    {
        if (_catalog == null)
        {
            MessageBox.Show(this, "清单还没载入。", "无法添加", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (_editingProvider == null)
        {
            MessageBox.Show(this, "先在左边选一个提供商。", "无法添加", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var pid = _editingProvider.Id;
        var template = _catalog.Models.FirstOrDefault(m =>
                           m.ProviderPrefix.Equals(pid, StringComparison.OrdinalIgnoreCase))
                       ?? _catalog.Models.FirstOrDefault();

        if (template == null)
        {
            MessageBox.Show(this,
                "清单里一条模型都没有，没法克隆。可以先用「获取可用模型」从提供商拉一份。",
                "没有模板", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dlg = new CloneModelDialog(template, _providers?.Providers.Select(x => x.Id).ToList() ?? new())
        {
            Owner = this,
        };
        // 默认前缀落到当前 provider
        dlg.PresetProvider(pid);
        if (dlg.ShowDialog() != true) return;

        if (_catalog.Models.Any(m => m.Slug.Equals(dlg.ResultSlug, StringComparison.OrdinalIgnoreCase)))
        {
            MessageBox.Show(this, $"已存在 slug：{dlg.ResultSlug}", "无法添加", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _catalog.CloneFrom(template, dlg.ResultSlug, dlg.ResultDisplayName);
        _catalog.Save();
        RefreshModelList();
    }

    /// <summary>列表每行的「编辑」按钮</summary>
    void OnEditModelRow(object sender, RoutedEventArgs e)
    {
        if (_catalog == null) return;
        if (sender is not FrameworkElement fe || fe.Tag is not ModelCatalog.Model m) return;

        var dlg = new EditModelDialog(m) { Owner = this };
        if (dlg.ShowDialog() != true) return;

        if (dlg.WantsDelete)
        {
            _catalog.Remove(m);
            _catalog.Save();
            RefreshModelList();
            return;
        }

        m.Node["display_name"] = dlg.NewName;
        m.Node["description"] = dlg.NewDesc;
        if (dlg.NewCtx > 0) m.Node["context_window"] = dlg.NewCtx;
        if (dlg.NewMaxCtx > 0) m.Node["max_context_window"] = dlg.NewMaxCtx;

        try
        {
            _catalog.Save();
            RefreshModelList();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "保存失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    void OnModelSelected(object sender, SelectionChangedEventArgs e) { }

    /// <summary>真实凭据值。界面上只是显示成点，值始终存在这里。</summary>
    string _tokenValue = "";
    bool _tokenRevealed;

    /// <summary>切换显示：明文可编辑，掩码只读</summary>
    void ShowToken(bool reveal)
    {
        _tokenRevealed = reveal;
        if (reveal)
        {
            ProvToken.Text = _tokenValue;
            ProvToken.IsReadOnly = false;
            TokenEyeIcon.Opacity = 1.0;
        }
        else
        {
            ProvToken.Text = _tokenValue.Length > 0 ? new string('●', 12) : "";
            ProvToken.IsReadOnly = true;
            TokenEyeIcon.Opacity = 0.4;
        }
    }

    void OnToggleTokenVisible(object sender, RoutedEventArgs e) => ShowToken(!_tokenRevealed);

    /// <summary>明文状态下用户改动要同步回真实值</summary>
    void OnTokenTextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (_tokenRevealed) _tokenValue = ProvToken.Text;
    }

    /// <summary>取真实凭据（掩码显示不影响这个）</summary>
    string RealToken() => _tokenValue;

    // ---------------- 全局压缩阈值 ----------------
    void LoadCompactPct()
    {
        var raw = _providers?.TopLevel.TryGetValue("model_post_turn_compact_threshold_percent", out var v) == true ? v : "";
        CompactPctBox.Text = string.IsNullOrWhiteSpace(raw) ? "85" : raw.Trim();
    }

    // ---------------- 思考挡位 ----------------

    /// <summary>
    /// 内置的一套较全默认值。够覆盖常见 provider，用户也能自己改。
    /// 含 off：多数模型支持"关闭思考"，但上游 catalog 常不写这一档，
    /// 导致界面上没有关闭选项。默认带上，个别模型不认的话取消勾选即可。
    /// </summary>
    static readonly string[] BuiltinEfforts =
        { "off", "minimal", "low", "medium", "high", "xhigh", "max", "ultra", "persistent" };

    /// <summary>白名单里一项的显示模型</summary>
    sealed class EffortRow : System.ComponentModel.INotifyPropertyChanged
    {
        bool _on;
        public string Effort { get; init; } = "";
        public string Source { get; set; } = "";
        public bool IsOn
        {
            get => _on;
            set { if (_on != value) { _on = value; PropertyChanged?.Invoke(this, new(nameof(IsOn))); } }
        }
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    }

    /// <summary>模型挡位一行：可编辑的档位文本 + 实际会显示的结果</summary>
    sealed class EffortMatrixRow : System.ComponentModel.INotifyPropertyChanged
    {
        string _edit = "";
        public string Name { get; init; } = "";
        public string Slug { get; init; } = "";

        /// <summary>用户可改的档位，空格或斜杠分隔都认</summary>
        public string Edit
        {
            get => _edit;
            set
            {
                if (_edit == value) return;
                _edit = value;
                PropertyChanged?.Invoke(this, new(nameof(Edit)));
                PropertyChanged?.Invoke(this, new(nameof(Effective)));
            }
        }

        /// <summary>白名单，由外部灌入，用来算交集</summary>
        public HashSet<string> Enabled { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>实际会显示在 Codex 界面上的档位 = 本行档位 ∩ 白名单</summary>
        public string Effective
        {
            get
            {
                var mine = ParseEfforts(_edit);
                if (mine.Count == 0) return "(空，界面不显示挡位)";
                if (Enabled.Count == 0) return string.Join(" / ", mine);
                var keep = mine.Where(x => Enabled.Contains(x)).ToList();
                var dropped = mine.Where(x => !Enabled.Contains(x)).ToList();
                var s = keep.Count > 0 ? string.Join(" / ", keep) : "(全部被白名单挡掉)";
                if (dropped.Count > 0) s += "   ← 白名单未启用：" + string.Join(" / ", dropped);
                return s;
            }
        }

        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

        /// <summary>把 "low / high，max" 这种自由文本拆成档位列表</summary>
        public static List<string> ParseEfforts(string text) =>
            text.Split(new[] { ',', '，', '/', ' ', '、', '\t' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim().ToLowerInvariant())
                .Where(s => s.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
    }

    /// <summary>拉到的上游档位，按 slug 缓存</summary>
    readonly Dictionary<string, (List<string> Levels, string? Default)> _upstreamLevels =
        new(StringComparer.OrdinalIgnoreCase);

    List<EffortRow> _effortRows = new();

    /// <summary>读白名单当前值，解析成档位列表</summary>
    List<string> ReadEnabledEfforts()
    {
        if (_providers == null) return new();
        var raw = _providers.GetSectionKey("desktop", "enabled-reasoning-efforts");
        if (string.IsNullOrWhiteSpace(raw)) return new();
        // 形如 ["low","medium",...]，用正则抓引号里的小写词就够，不引入 JSON 解析
        return System.Text.RegularExpressions.Regex
            .Matches(raw, "\"([A-Za-z0-9_]+)\"")
            .Select(m => m.Groups[1].Value)
            .ToList();
    }

    void LoadReasoningPage()
    {
        if (_providers == null) return;

        var current = ReadEnabledEfforts();
        ReasoningCurrent.Text = current.Count == 0
            ? "(未配置，Codex 用自己内置的一套)"
            : "[\"" + string.Join("\", \"", current) + "\"]";

        // 候选集合 = 内置 ∪ 当前已启用 ∪ 本机模型里出现过的
        var candidates = new List<string>();
        void AddCand(string e)
        {
            if (e.Length > 0 && !candidates.Contains(e, StringComparer.OrdinalIgnoreCase)) candidates.Add(e);
        }
        foreach (var e in BuiltinEfforts) AddCand(e);
        foreach (var e in current) AddCand(e);

        var fromModels = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (_catalog != null)
            foreach (var (effort, count) in _catalog.CollectEfforts())
            {
                AddCand(effort);
                fromModels[effort] = count;
            }

        // 排序：按档位高低，认不出的排最后
        candidates = candidates
            .OrderBy(e => Array.FindIndex(BuiltinEfforts, b => b.Equals(e, StringComparison.OrdinalIgnoreCase)) is var i && i >= 0 ? i : 99)
            .ThenBy(e => e, StringComparer.OrdinalIgnoreCase)
            .ToList();

        _effortRows = candidates.Select(e => new EffortRow
        {
            Effort = e,
            IsOn = current.Contains(e, StringComparer.OrdinalIgnoreCase),
            Source = fromModels.TryGetValue(e, out var n) ? $"{n} 个模型在用" : "",
        }).ToList();

        EffortCheckList.ItemsSource = null;
        EffortCheckList.ItemsSource = _effortRows;

        // 模型区：左边可编辑，右边是它和白名单的交集。
        // 有拉取结果就用拉取的填默认，没有就用本地 catalog 现有的。
        if (_catalog != null)
        {
            var enabled = _effortRows.Where(r => r.IsOn)
                .Select(r => r.Effort).ToHashSet(StringComparer.OrdinalIgnoreCase);

            EffortMatrix.ItemsSource = _catalog.Models.Select(m =>
            {
                List<string> lv;
                if (_upstreamLevels.TryGetValue(m.Slug, out var up) && up.Levels.Count > 0)
                {
                    lv = up.Levels;                       // 优先用上游拉到的
                }
                else
                {
                    lv = (m.Node["supported_reasoning_levels"] as JsonArray)?
                        .OfType<JsonObject>()
                        .Select(o => o["effort"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null)
                        .Where(s => !string.IsNullOrEmpty(s)).Select(s => s!).ToList() ?? new List<string>();
                }

                return new EffortMatrixRow
                {
                    Name = m.DisplayName.Length > 0 ? m.DisplayName : m.Slug,
                    Slug = m.Slug,
                    Edit = string.Join(" / ", lv),
                    Enabled = enabled,
                };
            }).ToList();
        }

        RefreshReasoningStatus();
        RefreshAllowanceState();
    }

    /// <summary>
    /// 从各 provider 端点拉实际档位。拉到后直接填进「挡位（可编辑）」列作为默认值，
    /// 用户可以原样保存，也可以改完再保存。
    /// </summary>
    async void OnPullUpstreamEfforts(object sender, RoutedEventArgs e)
    {
        if (_providers == null || _catalog == null) return;

        PullUpstreamBtn.IsEnabled = false;
        PullUpstreamBtn.Content = "拉取中…";
        _upstreamLevels.Clear();

        try
        {
            var prefixes = _catalog.Models.Select(m => m.ProviderPrefix)
                .Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var log = new List<string>();

            foreach (var pid in prefixes)
            {
                var prov = _providers.Providers.FirstOrDefault(p =>
                    p.Id.Equals(pid, StringComparison.OrdinalIgnoreCase));
                if (prov == null) { log.Add($"{pid}: 未配置"); continue; }

                try
                {
                    var fetched = await ModelDiscovery.FetchAsync(prov);
                    if (!fetched.Ok) { log.Add($"{pid}: {fetched.Message}"); continue; }

                    var n = 0;
                    foreach (var f in fetched.Models)
                    {
                        if (f.ReasoningLevels == null) continue;
                        if (f.ReasoningLevels["supported_reasoning_levels"] is not JsonArray lv) continue;
                        var list = lv.OfType<JsonObject>()
                            .Select(o => o["effort"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null)
                            .Where(s => !string.IsNullOrEmpty(s)).Select(s => s!).ToList();
                        if (list.Count == 0) continue;

                        // 清单里的 slug 带前缀，端点返回的不带，两边都登记
                        _upstreamLevels[pid + "/" + f.Slug] = (list, f.DefaultReasoningLevel);
                        _upstreamLevels[f.Slug] = (list, f.DefaultReasoningLevel);
                        n++;
                    }
                    log.Add($"{pid}: {n} 个模型拿到档位");
                }
                catch (Exception ex) { log.Add($"{pid}: {ex.Message}"); }
            }

            LoadReasoningPage();

            MessageBox.Show(this,
                string.Join("\n", log) + "\n\n" +
                "已填进「挡位（可编辑）」列。可以直接点保存，也可以改完再保存。",
                "拉取完成", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "拉取失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            PullUpstreamBtn.IsEnabled = true;
            PullUpstreamBtn.Content = "拉取各提供商的挡位";
        }
    }

    /// <summary>
    /// 把「挡位（可编辑）」列的内容写回 catalog。
    /// 空值不写——不拿空把人家现有的档位抹掉。
    /// </summary>
    void OnSaveModelLevels(object sender, RoutedEventArgs e)
    {
        if (_catalog == null) return;
        var rows = EffortMatrix.ItemsSource as List<EffortMatrixRow>;
        if (rows == null) return;

        var changed = 0;
        var skipped = new List<string>();
        foreach (var row in rows)
        {
            var m = _catalog.Models.FirstOrDefault(x => x.Slug == row.Slug);
            if (m == null) continue;

            var list = EffortMatrixRow.ParseEfforts(row.Edit);
            if (list.Count == 0) { skipped.Add(row.Name); continue; }

            var arr = new JsonArray();
            foreach (var lv in list)
                arr.Add(new JsonObject
                {
                    ["effort"] = lv,
                    ["description"] = ModelDiscovery.DescribeEffortPublic(lv),
                });
            m.Node["supported_reasoning_levels"] = arr;

            // 默认档位必须在这份列表里，否则内核解析失败整条作废
            var cur = m.Node["default_reasoning_level"] is JsonValue dv && dv.TryGetValue<string>(out var ds) ? ds : null;
            if (string.IsNullOrEmpty(cur) || !list.Contains(cur, StringComparer.OrdinalIgnoreCase))
                m.Node["default_reasoning_level"] = list[Math.Min(list.Count / 2, list.Count - 1)];

            changed++;
        }

        if (changed == 0)
        {
            MessageBox.Show(this, "没有可保存的内容。", "无变化",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            _catalog.Save();
            _upstreamLevels.Clear();
            LoadReasoningPage();
            var msg = $"已保存 {changed} 个模型的挡位。\n\n重启 Codex 后生效。";
            if (skipped.Count > 0)
                msg += $"\n\n以下模型挡位为空，保持原样未改：\n  " + string.Join("\n  ", skipped);
            MessageBox.Show(this, msg, "保存完成", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "保存失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    void OnAddCustomEffort(object sender, RoutedEventArgs e)
    {
        var v = CustomEffortBox.Text.Trim().ToLowerInvariant();
        if (v.Length == 0) return;
        if (!System.Text.RegularExpressions.Regex.IsMatch(v, "^[a-z0-9_]+$"))
        {
            MessageBox.Show(this, "档位名只能是英文字母、数字或下划线，全小写。", "格式不对",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (_effortRows.Any(r => r.Effort.Equals(v, StringComparison.OrdinalIgnoreCase)))
        {
            MessageBox.Show(this, $"「{v}」已经在列表里了。", "已存在",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        _effortRows.Add(new EffortRow { Effort = v, IsOn = true, Source = "(手工添加)" });
        EffortCheckList.ItemsSource = null;
        EffortCheckList.ItemsSource = _effortRows;
        CustomEffortBox.Text = "";
    }

    void OnUseBuiltinEfforts(object sender, RoutedEventArgs e)
    {
        // 把内置那套全部勾上，其他保留但不勾
        foreach (var r in _effortRows)
            r.IsOn = BuiltinEfforts.Contains(r.Effort, StringComparer.OrdinalIgnoreCase);
        EffortCheckList.Items.Refresh();
    }

    void OnCollectEfforts(object sender, RoutedEventArgs e)
    {
        if (_catalog == null) return;
        // 从现有 catalog 汇总：出现过的一律勾上，同名合并，不同名都保留
        var seen = _catalog.CollectEfforts().Select(x => x.Effort).ToList();
        if (seen.Count == 0)
        {
            MessageBox.Show(this, "清单里的模型都没有挡位信息，没办法汇总。", "没有可汇总的数据",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        foreach (var r in _effortRows) r.IsOn = false;
        foreach (var ef in seen)
        {
            var row = _effortRows.FirstOrDefault(r => r.Effort.Equals(ef, StringComparison.OrdinalIgnoreCase));
            if (row != null) row.IsOn = true;
            else
            {
                _effortRows.Add(new EffortRow { Effort = ef, IsOn = true, Source = "(从模型汇总)" });
            }
        }
        EffortCheckList.ItemsSource = null;
        EffortCheckList.ItemsSource = _effortRows;
        MessageBox.Show(this, $"已汇总到 {seen.Count} 个档位：{string.Join(" / ", seen)}",
            "汇总完成", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    void OnSaveEfforts(object sender, RoutedEventArgs e)
    {
        if (_providers == null) return;
        var on = _effortRows.Where(r => r.IsOn).Select(r => r.Effort).ToList();
        if (on.Count == 0)
        {
            MessageBox.Show(this, "至少要留一个档位，否则界面上就没有可选的思考强度了。", "不能为空",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        try
        {
            var rendered = "[\"" + string.Join("\", \"", on) + "\"]";
            _providers.SetSectionKey("desktop", "enabled-reasoning-efforts", rendered);
            _providers.Save();
            LoadReasoningPage();
            MessageBox.Show(this,
                $"已写入 [desktop] enabled-reasoning-efforts，共 {on.Count} 个档位。\n\n" +
                "重启 Codex 后生效。\n\n" +
                "注意：界面实际显示的是这个白名单和每个模型自身挡位的交集。" +
                "模型没声明的档位即使在这里勾上也不会出现。",
                "保存完成", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "保存失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>
    /// 刷新模型区的状态提示：有几条缺挡位、拉取过没有。
    /// 修复动作已并入「拉取」与「保存」两条路径，这里只做提示。
    /// </summary>
    void RefreshReasoningStatus()
    {
        if (ReasoningStatus == null) return;

        if (_catalog == null)
        {
            ReasoningStatus.Text = "还没读到模型清单。";
            return;
        }

        var missing = _catalog.ModelsMissingReasoning();
        var pulled = _upstreamLevels.Count > 0;
        var parts = new List<string> { $"{_catalog.Models.Count} 条模型" };
        if (missing.Count > 0)
            parts.Add($"{missing.Count} 条缺挡位（在左边补上再保存）");
        else
            parts.Add("挡位齐全");
        if (pulled) parts.Add("已拉取过上游数据，填在左边待保存");
        ReasoningStatus.Text = string.Join("，", parts) + "。";
    }

    /// <summary>
    /// 白名单体检。[desktop] enabled-reasoning-efforts 不存在或为空时，
    /// Codex 用自己内置的一套，界面可能缺某些档位——这时候才让「补齐」可点。
    /// 已经配好了就置灰，避免用户手滑覆盖自己调过的值。
    /// </summary>
    void RefreshAllowanceState()
    {
        if (AllowanceHint == null || FillAllowanceBtn == null || _providers == null) return;

        var has = _providers.HasSection("desktop") &&
                  ReadEnabledEfforts().Count > 0;
        if (has)
        {
            AllowanceHint.Text = "白名单已配置，无需补齐。要改就直接在上面勾选后保存。";
            FillAllowanceBtn.IsEnabled = false;
            FillAllowanceBtn.Content = "白名单已存在";
        }
        else
        {
            AllowanceHint.Text = "配置里没有 [desktop] enabled-reasoning-efforts，Codex 会用自己内置的一套。" +
                                 "如果界面上缺你想用的档位，点右边补齐。";
            FillAllowanceBtn.IsEnabled = true;
            FillAllowanceBtn.Content = "补齐白名单（写入 [desktop] 段）";
        }
    }

    /// <summary>把内置那套写进 [desktop] 段的 enabled-reasoning-efforts</summary>
    void OnFillAllowance(object sender, RoutedEventArgs e)
    {
        if (_providers == null) return;
        try
        {
            var rendered = "[\"" + string.Join("\", \"", BuiltinEfforts) + "\"]";
            _providers.SetSectionKey("desktop", "enabled-reasoning-efforts", rendered);
            _providers.Save();
            LoadReasoningPage();
            MessageBox.Show(this,
                "已写入 [desktop] enabled-reasoning-efforts，共 " + BuiltinEfforts.Length + " 个档位：\n  " +
                string.Join(" / ", BuiltinEfforts) +
                "\n\n重启 Codex 后生效。之后想改就在上面勾选后点「保存白名单」。",
                "补齐完成", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "写入失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>
    /// 只拉某一个模型。用于用户发现某个模型缺档位时单独补，不用整批重拉。
    /// 拉到后填进它那一行的编辑框，用户确认后点保存。
    /// </summary>
    async void OnPullOneModel(object sender, RoutedEventArgs e)
    {
        if (_providers == null || _catalog == null) return;
        if (sender is not System.Windows.Controls.Button btn) return;
        var slug = btn.Tag as string ?? "";
        if (slug.Length == 0) return;

        var pid = slug.Contains('/') ? slug[..slug.IndexOf('/')] : "";
        if (pid.Length == 0)
        {
            MessageBox.Show(this, "这条模型没有供应商前缀，无法定位该拉哪个提供商。", "无法拉取",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var prov = _providers.Providers.FirstOrDefault(x =>
            x.Id.Equals(pid, StringComparison.OrdinalIgnoreCase));
        if (prov == null)
        {
            MessageBox.Show(this, "找不到提供商 " + pid + " 的配置。", "无法拉取",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var before = btn.Content;
        btn.IsEnabled = false;
        btn.Content = "…";
        try
        {
            var fetched = await ModelDiscovery.FetchAsync(prov);
            if (!fetched.Ok)
            {
                MessageBox.Show(this, prov.Id + " 拉取失败：" + fetched.Message, "拉取失败",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var bare = slug.Contains('/') ? slug[(slug.IndexOf('/') + 1)..] : slug;
            var hit = fetched.Models.FirstOrDefault(f =>
                f.Slug.Equals(bare, StringComparison.OrdinalIgnoreCase) ||
                f.Slug.Equals(slug, StringComparison.OrdinalIgnoreCase));

            if (hit?.ReasoningLevels?["supported_reasoning_levels"] is not JsonArray lv || lv.Count == 0)
            {
                MessageBox.Show(this,
                    "这个提供商对 " + bare + " 没有返回挡位信息。\n\n" +
                    "有些端点只给模型名不给能力，这种只能手工填。",
                    "没有挡位数据", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var list = lv.OfType<JsonObject>()
                .Select(o => o["effort"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null)
                .Where(s => !string.IsNullOrEmpty(s)).Select(s => s!).ToList();

            var rows = EffortMatrix.ItemsSource as List<EffortMatrixRow>;
            var row = rows?.FirstOrDefault(r => r.Slug == slug);
            if (row != null)
            {
                row.Edit = string.Join(" / ", list);
                MessageBox.Show(this,
                    "拉到：" + string.Join(" / ", list) + "\n\n已填进那一行，确认后点保存。",
                    "拉取成功", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "拉取失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            btn.IsEnabled = true;
            btn.Content = before;
        }
    }

    void OnSaveCompactPct(object sender, RoutedEventArgs e)
    {
        if (_providers == null) return;

        var text = CompactPctBox.Text.Trim();
        if (!int.TryParse(text, out var pct) || pct < 10 || pct > 99)
        {
            MessageBox.Show(this, "阈值要在 10 到 99 之间（表示百分比）。", "数值不对",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            _providers.SetTopLevel("model_post_turn_compact_threshold_percent", pct.ToString());
            // 重新加载让界面读到磁盘上的新值
            LoadProviders();
            LoadHealth();
            MessageBox.Show(this, $"已设为 {pct}%，重启 Codex 后生效。config.toml 已备份。",
                "已保存", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "保存失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ---------------- 配置一致性检查 ----------------
    List<ConfigHealth.Issue> _healthIssues = new();

    void LoadHealth()
    {
        if (_providers == null) { HealthBox.Visibility = Visibility.Collapsed; return; }

        _healthIssues = ConfigHealth.Check(_providers);
        if (_healthIssues.Count == 0)
        {
            HealthBox.Visibility = Visibility.Collapsed;
            return;
        }

        HealthList.ItemsSource = null;
        HealthList.ItemsSource = _healthIssues;

        // 只有一条能自动修时才显示按钮，避免歧义
        var fixable = _healthIssues.Where(i => i.FixProvider != null).ToList();
        HealthFixBtn.Visibility = fixable.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        HealthFixBtn.Tag = fixable.FirstOrDefault()?.FixProvider;
        HealthFixBtn.Content = fixable.Count > 0
            ? $"修正为 {fixable[0].FixProvider}"
            : "需手动处理";

        // 全是说明级（info）时，边框和标题降成灰色，别让用户以为出事了
        var hasWarn = _healthIssues.Any(i => !i.IsInfo);
        var border = (Border)HealthBox.Children[1];
        border.BorderBrush = hasWarn
            ? (System.Windows.Media.Brush)FindResource("WarnBrush")
            : (System.Windows.Media.Brush)FindResource("BorderBrush2");
        if (HealthBox.Children[0] is TextBlock title)
            title.Text = hasWarn ? "配置检查" : "配置说明";

        HealthBox.Visibility = Visibility.Visible;
    }

    void OnFixHealth(object sender, RoutedEventArgs e)
    {
        if (_providers == null) return;
        if (HealthFixBtn.Tag is not string target || target.Length == 0) return;

        try
        {
            ConfigHealth.SetProvider(_providers, target);
            // 重新加载，让界面读到的都是磁盘上的新值
            LoadProviders();
            LoadModels();
            LoadHealth();
            MessageBox.Show(this, $"已把默认供应商改为 {target}，改动前已备份 config.toml。",
                "已修正", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "修正失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ---------------- 备份 ----------------
    void LoadBackups()

    {
        if (_installDir == null) return;
        var dir = Path.Combine(_installDir, "_internal", "app", "resources");
        if (!Directory.Exists(dir)) return;
        var files = Directory.GetFiles(dir, "codex.exe.bak-*")
            .Select(f => new FileInfo(f))
            .OrderByDescending(f => f.LastWriteTime)
            .Take(10)
            .Select(f => $"{f.Name}   {f.Length / 1024 / 1024} MB   {f.LastWriteTime:yyyy-MM-dd HH:mm}")
            .ToList();
        BackupList.ItemsSource = files;
        BackupEmpty.Visibility = files.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
