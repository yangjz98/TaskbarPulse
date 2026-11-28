using TaskbarPulse;
using Xunit;

namespace TaskbarPulse.Tests;

/// <summary>
/// 面板几何是"位置对了就是对的"那种逻辑，所以这里把四个方向都钉死：
/// 无论任务栏在哪一侧，面板都必须贴着任务栏的**起端**、并且覆盖在任务栏上。
/// </summary>
public sealed class TaskbarGeometryTests
{
    private static TaskbarSnapshot Snapshot(TaskbarEdge edge, NativeMethods.RECT taskbar, NativeMethods.RECT monitor) =>
        new(1, 2, edge, taskbar, monitor, monitor, "DISPLAY1");

    [Fact]
    public void TopTaskbar_PanelStartsAtTaskbarLeftAndCoversIt()
    {
        // 2560x1440 屏幕，任务栏在顶部、高 60px
        var monitor = new NativeMethods.RECT { Left = 0, Top = 0, Right = 2560, Bottom = 1440 };
        var taskbar = new NativeMethods.RECT { Left = 0, Top = 0, Right = 2560, Bottom = 60 };
        var snapshot = Snapshot(TaskbarEdge.Top, taskbar, monitor);

        var panel = snapshot.ToPanelDockRect(400, 52);

        Assert.Equal(0, panel.Left);
        Assert.Equal(0, panel.Top);
        Assert.Equal(400, panel.Right);
        Assert.Equal(52, panel.Bottom);
        Assert.Equal(60, snapshot.Thickness);
        Assert.False(snapshot.IsVertical);
    }

    [Fact]
    public void BottomTaskbar_PanelSitsInsideTaskbarAtItsLeftEnd()
    {
        var monitor = new NativeMethods.RECT { Left = 0, Top = 0, Right = 2560, Bottom = 1440 };
        var taskbar = new NativeMethods.RECT { Left = 0, Top = 1380, Right = 2560, Bottom = 1440 };
        var snapshot = Snapshot(TaskbarEdge.Bottom, taskbar, monitor);

        var panel = snapshot.ToPanelDockRect(400, 52);

        Assert.Equal(0, panel.Left);
        Assert.Equal(1388, panel.Top); // 任务栏底 1440 - 52
        Assert.Equal(400, panel.Right);
        Assert.Equal(1440, panel.Bottom);
    }

    [Fact]
    public void LeftTaskbar_PanelIsVerticalAndStartsAtTaskbarTop()
    {
        var monitor = new NativeMethods.RECT { Left = 0, Top = 0, Right = 2560, Bottom = 1440 };
        var taskbar = new NativeMethods.RECT { Left = 0, Top = 0, Right = 60, Bottom = 1440 };
        var snapshot = Snapshot(TaskbarEdge.Left, taskbar, monitor);

        var panel = snapshot.ToPanelDockRect(400, 52);

        Assert.True(snapshot.IsVertical);
        Assert.Equal(60, snapshot.Thickness);
        Assert.Equal(0, panel.Left);
        Assert.Equal(0, panel.Top);
        Assert.Equal(52, panel.Right);
        Assert.Equal(400, panel.Bottom);
    }

    [Fact]
    public void RightTaskbar_PanelIsVerticalAndSitsInsideTaskbar()
    {
        var monitor = new NativeMethods.RECT { Left = 0, Top = 0, Right = 2560, Bottom = 1440 };
        var taskbar = new NativeMethods.RECT { Left = 2500, Top = 0, Right = 2560, Bottom = 1440 };
        var snapshot = Snapshot(TaskbarEdge.Right, taskbar, monitor);

        var panel = snapshot.ToPanelDockRect(400, 52);

        Assert.Equal(2508, panel.Left); // 2500 + 60 - 52
        Assert.Equal(0, panel.Top);
        Assert.Equal(2560, panel.Right);
        Assert.Equal(400, panel.Bottom);
    }

    [Theory]
    [InlineData(0, 0, 2560, 60, TaskbarEdge.Top)]
    [InlineData(0, 1380, 2560, 1440, TaskbarEdge.Bottom)]
    [InlineData(0, 0, 60, 1440, TaskbarEdge.Left)]
    [InlineData(2500, 0, 2560, 1440, TaskbarEdge.Right)]
    public void DetectEdge_FindsTaskbarSide(int left, int top, int right, int bottom, TaskbarEdge expected)
    {
        var monitor = new NativeMethods.RECT { Left = 0, Top = 0, Right = 2560, Bottom = 1440 };
        var taskbar = new NativeMethods.RECT { Left = left, Top = top, Right = right, Bottom = bottom };

        Assert.Equal(expected, TaskbarLocator.DetectEdge(taskbar, monitor));
    }

    [Fact]
    public void GeometryKey_ChangesWhenTaskbarMoves()
    {
        var monitor = new NativeMethods.RECT { Left = 0, Top = 0, Right = 2560, Bottom = 1440 };
        var top = Snapshot(TaskbarEdge.Top, new NativeMethods.RECT { Left = 0, Top = 0, Right = 2560, Bottom = 60 }, monitor);
        var bottom = Snapshot(TaskbarEdge.Bottom, new NativeMethods.RECT { Left = 0, Top = 1380, Right = 2560, Bottom = 1440 }, monitor);

        Assert.NotEqual(top.GeometryKey(), bottom.GeometryKey());
        Assert.Equal(top.GeometryKey(), (top with { }).GeometryKey());
    }
}
