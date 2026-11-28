using System.Diagnostics;
using System.IO;
using System.Text;

namespace TaskbarPulse.Agents;

/// <summary>把用户点到的那条通知「带过去」：排队会话跳转 / 切窗口。</summary>
public static class AgentNavigator
{
    /// <summary>
    /// 由 App 在启动时注入。有它才能让 DSH 跳到「那条具体对话」；
    /// 没有它就只能切到应用窗口。
    /// </summary>
    public static NavigateBridge? Bridge { get; set; }

    /// <summary>
    /// 把用户点到的那条通知「带过去」。
    ///
    /// 顺序：排队会话跳转 → 切到应用主窗口 → 启动应用。
    ///
    /// 曾经有过「有工作目录就打开资源管理器」这一步，是错的：
    /// 用户点的是「回到那个对话」，弹出一个文件夹只会制造困惑。
    /// 现在彻底不碰工作目录。
    /// </summary>
    public static bool Navigate(AgentEvent evt)
    {
        var queued = false;

        // ① 让 DSH 的 client 侧插件跳到这条会话。
        //    深链接 `dsh://session/<id>` 实测无效（协议注册了，但桌面端不路由），
        //    所以改走本机 HTTP 接力：这里排队，渲染层轮询取走后调 openSession。
        if (Bridge is { IsRunning: true } bridge &&
            !string.IsNullOrWhiteSpace(evt.SessionId) &&
            string.Equals(evt.Source, "dsh", StringComparison.OrdinalIgnoreCase))
        {
            bridge.Request(evt.SessionId);
            queued = true;
        }

        // ② 切到应用主窗口（排队之后立刻切，用户能马上看到）。
        if (TryActivateProcess(evt.ProcessName))
        {
            Log.Info(queued
                ? $"通知跳转：已排队会话 {evt.SessionId}，并切到 {evt.ProcessName}"
                : $"通知跳转：切到 {evt.ProcessName}");
            return true;
        }

        // ③ 应用没在跑，启动它。
        if (TryActivateProcess(evt.ProcessName, allowStart: true))
        {
            Log.Info($"通知跳转：启动 {evt.ProcessName}");
            return true;
        }

        if (queued)
        {
            // 窗口没切成功，但跳转请求还在队列里，等 DSH 起来就能生效。
            Log.Warn($"通知跳转：没能切到 {evt.ProcessName}，跳转请求已排队");
            return true;
        }

        Log.Warn($"通知跳转失败：既打不开链接，也找不到进程 {evt.ProcessName}");
        return false;
    }

    /// <summary>
    /// 把某个进程的主窗口提到前台。
    ///
    /// 为什么不用 <see cref="Process.MainWindowHandle"/>：Electron 应用会派生出十几个
    /// 同名进程（本机 dsh 有 10 个），真正持有窗口的那个往往不是主 PID，
    /// 而且访问别的进程可能抛 <see cref="InvalidOperationException"/>，
    /// 逐个 continue 之后就再也找不到窗口了 —— 这正是「点通知没反应」的原因。
    /// 所以这里改为枚举所有顶层窗口，按进程 ID 归属 + 有标题 + 尺寸合理来挑。
    /// </summary>
    private static bool TryActivateProcess(string? processName, bool allowStart = false)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return false;
        }

        var name = Path.GetFileNameWithoutExtension(processName.Trim());
        var pids = new HashSet<uint>();
        try
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                pids.Add((uint)process.Id);
                process.Dispose();
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"查找进程 {name} 失败：{ex.Message}");
        }

        if (pids.Count > 0)
        {
            var handle = FindMainWindow(pids);
            if (handle != nint.Zero)
            {
                if (NativeMethods.IsIconic(handle))
                {
                    NativeMethods.ShowWindow(handle, NativeMethods.SW_RESTORE);
                }

                if (NativeMethods.SetForegroundWindow(handle))
                {
                    return true;
                }

                Log.Debug($"SetForegroundWindow 失败（hwnd=0x{handle:X}）");
                return false;
            }

            Log.Debug($"{name} 在运行（{pids.Count} 个进程），但没有可用的主窗口");
        }

        if (!allowStart)
        {
            return false;
        }

        // 只有真的能解析到 exe 才启动。
        // 事件里的 processName 可能只是个显示名（比如「DeepSeek Harness」带空格），
        // 直接 Process.Start 会抛「系统找不到指定的文件」，日志看着像出了大错。
        var app = AgentHub.Defaults.FirstOrDefault(
            a => string.Equals(Path.GetFileNameWithoutExtension(a.ProcessName), name, StringComparison.OrdinalIgnoreCase));
        var exe = app is null ? null : AgentHub.ResolveExecutableCore(app);
        if (string.IsNullOrWhiteSpace(exe))
        {
            Log.Debug($"{processName} 没有可启动的 exe，放弃启动");
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo { FileName = exe, UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn($"启动 {exe} 失败：{ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// 在这些 PID 的顶层窗口里挑一个「像主窗口」的：
    /// 有非空标题、宽度够大（过滤掉 159x27 那种最小化占位窗）。
    /// 优先当前会话标题——它的特征是「标题 — 应用名」。
    /// </summary>
    private static nint FindMainWindow(HashSet<uint> pids)
    {
        nint best = nint.Zero;
        var bestArea = 0;

        NativeMethods.EnumWindows((hWnd, _) =>
        {
            NativeMethods.GetWindowThreadProcessId(hWnd, out var pid);
            if (!pids.Contains(pid) || !NativeMethods.IsWindowVisible(hWnd))
            {
                return true;
            }

            var length = NativeMethods.GetWindowTextLengthW(hWnd);
            if (length <= 0)
            {
                return true;
            }

            if (!NativeMethods.GetWindowRect(hWnd, out var rect))
            {
                return true;
            }

            var width = rect.Right - rect.Left;
            var height = rect.Bottom - rect.Top;

            // 最小化到屏幕外时系统给的是 159x27 这种占位尺寸，不是真窗口 ——
            // 但**最小化的窗口正是这种尺寸**，所以要先把 IsIconic 排除掉，
            // 否则用户把 dsh 最小化之后，点通知就会被判成「没有主窗口」而转去启动新实例。
            if (!NativeMethods.IsIconic(hWnd) && (width < 240 || height < 120))
            {
                return true;
            }

            var area = width * height;
            if (area > bestArea)
            {
                bestArea = area;
                best = hWnd;
            }

            return true;
        }, nint.Zero);

        return best;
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
