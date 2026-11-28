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
