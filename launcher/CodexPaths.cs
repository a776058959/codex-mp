using System.IO;
using System.Diagnostics;
using System.Text;

namespace CodexLauncher;

/// <summary>
/// 定位 Codex 安装目录与配置目录，并复现 Codex.cmd 的启动流程。
///
/// Codex.cmd 原文只做四件事，这里逐条对齐：
///   set CODEX_ELECTRON_ENABLE_WINDOWS_COMPUTER_USE=1
///   set CODEX_OFFLINE_ROOT=%~dp0
///   if not defined CODEX_HOME → 从 skill-installer.env 读（先外层再内层）
///   start "" /D "%~dp0_internal\app" "ChatGPT.exe" %*
///
/// 第 3 步的「先判断系统里有没有」不能省：用户可能自己在系统环境变量里设了
/// CODEX_HOME，那种情况必须尊重系统值。
/// </summary>
public static class CodexPaths
{
    /// <summary>常见安装位置，按优先级排列</summary>
    static readonly string[] Candidates =
    {
        @"D:\CodexOffline",
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "CodexOffline"),
    };

    public static string? FindInstallDir()
    {
        foreach (var dir in Candidates)
        {
            if (File.Exists(Path.Combine(dir, "_internal", "app", "ChatGPT.exe"))) return dir;
        }
        // 退化：在当前目录和上级找
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            var d = new DirectoryInfo(start);
            for (int i = 0; i < 4 && d != null; i++, d = d.Parent)
            {
                if (File.Exists(Path.Combine(d.FullName, "_internal", "app", "ChatGPT.exe"))) return d.FullName;
            }
        }
        return null;
    }

    /// <summary>按 Codex.cmd 的规则解析 CODEX_HOME（不写环境变量，只算出来）</summary>
    public static string? ResolveCodexHome(string installDir)
    {
        // 系统里已定义就尊重（对应 cmd 里的 if not defined）
        var existing = Environment.GetEnvironmentVariable("CODEX_HOME");
        if (!string.IsNullOrWhiteSpace(existing)) return existing;

        var outer = Path.Combine(installDir, "skill-installer.env");
        var inner = Path.Combine(installDir, "_internal", "skill-installer.env");
        return ReadEnvFile(outer) ?? ReadEnvFile(inner);
    }

    /// <summary>从 .env 风格文件里取 CODEX_HOME= 的值；跳过 # 注释行</summary>
    static string? ReadEnvFile(string path)
    {
        if (!File.Exists(path)) return null;
        foreach (var raw in File.ReadAllLines(path, Encoding.UTF8))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim();
            if (!key.Equals("CODEX_HOME", StringComparison.OrdinalIgnoreCase)) continue;
            var val = line[(eq + 1)..].Trim().Trim('"', '\'');
            if (val.Length == 0) continue;
            return Path.IsPathRooted(val)
                ? val
                : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, val));
        }
        return null;
    }

    /// <summary>真正的 .codex 数据目录</summary>
    public static string DataDir(string installDir) =>
        ResolveCodexHome(installDir)
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");

    public static string ConfigFile(string installDir) => Path.Combine(DataDir(installDir), "config.toml");

    /// <summary>从 config.toml 的 model_catalog_json 读模型清单路径</summary>
    public static string? ResolveCatalogFile(string installDir)
    {
        var cfg = ConfigFile(installDir);
        if (!File.Exists(cfg)) return null;
        foreach (var raw in File.ReadAllLines(cfg, Encoding.UTF8))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            if (!line[..eq].Trim().Equals("model_catalog_json", StringComparison.OrdinalIgnoreCase)) continue;
            var val = ProviderStore.Unquote(line[(eq + 1)..].Trim());
            if (val.Length == 0) continue;
            return Path.IsPathRooted(val) ? val : Path.Combine(DataDir(installDir), val);
        }
        return null;
    }

    /// <summary>当前内核版本，读不到返回 null</summary>
    public static string? KernelVersion(string installDir)
    {
        var exe = Path.Combine(installDir, "_internal", "app", "resources", "codex.exe");
        if (!File.Exists(exe)) return null;
        try
        {
            var psi = new ProcessStartInfo(exe, "--version")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            if (p == null) return null;
            var outp = p.StandardOutput.ReadToEnd().Trim();
            if (!p.WaitForExit(5000)) { try { p.Kill(); } catch { } }
            return string.IsNullOrWhiteSpace(outp) ? null : outp;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>官方版离线安装包里的前端版本（build-info.json）</summary>
    public static string? FrontendVersion(string installDir)
    {
        var f = Path.Combine(installDir, "_internal", "build-info.json");
        if (!File.Exists(f)) return null;
        try
        {
            var text = File.ReadAllText(f, Encoding.UTF8);
            using var doc = System.Text.Json.JsonDocument.Parse(text);
            return doc.RootElement.TryGetProperty("version", out var v) ? v.GetString() : null;
        }
        catch
        {
            return null;
        }
    }

    public static bool IsRunning()
    {
        try
        {
            return Process.GetProcesses()
                .Any(p =>
                {
                    try { return p.ProcessName.Contains("ChatGPT", StringComparison.OrdinalIgnoreCase); }
                    catch { return false; }
                });
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 启动 Codex。环境变量只对本进程衍生出的子进程有效，
    /// 所以不用 ProcessStartInfo.Environment 之外的手段去改全局环境。
    /// </summary>
    public static Process? Launch(string installDir, IEnumerable<string>? extraArgs = null)
    {
        var appDir = Path.Combine(installDir, "_internal", "app");
        var exe = Path.Combine(appDir, "ChatGPT.exe");
        if (!File.Exists(exe)) throw new FileNotFoundException("找不到 ChatGPT.exe", exe);

        var psi = new ProcessStartInfo
        {
            FileName = exe,
            WorkingDirectory = appDir,
            UseShellExecute = false,
        };

        // 1. 计算机使用能力开关
        psi.Environment["CODEX_ELECTRON_ENABLE_WINDOWS_COMPUTER_USE"] = "1";
        // 2. 根目录
        psi.Environment["CODEX_OFFLINE_ROOT"] = installDir + Path.DirectorySeparatorChar;
        // 3. CODEX_HOME：系统已定义则沿用解析结果，未定义则用 .env 里的值
        var home = ResolveCodexHome(installDir);
        if (!string.IsNullOrEmpty(home))
        {
            psi.Environment["CODEX_HOME"] = home;
        }
        else
        {
            psi.Environment.Remove("CODEX_HOME");
        }

        // 4. 透传参数
        if (extraArgs != null)
        {
            foreach (var a in extraArgs) psi.ArgumentList.Add(a);
        }

        return Process.Start(psi);
    }
}
