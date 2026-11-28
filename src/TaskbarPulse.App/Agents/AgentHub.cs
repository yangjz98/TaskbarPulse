using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using TaskbarPulse.Widgets;

namespace TaskbarPulse.Agents;

/// <summary>一个可以被「点一下就叫出来」的 AI 助手。</summary>
public sealed record AgentApp
{
    /// <summary>内部 id：dsh / chatgpt / doubao / claude …</summary>
    public required string Id { get; init; }

    /// <summary>显示名：DSH / ChatGPT / 豆包 …</summary>
    public required string Display { get; init; }

    /// <summary>Fluent 图标字符（抠不到应用自带图标时的兜底）。</summary>
    public string Glyph { get; init; } = Glyphs.Chat;

    /// <summary>进程名（不含 .exe），用来「窗口存在就切过去」。</summary>
    public string? ProcessName { get; init; }

    /// <summary>没有窗口时启动用：exe 绝对路径，或 shell 能解析的东西。</summary>
    public string? LaunchTarget { get; init; }

    /// <summary>启动参数。</summary>
    public string? LaunchArguments { get; init; }

    /// <summary>找不到 exe 时的兜底 URL（比如网页版）。</summary>
    public string? FallbackUrl { get; init; }

    /// <summary>
    /// 已知的安装位置候选。按顺序试，第一个存在的就用。
    /// 之所以要写死几条，是因为豆包这类国产客户端不会装进 Program Files。
    /// </summary>
    public IReadOnlyList<string>? KnownPaths { get; init; }

    /// <summary>现在是开着还是关着（刷新时填）。</summary>
    public bool IsRunning { get; set; }

    /// <summary>本机是否装了它（找得到 exe 或进程在跑）。</summary>
    public bool IsInstalled { get; set; }

    /// <summary>
    /// 没有 exe 可抠图标时用的内置矢量标记（见 <see cref="AgentMark"/>）。
    /// 典型情况：opencode 这种命令行工具，本机没装也要能在列表里认出它。
    /// </summary>
    public string? MarkKind { get; init; }

    /// <summary>启动/切换时实际用到的 exe 路径（卡片用来抠它自己的图标）。</summary>
    public string? ResolvedExecutable { get; set; }
}

