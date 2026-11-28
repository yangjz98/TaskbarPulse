namespace TaskbarPulse;

/// <summary>
/// 通过 SHAppBarMessage 把窗口注册成 AppBar 并停靠，让桌面工作区为面板让出空间。
/// </summary>
public sealed class AppBarDock : IDisposable
{
    private nint _hwnd;
    private readonly uint _callbackMessage;
    private uint _edge = NativeMethods.ABE_LEFT;
    private bool _registered;
    private bool _disposed;

    public AppBarDock(nint hwnd, uint callbackMessage = NativeMethods.WM_APP + 101)
    {
        _hwnd = hwnd;
        _callbackMessage = callbackMessage;
    }

    public bool IsRegistered => _registered;

    /// <summary>当前绑定（或即将绑定）的窗口句柄。</summary>
    public nint WindowHandle
    {
        get => _hwnd;
        set => _hwnd = value;
    }

    /// <summary>最近一次停靠后由 shell 确认的矩形。</summary>
    public NativeMethods.RECT DockedRect { get; private set; }

    /// <summary>注册 AppBar（窗口销毁前必须移除）。</summary>
    public bool Register()
    {
        if (_registered || _hwnd == nint.Zero)
        {
            return _registered;
        }

        var data = CreateAppBarData();
        var result = NativeMethods.SHAppBarMessage(NativeMethods.ABM_NEW, ref data);
        _registered = result != 0;
        return _registered;
    }

    /// <summary>把窗口停靠到期望矩形，返回 shell 实际接受的位置。</summary>
    public bool SetPosition(NativeMethods.RECT desired, uint edge)
    {
        if (!_registered)
        {
            Register();
            if (!_registered)
            {
                return false;
            }
        }

        _edge = edge;
        var data = CreateAppBarData();
        data.uEdge = _edge;
        data.rc = desired;
        NativeMethods.SHAppBarMessage(NativeMethods.ABM_QUERYPOS, ref data);

        // QUERYPOS 只保证不与其他 AppBar 冲突，需要按返回的矩形向屏幕内部收边。
        var accepted = data.rc;
        accepted.Left = desired.Left;
        accepted.Top = desired.Top;
        switch (data.uEdge)
        {
            case NativeMethods.ABE_LEFT:
                accepted.Right = accepted.Left + desired.Width;
                break;
            case NativeMethods.ABE_RIGHT:
                accepted.Left = accepted.Right - desired.Width;
                break;
            case NativeMethods.ABE_TOP:
                accepted.Bottom = accepted.Top + desired.Height;
                break;
            default:
                accepted.Top = accepted.Bottom - desired.Height;
                break;
        }

        // uEdge 是输入参数：SHAppBarMessage 不会替我们选择边缘，必须自己填。
        data.uEdge = _edge;
        data.rc = accepted;
        NativeMethods.SHAppBarMessage(NativeMethods.ABM_SETPOS, ref data);
        DockedRect = data.rc;
        return data.rc.Width > 0 && data.rc.Height > 0;
    }

    /// <summary>撤销 AppBar 注册，把空间还给 shell。</summary>
    public void Remove()
    {
        if (!_registered)
        {
            return;
        }

        var data = CreateAppBarData();
        NativeMethods.SHAppBarMessage(NativeMethods.ABM_REMOVE, ref data);
        _registered = false;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Remove();
    }

    private NativeMethods.APPBARDATA CreateAppBarData() => new()
    {
        cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.APPBARDATA>(),
        hWnd = _hwnd,
        uCallbackMessage = _callbackMessage,
    };

    /// <summary>读取当前是否存在自动隐藏的任务栏（用于决定面板是否下沉）。</summary>
    public static int GetAppBarState()
    {
        var data = new NativeMethods.APPBARDATA
        {
            cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.APPBARDATA>(),
        };
        return (int)NativeMethods.SHAppBarMessage(NativeMethods.ABM_GETSTATE, ref data);
    }

    public static bool IsTaskbarAutoHidden => (GetAppBarState() & NativeMethods.ABS_AUTOHIDE) != 0;
}
