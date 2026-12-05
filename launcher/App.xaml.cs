using System.IO;
using System.Text;
using System.Windows;

namespace CodexLauncher;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // --selftest[=输出文件] 跑配置读写往返自检后退出，不开窗口
        var selfTest = e.Args.FirstOrDefault(a =>
            a.Equals("--selftest", StringComparison.OrdinalIgnoreCase) ||
            a.StartsWith("--selftest=", StringComparison.OrdinalIgnoreCase));

        if (selfTest != null)
        {
            Shutdown(RunSelfTest(selfTest, e.Args));
            return;
        }

        // --fetch-test[=providerId] 直接跑一次在线拉取并写报告，不开窗口
        var fetchTest = e.Args.FirstOrDefault(a =>
            a.Equals("--fetch-test", StringComparison.OrdinalIgnoreCase) ||
            a.StartsWith("--fetch-test=", StringComparison.OrdinalIgnoreCase));
        if (fetchTest != null)
        {
            var providerId = fetchTest.Contains('=') ? fetchTest[(fetchTest.IndexOf('=') + 1)..] : "";
            Shutdown(RunFetchTest(providerId, e.Args));
            return;
        }

        DispatcherUnhandledException += OnUnhandled;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex) ShowFatal(ex);
        };

        var win = new MainWindow();
        // --page=... 用于逐页验收
        var page = e.Args.FirstOrDefault(a => a.StartsWith("--page=", StringComparison.OrdinalIgnoreCase));
        if (page != null) win.PendingPage = page["--page=".Length..];
        MainWindow = win;
        win.Show();
    }

    static int RunSelfTest(string arg, string[] args)
    {
        var outFile = arg.Contains('=') ? arg[(arg.IndexOf('=') + 1)..] : "";
        if (outFile.Length == 0)
        {
            outFile = Path.Combine(
                Path.GetDirectoryName(Environment.ProcessPath ?? ".") ?? ".",
                "selftest-report.txt");
        }

        var install = CodexPaths.FindInstallDir();
        if (install == null)
        {
            File.WriteAllText(outFile, "找不到 Codex 安装目录，无法定位 config.toml\n", Encoding.UTF8);
            return 2;
        }

        var config = CodexPaths.ConfigFile(install);
        using var w = new StreamWriter(outFile, false, new UTF8Encoding(false));
        w.WriteLine("Codex Launcher 配置读写自检");
        w.WriteLine($"时间: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        var code = ConfigSelfTest.Run(config, w);
        w.Flush();
        return code;
    }

    /// <summary>
    /// 直接调用一次在线拉取，把结果写成报告。
    /// 用来验证「获取可用模型」在不点界面的情况下也能跑通。
    /// </summary>
    static int RunFetchTest(string providerId, string[] args)
    {
        var outFile = args.FirstOrDefault(a => a.StartsWith("--out=", StringComparison.OrdinalIgnoreCase));
        outFile = outFile != null ? outFile["--out=".Length..]
                                  : Path.Combine(Path.GetDirectoryName(Environment.ProcessPath ?? ".") ?? ".", "fetch-test.txt");

        using var w = new StreamWriter(outFile, false, new UTF8Encoding(false));
        w.WriteLine("Codex Launcher 在线拉取测试");
        w.WriteLine($"时间: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");

        var install = CodexPaths.FindInstallDir();
        if (install == null)
        {
            w.WriteLine("找不到 Codex 安装目录");
            return 2;
        }

        var store = new ProviderStore(CodexPaths.ConfigFile(install));
        var targets = providerId.Length > 0
            ? store.Providers.Where(p => p.Id.Equals(providerId, StringComparison.OrdinalIgnoreCase)).ToList()
            : store.Providers.ToList();

        if (targets.Count == 0)
        {
            w.WriteLine($"没有匹配的 provider（{string.Join(", ", store.Providers.Select(p => p.Id))}）");
            return 2;
        }

        var bad = 0;
        foreach (var p in targets)
        {
            w.WriteLine(new string('-', 60));
            w.WriteLine($"provider : {p.Id}（{p.Name}）");
            w.WriteLine($"端点     : {(p.CatalogUrl.Length > 0 ? p.CatalogUrl : p.BaseUrl + "/models")}");
            w.WriteLine($"认证     : {(p.BearerToken.Length > 0 ? "bearer token" : p.AuthCommand.Length > 0 ? "auth 命令" : "无")}");

            var r = ModelDiscovery.FetchAsync(p).GetAwaiter().GetResult();
            if (r.Ok)
            {
                w.WriteLine($"结果     : 成功，{r.Models.Count} 个模型");
                foreach (var m in r.Models.Take(10))
                {
                    var cw = m.ContextWindow > 0 ? $"  ctx={m.ContextWindow}" : "";
                    var nm = m.DisplayName.Length > 0 && m.DisplayName != m.Slug ? $"  [{m.DisplayName}]" : "";
                    w.WriteLine($"           {m.Slug}{cw}{nm}{(m.FullNode != null ? "  [完整条目]" : "")}");
                }
            }
            else
            {
                bad++;
                w.WriteLine("结果     : 失败");
                foreach (var line in r.Message.Split('\n')) w.WriteLine("           " + line);
            }
        }

        w.WriteLine(new string('-', 60));
        w.WriteLine(bad == 0 ? "结论：全部成功" : $"结论：{bad} 个失败");
        return bad == 0 ? 0 : 1;
    }

    void OnUnhandled(object? sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
    {
        ShowFatal(e.Exception);
        e.Handled = true;
    }

    static void ShowFatal(Exception ex)
    {
        MessageBox.Show(
            $"{ex.GetType().Name}\n\n{ex.Message}\n\n{ex.StackTrace}",
            "Codex Launcher 出错",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
    }
}
