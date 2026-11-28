using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using TaskbarPulse.Settings;

namespace TaskbarPulse;

/// <summary>主窗口需要的最小原生窗口操作（获取/设置样式、DPI、窗口消息）。</summary>
public static class WindowNative
{
    public static IntPtr GetWindowLongPtr(nint hwnd, int index) =>
        IntPtr.Size == 8 ? GetWindowLongPtr64(hwnd, index) : new IntPtr(GetWindowLong32(hwnd, index));

    public static IntPtr SetWindowLongPtr(nint hwnd, int index, IntPtr value) =>
        IntPtr.Size == 8 ? SetWindowLongPtr64(hwnd, index, value) : new IntPtr(SetWindowLong32(hwnd, index, value.ToInt32()));

    public static double GetDpiScale(nint hwnd)
    {
        var dpi = hwnd != IntPtr.Zero ? NativeMethods.GetDpiForWindow(hwnd) : 96;
        return dpi <= 0 ? 1.0 : dpi / 96.0;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLong32(nint hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr64(nint hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong32(nint hwnd, int index, int value);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr64(nint hwnd, int index, IntPtr value);
}

/// <summary>
/// 让系统标题栏跟着我们的深浅走。
///
/// 不设的话，用户把「默认应用模式」设成深色、但「Windows 模式」设成浅色时，
/// 我们的深色窗口会顶一条白色标题栏；反过来关了「跟随系统」也会不搭。
/// 这个属性不改变客户区，只让 non-client 区域（标题栏/边框）用深色画。
/// </summary>
public static class WindowTheme
{
    // 20 是 Win10 2004+ / Win11 的属性号，19 是更早的编号，两个都试一遍。
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaUseImmersiveDarkModeLegacy = 19;

    public static void Apply(nint hwnd, bool dark)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        var value = dark ? 1 : 0;
        if (DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref value, sizeof(int)) != 0)
        {
            _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkModeLegacy, ref value, sizeof(int));
        }
    }

    [DllImport("dwmapi.dll", SetLastError = true)]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
}

/// <summary>
/// 用一个「不透明 + DWM 圆角」的窗口，换回 ClearType。
///
/// WPF 的 <c>AllowsTransparency=true</c> 会把窗口变成 WS_EX_LAYERED，而系统在分层窗口上
/// 一律禁用 ClearType，只剩灰度抗锯齿 —— 小字号在深色底上看起来就是「糊」。
/// 改成不透明窗口后我们自己画不出圆角外的透明区域，但 Win11 的 DWM 能替我们把窗口
/// 四角磨圆（DWMWA_WINDOW_CORNER_PREFERENCE），弧度还是带抗锯齿的。
/// </summary>
public static class WindowCorners
{
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;

    public static void Apply(nint hwnd, bool round = true)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        // 注意：这里**不要**加 WS_THICKFRAME。
        // 试过——加上之后 DWM 依然不给磨圆，反而让窗口多出 7~8px 的不可见边框，
        // GetWindowRect 把边框算进去、WPF 内容整体内缩，卡片位置和尺寸全歪。
        // 圆角改由 ApplyRoundedRegion 真正剪出来。

        // DWMWCP_ROUND = 2（小圆角，8px 左右，和 Win11 浮层一致）
        var preference = round ? 2 : 1;
        _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref preference, sizeof(int));

        // 不透明窗口默认会有一圈 1px 的强调色边框，浮层不需要，涂成「无边框」。
        var none = unchecked((int)0xFFFFFFFE);
        _ = DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref none, sizeof(int));
    }

    private const long WsThickFrame = 0x00040000L;

    /// <summary>
    /// 用窗口区域（region）真的把四角剪掉。
    ///
    /// 实测在这台机器上，无边框 WS_POPUP 窗口即使设了 DWMWA_WINDOW_CORNER_PREFERENCE，
    /// DWM 也不给磨圆（8 倍放大后角仍是直角）。所以改用 SetWindowRgn：形状是硬的
    /// （没有 alpha 抗锯齿），但 8px 的小圆角在深色底上看不出锯齿，
    /// 换来的是窗口可以不透明、文字能用 ClearType。
    /// 尺寸由调用方传（WPF 的 ActualWidth/Height × DPI），**不要用 GetWindowRect**：
    /// 那个矩形可能把 DWM 的不可见边框算进去，剪出来会偏大。
    /// 窗口尺寸变化后必须重设，否则区域保持旧尺寸。
    /// </summary>
    public static void ApplyRoundedRegion(nint hwnd, int widthPx, int heightPx, int radiusPx)
    {
        if (hwnd == IntPtr.Zero || radiusPx <= 0 || widthPx <= 0 || heightPx <= 0)
        {
            return;
        }

        // +1：CreateRoundRectRgn 的右/下是开区间，不加会把最外一列像素剪掉。
        var region = CreateRoundRectRgn(0, 0, widthPx + 1, heightPx + 1, radiusPx * 2, radiusPx * 2);
        if (region == IntPtr.Zero)
        {
            return;
        }

        // SetWindowRgn 成功时由系统接管 region，不需要（也不能）自己删。
        if (SetWindowRgn(hwnd, region, true) == 0)
        {
            _ = DeleteObject(region);
        }
    }

    [DllImport("gdi32.dll")]
    private static extern nint CreateRoundRectRgn(int left, int top, int right, int bottom, int ellipseWidth, int ellipseHeight);

    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(nint hwnd, nint region, bool redraw);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(nint obj);

    [DllImport("dwmapi.dll", SetLastError = true)]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
}

