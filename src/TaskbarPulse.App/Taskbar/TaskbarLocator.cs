namespace TaskbarPulse;

/// <summary>枚举主任务栏与各显示器的副任务栏，读取几何与工作区。</summary>
public static class TaskbarLocator
{
    private const string PrimaryTaskbarClass = "Shell_TrayWnd";
    private const string SecondaryTaskbarClass = "Shell_SecondaryTrayWnd";

    /// <summary>列出当前所有任务栏窗口（主 + 副）。</summary>
    public static IReadOnlyList<nint> FindTaskbarWindows()
    {
        var list = new List<nint>();
        var primary = NativeMethods.FindWindowW(PrimaryTaskbarClass, null);
        if (primary != nint.Zero)
        {
            list.Add(primary);
        }

        var current = nint.Zero;
        while (true)
        {
            current = NativeMethods.FindWindowExW(nint.Zero, current, SecondaryTaskbarClass, null);
            if (current == nint.Zero)
            {
                break;
            }

            list.Add(current);
        }

        return list;
    }

    /// <summary>探测某个任务栏窗口当前的几何信息。</summary>
    public static TaskbarSnapshot Describe(nint taskbarHandle)
    {
        if (taskbarHandle == nint.Zero || !NativeMethods.IsWindow(taskbarHandle))
        {
            return TaskbarSnapshot.Empty;
        }

        if (!NativeMethods.GetWindowRect(taskbarHandle, out var taskbarRect))
        {
            return TaskbarSnapshot.Empty;
        }

        var monitor = NativeMethods.MonitorFromWindow(taskbarHandle, NativeMethods.MONITOR_DEFAULTTONEAREST);
        NativeMethods.RECT monitorRect;
        NativeMethods.RECT workArea;
        string device;
        if (MonitorMethods.TryGetMonitorFull(monitor, out var full))
        {
            monitorRect = full.rcMonitor;
            workArea = full.rcWork;
            device = full.szDevice ?? string.Empty;
        }
        else
        {
            monitorRect = taskbarRect;
            workArea = taskbarRect;
            device = string.Empty;
        }

        return new TaskbarSnapshot(
            taskbarHandle,
            monitor,
            DetectEdge(taskbarRect, monitorRect),
            taskbarRect,
            monitorRect,
            workArea,
            device);
    }

    /// <summary>根据任务栏矩形相对显示器边界的位置推断停靠边。</summary>
    public static TaskbarEdge DetectEdge(NativeMethods.RECT taskbar, NativeMethods.RECT monitor)
    {
        var toTop = Math.Abs(taskbar.Top - monitor.Top);
        var toBottom = Math.Abs(monitor.Bottom - taskbar.Bottom);
        var toLeft = Math.Abs(taskbar.Left - monitor.Left);
        var toRight = Math.Abs(monitor.Right - taskbar.Right);

        var best = Math.Min(Math.Min(toTop, toBottom), Math.Min(toLeft, toRight));
        if (taskbar.Width >= taskbar.Height)
        {
            if (best == toTop || (best == toBottom && toTop < 2))
            {
                return TaskbarEdge.Top;
            }

            if (best == toBottom)
            {
                return TaskbarEdge.Bottom;
            }

            return taskbar.Top <= monitor.Top + (monitor.Height / 2) ? TaskbarEdge.Top : TaskbarEdge.Bottom;
        }

        if (best == toLeft)
        {
            return TaskbarEdge.Left;
        }

        if (best == toRight)
        {
            return TaskbarEdge.Right;
        }

        return taskbar.Left <= monitor.Left + (monitor.Width / 2) ? TaskbarEdge.Left : TaskbarEdge.Right;
    }

    /// <summary>
    /// 映射成 AppBar 的 ABE_* 常量。面板永远横向贴着任务栏的"内边"伸展，
    /// 所以上下任务栏都用 ABE_LEFT（面板从左侧开始向右生长），
    /// 竖左任务栏用 ABE_TOP、竖右任务栏用 ABE_BOTTOM。
    /// 不能用 ToAppBarEdge(edge)：那会让面板贴着屏幕左边整条铺满。
    /// </summary>
    public static uint ToPanelAppBarEdge(TaskbarEdge edge) => edge switch
    {
        TaskbarEdge.Left => NativeMethods.ABE_TOP,
        TaskbarEdge.Right => NativeMethods.ABE_BOTTOM,
        _ => NativeMethods.ABE_LEFT,
    };

    /// <summary>把一个 <see cref="TaskbarEdge"/> 映射成 AppBar 的 ABE_* 常量。</summary>
    public static uint ToAppBarEdge(TaskbarEdge edge) => edge switch
    {
        TaskbarEdge.Left => NativeMethods.ABE_LEFT,
        TaskbarEdge.Top => NativeMethods.ABE_TOP,
        TaskbarEdge.Right => NativeMethods.ABE_RIGHT,
        TaskbarEdge.Bottom => NativeMethods.ABE_BOTTOM,
        _ => NativeMethods.ABE_LEFT,
    };
}
