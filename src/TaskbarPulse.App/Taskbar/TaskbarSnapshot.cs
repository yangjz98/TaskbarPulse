using System.Runtime.InteropServices;

namespace TaskbarPulse;

/// <summary>任务栏所在屏幕边缘。</summary>
public enum TaskbarEdge
{
    Unknown = 0,
    Left = 1,
    Top = 2,
    Right = 3,
    Bottom = 4,
}

/// <summary>一次任务栏探测的结果：任务栏窗口、屏幕、停靠边、任务栏矩形与工作区。</summary>
public sealed record TaskbarSnapshot(
    nint TaskbarHandle,
    nint MonitorHandle,
    TaskbarEdge Edge,
    NativeMethods.RECT TaskbarRect,
    NativeMethods.RECT MonitorRect,
    NativeMethods.RECT WorkArea,
    string MonitorDevice)
{
    public static TaskbarSnapshot Empty { get; } = new(
        nint.Zero, nint.Zero, TaskbarEdge.Unknown,
        default, default, default, string.Empty);

    public bool IsValid => TaskbarHandle != nint.Zero && Edge != TaskbarEdge.Unknown;

    /// <summary>任务栏厚度（横向任务栏为高度，纵向任务栏为宽度）。</summary>
    public int Thickness => Edge switch
    {
        TaskbarEdge.Top or TaskbarEdge.Bottom => TaskbarRect.Height,
        TaskbarEdge.Left or TaskbarEdge.Right => TaskbarRect.Width,
        _ => 0,
    };

    /// <summary>竖向任务栏（左侧或右侧）时，面板是纵向堆叠的。</summary>
    public bool IsVertical => Edge is TaskbarEdge.Left or TaskbarEdge.Right;

    /// <summary>
    /// 面板停靠所需的屏幕矩形：覆盖在任务栏上、紧贴任务栏的起端，
    /// 也就是用户想要的"原来天气挂件的位置"。
    ///
    /// 为什么是覆盖在任务栏上而不是贴在任务栏内侧：
    /// ① 天气挂件本身就是任务栏的一部分，面板复刻的是它的位置；
    /// ② 浮层如果放在任务栏内侧，会压住桌面窗口标题栏（实测遮住 DSH 顶栏）；
    /// ③ 任务栏本来就压在桌面最上层，盖在它上面不会挡住用户操作桌面。
    ///
    /// 横向任务栏（上/下）：面板从任务栏左端起，沿水平方向伸展；
    /// 竖向任务栏（左/右）：面板从任务栏上端起，沿垂直方向伸展。
    /// 注意这里给的是竖向任务栏的"目标屏幕矩形"，窗口内部仍然是横向排版，
    /// 由 MainWindow 用 LayoutTransform 旋转 —— 这样按钮和文字不会歪。
    /// </summary>
    public NativeMethods.RECT ToPanelDockRect(int panelLength, int panelThickness)
        => ToPanelDockRect(panelLength, panelThickness, 0, 0);

    /// <summary>
    /// 带内边距的版本：<paramref name="leadPx"/> 是任务栏起端已被占用的宽度
    /// （开始按钮/搜索框），<paramref name="gapPx"/> 是面板与它们之间留的空隙。
    /// 面板会被夹在「起端占用 + 空隙」到「任务栏末端 - 空隙」之间，
    /// 因此**永远不会压住开始按钮**，任务栏中段图标再多也不会重叠。
    /// </summary>
    public NativeMethods.RECT ToPanelDockRect(int panelLength, int panelThickness, int leadPx, int gapPx)
    {
        var thickness = panelThickness > 0 ? panelThickness : Thickness;
        var start = Math.Max(0, leadPx) + Math.Max(0, gapPx);
        var alongSpan = IsVertical ? TaskbarRect.Height : TaskbarRect.Width;
        var length = Math.Max(24, Math.Min(panelLength, Math.Max(24, alongSpan - start - Math.Max(0, gapPx))));

        return Edge switch
        {
            TaskbarEdge.Top => new NativeMethods.RECT
            {
                Left = TaskbarRect.Left + start,
                Top = TaskbarRect.Top,
                Right = TaskbarRect.Left + start + length,
                Bottom = TaskbarRect.Top + thickness,
            },
            TaskbarEdge.Bottom => new NativeMethods.RECT
            {
                Left = TaskbarRect.Left + start,
                Top = TaskbarRect.Bottom - thickness,
                Right = TaskbarRect.Left + start + length,
                Bottom = TaskbarRect.Bottom,
            },
            TaskbarEdge.Left => new NativeMethods.RECT
            {
                Left = TaskbarRect.Left,
                Top = TaskbarRect.Top + start,
                Right = TaskbarRect.Left + thickness,
                Bottom = TaskbarRect.Top + start + length,
            },
            TaskbarEdge.Right => new NativeMethods.RECT
            {
                Left = TaskbarRect.Right - thickness,
                Top = TaskbarRect.Top + start,
                Right = TaskbarRect.Right,
                Bottom = TaskbarRect.Top + start + length,
            },
            _ => new NativeMethods.RECT
            {
                Left = TaskbarRect.Left + start,
                Top = TaskbarRect.Top,
                Right = TaskbarRect.Left + start + length,
                Bottom = TaskbarRect.Top + thickness,
            },
        };
    }

    /// <summary>取 RECT 的稳定哈希，用于判断几何是否变化。</summary>
    public long GeometryKey()
    {
        var rect = TaskbarRect;
        return ((long)rect.Left << 48) ^ ((long)rect.Top << 32) ^ ((long)rect.Right << 16) ^ (long)rect.Bottom ^ ((long)Edge << 56);
    }

    /// <summary>
    /// 面板挂成任务栏子窗口后要用的**客户区坐标**矩形。
    ///
    /// 屏幕坐标的 <see cref="ToPanelDockRect(int,int,int,int)"/> 不能直接给子窗口用：
    /// 子窗口的坐标是相对父窗口客户区原点的，而任务栏窗口的客户区原点通常在
    /// 屏幕左上角（顶部/左侧任务栏），底部/右侧任务栏则要减掉偏移。
    /// 这里统一按「面板相对任务栏窗口左上角」来算，横向任务栏贴左边、竖向任务栏贴顶部。
    /// </summary>
    public NativeMethods.RECT ToPanelClientRect(int panelLength, int panelThickness, int leadPx, int gapPx, int endInsetPx = 0)
    {
        var thickness = panelThickness > 0 ? panelThickness : Thickness;
        var start = Math.Max(0, leadPx) + Math.Max(0, gapPx);
        var endInset = Math.Max(0, endInsetPx);
        var alongSpan = IsVertical ? TaskbarRect.Height : TaskbarRect.Width;
        var length = Math.Max(24, Math.Min(panelLength, Math.Max(24, alongSpan - start - endInset)));
        // 竖向居中：任务栏比面板厚时上下各留一半，跟 Win11 图标在任务栏里居中一致。
        var offset = Math.Max(0, Thickness - thickness) / 2;

        return Edge switch
        {
            // 竖向任务栏：面板从任务栏窗口客户区顶端往下长，横向贴满任务栏厚度。
            TaskbarEdge.Left or TaskbarEdge.Right => new NativeMethods.RECT
            {
                Left = offset,
                Top = start,
                Right = offset + thickness,
                Bottom = start + length,
            },
            // 横向任务栏：面板从客户区左端起，纵向居中贴满厚度。
            _ => new NativeMethods.RECT
            {
                Left = start,
                Top = offset,
                Right = start + length,
                Bottom = offset + thickness,
            },
        };
    }
}