/// <summary>
/// 任务栏变化监听：WinEvent 钩子（任务栏移动/改尺寸/重生）+ 定时兜底。
/// 用户把任务栏从顶部拖到底部/侧边时，explorer 不一定广播 WM_SETTINGCHANGE，
/// 所以两条路一起走。
/// </summary>
public sealed class TaskbarWatcher : IDisposable
{
    private readonly MainWindow _window;
    private readonly NativeMethods.WinEventProc _callback;
    private readonly System.Timers.Timer _poll;
    private IntPtr _hook;
    private long _lastRequest;
    private bool _disposed;

    public TaskbarWatcher(MainWindow window, double pollMilliseconds = 1200)
    {
        _window = window;
        _callback = OnWinEvent;
        _poll = new System.Timers.Timer(pollMilliseconds) { AutoReset = true };
        _poll.Elapsed += (_, _) => Request();
    }

    public void Start()
    {
        // 任务栏容器自身的移动/改尺寸
        _hook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_OBJECT_LOCATIONCHANGE,
            NativeMethods.EVENT_OBJECT_LOCATIONCHANGE,
            IntPtr.Zero,
            _callback,
            0,
            0,
            NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);

        _poll.Start();
        Log.Debug($"任务栏监听已启动，hook={_hook}");
    }

    private void OnWinEvent(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        // 只关心任务栏本体与它的直接容器，避免被普通窗口的拖动刷屏
        if (!IsTaskbarLikeWindow(hwnd))
        {
            return;
        }

        Request();
    }

    private static bool IsTaskbarLikeWindow(IntPtr hwnd)
    {
        var shell = NativeMethods.FindWindowW("Shell_TrayWnd", null);
        if (shell != IntPtr.Zero && (hwnd == shell || NativeMethods.GetParent(hwnd) == shell))
        {
            return true;
        }

        var buffer = new System.Text.StringBuilder(64);
        if (NativeMethods.GetClassNameW(hwnd, buffer, buffer.Capacity) <= 0)
        {
            return false;
        }

        var name = buffer.ToString();
        return name.StartsWith("Shell_TrayWnd", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>合并 400ms 内的重复请求，避免拖动任务栏时把 UI 线程打满。</summary>
    private void Request()
    {
        if (_disposed || Interlocked.Read(ref _lastRequest) > Environment.TickCount64 - 400)
        {
            return;
        }

        Interlocked.Exchange(ref _lastRequest, Environment.TickCount64);
        try
        {
            _window.Dispatcher.BeginInvoke(() =>
            {
                if (!_disposed)
                {
                    _window.RefreshTaskbar();
                }
            });
        }
        catch (Exception ex)
        {
            Log.Debug($"任务栏监听派发失败：{ex.Message}");
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _poll.Stop();
        _poll.Dispose();
        if (_hook != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_hook);
            _hook = IntPtr.Zero;
        }
    }
}

/// <summary>把 WPF 窗口收到的消息转发给 MainWindow。</summary>
public sealed class WindowCallbacks
{
    private readonly MainWindow _window;
    private nint _handle;
    private HwndSource? _source;

    public WindowCallbacks(MainWindow window) => _window = window;

    public void Attach(nint handle)
    {
        _handle = handle;
        _source = HwndSource.FromHwnd(handle);
        _source?.AddHook(Hook);
    }

    public void Detach()
    {
        _source?.RemoveHook(Hook);
        _source = null;
    }

    private nint Hook(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        const int WM_SETTINGCHANGE = 0x001A;
        const int WM_DISPLAYCHANGE = 0x007E;
        const int WM_DPICHANGED = 0x02E0;
        var appBarMessage = (int)(NativeMethods.WM_APP + 101);

        if (msg == appBarMessage || msg == WM_SETTINGCHANGE || msg == WM_DISPLAYCHANGE || msg == WM_DPICHANGED)
        {
            _window.RefreshTaskbar();
        }

        return IntPtr.Zero;
    }
}