/// <summary>
/// 「助手」面板：当前有哪些 agent 在跑、点一下切回去；没跑的也可以直接拉起来。
/// </summary>
public static class AgentHub
{
    /// <summary>内置的几个助手。顺序就是卡片里的显示顺序。</summary>
    public static IReadOnlyList<AgentApp> Defaults { get; } =
    [
        new()
        {
            Id = "dsh",
            Display = "DeepSeek Harness",
            Glyph = Glyphs.Sparkle,
            ProcessName = "DeepSeek Harness",
            KnownPaths = [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "DeepSeek Harness", "DeepSeek Harness.exe")],
        },
        new()
        {
            Id = "chatgpt",
            Display = "ChatGPT",
            Glyph = Glyphs.Chat,
            ProcessName = "ChatGPT",
            FallbackUrl = "https://chatgpt.com/",
        },
        new()
        {
            Id = "doubao",
            Display = "豆包",
            Glyph = Glyphs.Music,
            ProcessName = "Doubao",
            // 豆包在 HKCU\...\App Paths\Doubao.exe 里登记了真实路径，
            // 这里再写一条已知位置兜底 —— 注册表被清掉时也不至于退到网页版。
            KnownPaths = [@"D:\HRSoftstore\Install\doubao\app\Doubao.exe"],
            FallbackUrl = "https://www.doubao.com/chat/",
        },
        new()
        {
            Id = "opencode",
            Display = "opencode",
            Glyph = Glyphs.Sparkle,
            ProcessName = "opencode",
            MarkKind = AgentMark.OpenCode,
            // opencode 是终端里的 TUI，没有自己的窗口；靠 Windows Terminal / conhost 承载。
            // 启动走 PATH 查找（npm 全局安装的 opencode.exe / opencode.cmd 都在 PATH 里）。
            // 不设 FallbackUrl：找不到就别去开网页，那不是"启动 opencode"。
        },
        new()
        {
            Id = "workbuddy",
            Display = "WorkBuddy",
            Glyph = Glyphs.Sparkle,
            ProcessName = "WorkBuddy",
            // 腾讯的 AI Agent 桌面端（Electron，安装包名 WorkBuddy-win32-x64-user-*.exe）。
            // 它会自己写 App Paths / 开始菜单快捷方式，两条路都能定位到真实 exe；
            // 这里再列几个常见安装位置兜底。
            KnownPaths =
            [
                @"%LOCALAPPDATA%\Programs\WorkBuddy\WorkBuddy.exe",
                @"%LOCALAPPDATA%\WorkBuddy\WorkBuddy.exe",
                @"%LOCALAPPDATA%\Programs\workbuddy\WorkBuddy.exe",
            ],
        },
        new()
        {
            Id = "claude",
            Display = "Claude",
            Glyph = Glyphs.Chat,
            ProcessName = "Claude",
            FallbackUrl = "https://claude.ai/new",
        },
        new()
        {
            Id = "cursor",
            Display = "Cursor",
            Glyph = Glyphs.Sparkle,
            ProcessName = "Cursor",
            FallbackUrl = "https://cursor.com/",
        },
        new()
        {
            Id = "gemini",
            Display = "Gemini",
            Glyph = Glyphs.Sparkle,
            ProcessName = "Gemini",
            FallbackUrl = "https://gemini.google.com/app",
        },
        new()
        {
            Id = "trae",
            Display = "Trae",
            Glyph = Glyphs.Sparkle,
            ProcessName = "Trae",
            FallbackUrl = "https://www.trae.ai/",
        },
    ];

    /// <summary>
    /// 探一遍每个助手的进程状态（只读，不改窗口），并按用户的显示开关过滤。
    ///
    /// <paramref name="visibility"/> 键不存在表示「自动」：装了就显示、没装就藏起来。
    /// 卡片和面板都只应该看到这个方法返回的列表，别直接遍历 <see cref="Defaults"/>。
    /// </summary>
    public static IReadOnlyList<AgentApp> RefreshStatus(IReadOnlyDictionary<string, bool>? visibility = null)
    {
        var list = new List<AgentApp>(Defaults.Count);
        foreach (var app in Defaults)
        {
            var probe = Probe(app);

            var visible = visibility is not null && visibility.TryGetValue(app.Id, out var forced)
                ? forced
                : probe.IsInstalled;

            if (visible)
            {
                list.Add(probe);
            }
        }

        return list;
    }

    /// <summary>不管显示开关，列出全部助手（设置界面的开关列表要用）。</summary>
    public static IReadOnlyList<AgentApp> ProbeAll()
        => Defaults.Select(Probe).ToList();

    /// <summary>探一个助手的运行状态与真实 exe 路径。</summary>
    private static AgentApp Probe(AgentApp app)
    {
        // 已经跑着的时候直接从进程里拿路径 —— 那是它真正的安装位置，
        // 比按名字猜目录准得多（用户可能装在 D 盘任意位置）。
        var runningPath = TryGetRunningPath(app);
        var running = runningPath is not null || IsRunning(app);
        var exe = runningPath ?? ResolveExecutable(app);

        return app with
        {
            IsRunning = running,
            IsInstalled = running || exe is not null,
            ResolvedExecutable = exe,
        };
    }

    /// <summary>从正在跑的进程里读可执行文件路径（读不到就返回 null）。</summary>
    private static string? TryGetRunningPath(AgentApp app)
    {
        if (string.IsNullOrWhiteSpace(app.ProcessName))
        {
            return null;
        }

        try
        {
            foreach (var process in Process.GetProcessesByName(app.ProcessName))
            {
                try
                {
                    var path = process.MainModule?.FileName;
                    if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                    {
                        return path;
                    }
                }
                catch
                {
                    // 受保护进程读不到 MainModule，跳过
                }
                finally
                {
                    process.Dispose();
                }
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"读取 {app.Id} 路径失败：{ex.Message}");
        }

        return null;
    }

    /// <summary>
    /// 按进程名去系统里问它的可执行文件路径。
    /// 给通知卡抠应用图标用：消息里带了进程名，就能拿到那个程序自己的 logo。
    /// </summary>
    public static string? FindRunningExecutable(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return null;
        }

        try
        {
            foreach (var process in Process.GetProcessesByName(processName))
            {
                try
                {
                    var path = process.MainModule?.FileName;
                    if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                    {
                        return path;
                    }
                }
                catch
                {
                    // 受保护进程（如商店应用）读不到 MainModule，跳过
                }
                finally
                {
                    process.Dispose();
                }
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"按进程名 {processName} 读取路径失败：{ex.Message}");
        }

        return null;
    }

    /// <summary>按内置助手表里的安装路径约定找 exe（进程没在跑时用）。</summary>
    public static string? ResolveExecutable(AgentApp app) => ResolveExecutableCore(app);

    private static bool IsRunning(AgentApp app)
    {
        if (string.IsNullOrWhiteSpace(app.ProcessName))
        {
            return false;
        }

        try
        {
            var processes = Process.GetProcessesByName(app.ProcessName);
            try
            {
                foreach (var process in processes)
                {
                    if (process.MainWindowHandle != nint.Zero)
                    {
                        return true;
                    }
                }

                // 有进程但还没出主窗口（正在启动）：也算开着。
                return processes.Length > 0;
            }
            finally
            {
                foreach (var process in processes)
                {
                    process.Dispose();
                }
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"探测 {app.Id} 失败：{ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// 点了某个助手：**窗口存在就切过去，否则启动**。
    /// 返回一句给用户看的说明（成功/失败都会回填到卡片状态行）。
    /// </summary>
    public static string LaunchOrActivate(AgentApp app)
    {
        Log.Info($"助手入口：{app.Id}（running={app.IsRunning}）");

        if (TryActivate(app))
        {
            return $"已切到 {app.Display}";
        }

        var exe = app.ResolvedExecutable ?? ResolveExecutable(app);
        if (exe is not null)
        {
            try
            {
                var info = new ProcessStartInfo
                {
                    FileName = exe,
                    UseShellExecute = true,
                    WorkingDirectory = Path.GetDirectoryName(exe) ?? string.Empty,
                };
                if (!string.IsNullOrWhiteSpace(app.LaunchArguments))
                {
                    info.Arguments = app.LaunchArguments;
                }

                Process.Start(info);
                return $"正在启动 {app.Display}";
            }
            catch (Exception ex)
            {
                Log.Warn($"启动 {app.Display} 失败：{ex.Message}");
            }
        }

        if (!string.IsNullOrWhiteSpace(app.FallbackUrl) && TryOpen(app.FallbackUrl))
        {
            return $"{app.Display} 本机没装，已在浏览器打开";
        }

        return $"找不到 {app.Display}，请在设置里指定路径";
    }

    /// <summary>按事件回跳：优先切进程窗口，其次开链接。</summary>
    public static string Navigate(AgentEvent evt)
    {
        if (AgentNavigator.Navigate(evt))
        {
            return "已跳转";
        }

        return "跳转失败";
    }

    private static bool TryActivate(AgentApp app)
    {
        if (string.IsNullOrWhiteSpace(app.ProcessName))
        {
            return false;
        }

        Process[] processes;
        try
        {
            processes = Process.GetProcessesByName(app.ProcessName);
        }
        catch (Exception ex)
        {
            Log.Debug($"查找进程 {app.ProcessName} 失败：{ex.Message}");
            return false;
        }

        try
        {
            foreach (var process in processes)
            {
                var handle = process.MainWindowHandle;
                if (handle == nint.Zero)
                {
                    continue;
                }

                if (NativeMethods.IsIconic(handle))
                {
                    NativeMethods.ShowWindow(handle, 9 /* SW_RESTORE */);
                }

                NativeMethods.SetForegroundWindow(handle);
                return true;
            }

            return false;
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }
    }

    /// <summary>
    /// 找这个助手的可执行文件。顺序：
    /// 1. 显式配置的 LaunchTarget；
    /// 2. 这个助手已知的安装位置（写死的候选）；
    /// 3. **注册表 App Paths**（程序自己登记的 exe 位置，最权威）；
    /// 4. 常见安装目录（LocalAppData\Programs、Program Files）；
    /// 5. PATH。
    ///
    /// 第 3 步是后加的，起因：豆包装在 <c>D:\HRSoftstore\Install\doubao\app\</c>
    /// 这种非常规目录，前面几步全都猜不到，于是每次点「豆包」都被当成"没装"、
    /// 退到网页版 —— 明明本机装的是桌面客户端。
    /// 而它自己在注册表 <c>App Paths\Doubao.exe</c> 里登记了真实路径。
    /// </summary>
    internal static string? ResolveExecutableCore(AgentApp? app)
    {
        if (app is null)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(app.LaunchTarget))
        {
            return File.Exists(app.LaunchTarget) ? app.LaunchTarget : null;
        }

        if (app.KnownPaths is { Count: > 0 })
        {
            foreach (var known in app.KnownPaths)
            {
                // 允许写 %LOCALAPPDATA% 这类占位符 —— 不同人的安装盘符不一样。
                var expanded = Environment.ExpandEnvironmentVariables(known);
                if (File.Exists(expanded))
                {
                    return expanded;
                }
            }
        }

        // 这个名字既可能是进程名也可能是显示名；两个都试。
        // （豆包显示名是中文，进程名是 Doubao，App Paths 里登记的是 Doubao.exe）
        foreach (var name in new[] { app.ProcessName, app.Display })
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            var registered = ResolveFromAppPaths(name);
            if (registered is not null)
            {
                return registered;
            }
        }

        // 开始菜单快捷方式：绝大多数桌面应用都会在这里留一条，
        // 而且指向真实安装位置 —— 装到 D 盘任意目录也能找出来。
        foreach (var name in new[] { app.Display, app.ProcessName })
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            var fromMenu = ResolveFromStartMenu(name);
            if (fromMenu is not null)
            {
                return fromMenu;
            }
        }

        if (string.IsNullOrWhiteSpace(app.ProcessName))
        {
            return null;
        }

        var fileName = app.ProcessName + ".exe";
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

        // 常见 Electron 安装布局：<root>\Programs\<Name>\<Name>.exe
        //                          <root>\<Name>\<Name>.exe
        var candidates = new[]
        {
            Path.Combine(local, "Programs", app.ProcessName, fileName),
            Path.Combine(local, "Programs", app.Display, fileName),
            Path.Combine(programFiles, app.ProcessName, fileName),
            Path.Combine(programFiles, app.Display, fileName),
            Path.Combine(programFilesX86, app.ProcessName, fileName),
        };

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        // PATH 里找
        var pathVariable = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var directory in pathVariable.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(directory.Trim(), fileName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch
            {
                // PATH 里有非法字符就跳过
            }
        }

        return null;
    }

    /// <summary>
    /// 从开始菜单的 <c>.lnk</c> 里读目标 exe。
    ///
    /// 这是覆盖面最广的一招：App Paths 只有守法程序才写，目录猜测只能覆盖
    /// Electron 默认布局，而装到 D 盘任意目录的国产客户端（豆包、WorkBuddy 之类）
    /// 基本都会在开始菜单留一条快捷方式，那条快捷方式指向的就是真实 exe。
    ///
    /// 用 <c>WScript.Shell</c> 的 COM 接口读，避免自己解析 .lnk 二进制格式。
    /// </summary>
    private static string? ResolveFromStartMenu(string name)
    {
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null)
            {
                return null;
            }

            var shell = Activator.CreateInstance(shellType);
            if (shell is null)
            {
                return null;
            }

            foreach (var lnk in StartMenuShortcuts.Value)
            {
                var fileName = Path.GetFileNameWithoutExtension(lnk);
                if (fileName.IndexOf(name, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                var shortcut = shellType.InvokeMember(
                    "CreateShortcut",
                    System.Reflection.BindingFlags.InvokeMethod,
                    null,
                    shell,
                    [lnk]);

                if (shortcut is null)
                {
                    continue;
                }

                var target = shellType.InvokeMember(
                    "TargetPath",
                    System.Reflection.BindingFlags.GetProperty,
                    null,
                    shortcut,
                    null) as string;

                if (!string.IsNullOrWhiteSpace(target)
                    && target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    && File.Exists(target))
                {
                    Log.Debug($"开始菜单命中 {name}：{target}");
                    return target;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"查开始菜单快捷方式失败（{name}）：{ex.Message}");
        }

        return null;
    }

    /// <summary>
    /// 开始菜单里所有 <c>.lnk</c> 的完整路径，进程内只收集一次。
    ///
    /// **不能直接用 <c>SearchOption.AllDirectories</c>**：开始菜单里有个叫「程序」的
    /// 联接指向 <c>%ProgramData%\...\Programs</c>，递归进去会抛
    /// <c>UnauthorizedAccessException</c>，而那个异常会把整次枚举中断 ——
    /// 结果就是「装了却找不到」对所有人都成立。所以这里自己走栈，
    /// 每个目录单独 try/catch，进不去的跳过。
    ///
    /// 只收集一次也是必要的：8 个助手 × 每次刷新 2 个候选名，重复全盘枚举会很卡。
    /// </summary>
    private static readonly Lazy<List<string>> StartMenuShortcuts = new(CollectStartMenuShortcuts);

    private static List<string> CollectStartMenuShortcuts()
    {
        var found = new List<string>();
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
        };

        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            {
                continue;
            }

            var pending = new Stack<string>();
            pending.Push(root);

            while (pending.Count > 0)
            {
                var directory = pending.Pop();

                try
                {
                    foreach (var lnk in Directory.EnumerateFiles(directory, "*.lnk"))
                    {
                        found.Add(lnk);
                    }
                }
                catch (Exception ex)
                {
                    // 单个目录没权限不影响其它目录。
                    Log.Debug($"跳过开始菜单目录 {directory}：{ex.Message}");
                }

                try
                {
                    foreach (var child in Directory.EnumerateDirectories(directory))
                    {
                        pending.Push(child);
                    }
                }
                catch (Exception ex)
                {
                    Log.Debug($"跳过开始菜单子目录 {directory}：{ex.Message}");
                }
            }
        }

        Log.Debug($"开始菜单快捷方式共 {found.Count} 条");
        return found;
    }

    /// <summary>
    /// 读注册表 App Paths：<c>Software\Microsoft\Windows\CurrentVersion\App Paths\&lt;name&gt;.exe</c>
    /// 的默认值就是程序自己登记的 exe 全路径。
    ///
    /// 先查 HKCU 再查 HKLM —— 用户级安装（如豆包装在 D 盘任意目录）通常只写 HKCU。
    /// </summary>
    private static string? ResolveFromAppPaths(string name)
    {
        var fileName = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name : name + ".exe";
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
                using var key = baseKey.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\{fileName}");
                if (key?.GetValue(null) is string raw && !string.IsNullOrWhiteSpace(raw))
                {
                    var path = Environment.ExpandEnvironmentVariables(raw.Trim().Trim('"'));
                    if (File.Exists(path))
                    {
                        return path;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Debug($"查 App Paths 失败（{hive}\\{fileName}）：{ex.Message}");
            }
        }

        return null;
    }

    private static bool TryOpen(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn($"打开 {target} 失败：{ex.Message}");
            return false;
        }
    }
}
