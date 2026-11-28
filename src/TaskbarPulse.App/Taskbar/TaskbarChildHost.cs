using System.Runtime.InteropServices;

namespace TaskbarPulse;

/// <summary>
/// 把面板窗口挂成任务栏窗口的**子窗口**。
///
/// 为什么必须这么做（实测结论，v0.3.0 之前一直踩的坑）：
/// Win11 的任务栏（`Shell_TrayWnd`）是 TOPMOST，并且它的按钮区是画在
/// `Windows.UI.Composition.DesktopWindowContentBridge` 这套 XAML 合成层里的。
/// 我们自己开的 WPF 窗口哪怕设了 `HWND_TOPMOST`、每 400ms 重申一次 z 序，
/// 屏幕上依然什么都看不到 —— 窗口存在、元素状态正常、UIA 能枚举到每个按钮，
/// 但像素被任务栏整块盖住（`CopyFromScreen` 采到的是任务栏自己的颜色，
/// `PrintWindow` 还它一张全黑）。
///
/// TaskbarLyrics 用的是同一招：`SetParent(hwnd, Shell_TrayWnd)`。
/// 做了子窗口之后，面板由 explorer 的窗口管理器一起画，层次天然正确；
/// 任务栏换边时我们只需要改子窗口在**任务栏客户区坐标**里的位置。
///
/// 注意两点：
/// ① 挂成子窗口后，之前的 DPI/坐标都变成相对任务栏客户区，`WindowFromPoint`
///    之类的屏幕坐标 API 需要换算；
/// ② 任务栏被 explorer 重建（换边、崩溃恢复）时子窗口会被连带销毁，
///    所以 `MainWindow` 要能检测父窗口失效并重建窗口。
/// </summary>
internal static class TaskbarChildHost
{
    private const int GWL_STYLE = -16;
    private const long WS_CHILD = 0x40000000L;
    private const long WS_POPUP = unchecked((long)0x80000000);
    private const long WS_CAPTION = 0x00C00000L;
    private const long WS_THICKFRAME = 0x00040000L;
    private const long WS_EX_TOOLWINDOW = 0x00000080L;
    private const long WS_EX_NOACTIVATE = 0x08000000L;
    private const long WS_EX_APPWINDOW = 0x00040000L;

    /// <summary>
    /// 已经成功挂上去的父窗口。用它而不是每次问 <c>GetParent</c>，
    /// 因为任务栏重排期间 <c>GetParent</c> 会短暂返回 0 或中间容器，
    /// 导致每个 ticker 都当成「还没挂」重新 SetParent 一次 ——
    /// 那会把 WPF 渲染管线打断（歌词不刷新、进度条闪烁、日志刷屏）。
    /// </summary>
    private static nint _attachedParent;

    /// <summary>窗口句柄换了（重建）就作废缓存。</summary>
    private static nint _attachedHwnd;

    /// <summary>当前窗口是否已经挂成 <paramref name="parent"/> 的子窗口。</summary>
    public static bool IsAttached(nint hwnd, nint parent)
    {
        if (hwnd == nint.Zero || parent == nint.Zero)
        {
            return false;
        }

        // 同一个窗口 + 同一个父，就认为已挂好 —— 但还要确认那个父窗口**还活着**。
        // 换深浅主题 / 换壁纸时 explorer 会重建任务栏窗口：旧 hwnd 变成野句柄，
        // 我们缓存里说「已挂好」，实际子窗口早就跟着父窗口一起消失了。
        // 表现为面板凭空不见（任务栏左端空着），日志却一切正常。
        if (_attachedHwnd != hwnd || _attachedParent != parent)
        {
            return false;
        }

        if (!NativeMethods.IsWindow(parent))
        {
            _attachedHwnd = nint.Zero;
            _attachedParent = nint.Zero;
            Log.Info($"任务栏窗口已失效（0x{parent:X}），面板需要重新挂载");
            return false;
        }

        return true;
    }

    /// <summary>
    /// 把 <paramref name="hwnd"/> 挂到任务栏下面。
    /// 会顺手把窗口样式改成 WS_CHILD（去掉 popup/caption），并保留
    /// TOOLWINDOW + NOACTIVATE —— 子窗口不该抢焦点，也不该出现在 Alt+Tab 里。
    /// </summary>
    public static bool Attach(nint hwnd, nint taskbar)
    {
        if (hwnd == nint.Zero || taskbar == nint.Zero)
        {
            return false;
        }

        // 已经挂在这个任务栏下面就直接返回：SetParent 即使是同一个父窗口也会
        // 触发一次完整的重新挂载（子窗口被摘掉再插回去），ticker 每 700ms 调一次
        // 会把 WPF 的渲染管线打断 —— 表现为歌词不刷新、进度条闪烁、日志刷屏。
        if (IsAttached(hwnd, taskbar))
        {
            return true;
        }

        try
        {
            var style = NativeMethods.GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64();
            style &= ~WS_POPUP;
            style &= ~WS_CAPTION;
            style &= ~WS_THICKFRAME;
            style |= WS_CHILD;
            NativeMethods.SetWindowLongPtr(hwnd, GWL_STYLE, new nint(style));

            var exStyle = NativeMethods.GetWindowLongPtr(hwnd, -20).ToInt64();
            exStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
            exStyle &= ~WS_EX_APPWINDOW;
            NativeMethods.SetWindowLongPtr(hwnd, -20, new nint(exStyle));

            NativeMethods.SetParent(hwnd, taskbar);
            _attachedHwnd = hwnd;
            _attachedParent = taskbar;
            Log.Info($"面板已挂成任务栏子窗口：hwnd=0x{hwnd:X} parent=0x{taskbar:X}");
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn($"挂任务栏子窗口失败：{ex.Message}");
            return false;
        }
    }

    /// <summary>脱离任务栏，把窗口样式恢复成普通的无边框弹窗。</summary>
    public static void Detach(nint hwnd)
    {
        if (hwnd == nint.Zero)
        {
            return;
        }

        try
        {
            NativeMethods.SetParent(hwnd, nint.Zero);
            _attachedHwnd = nint.Zero;
            _attachedParent = nint.Zero;

            var style = NativeMethods.GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64();
            style &= ~WS_CHILD;
            style |= WS_POPUP;
            NativeMethods.SetWindowLongPtr(hwnd, GWL_STYLE, new nint(style));
        }
        catch (Exception ex)
        {
            Log.Warn($"脱离任务栏失败：{ex.Message}");
        }
    }
}
