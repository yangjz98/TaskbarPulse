using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace TaskbarPulse.Agents;

/// <summary>
/// 没有 exe 可抠图标时用的内置矢量标记。
///
/// 起因：opencode 是命令行工具，没装的时候既没有 exe 也没有窗口，
/// 卡片里只能显示一个通用星号 —— 认不出是谁。这里按各家 logo 的画法
/// 直接画成矢量，任意 DPI 都清楚，也不依赖用户本地有那个程序。
/// </summary>
public static class AgentMark
{
    public const string OpenCode = "opencode";

    private const double Design = 24;

    public static FrameworkElement? Create(string? kind, double size)
        => kind switch
        {
            OpenCode => CreateOpenCode(size),
            _ => null,
        };

    /// <summary>
    /// opencode：深色圆角方片 + 白色方形描边 + 中间灰色的实心块。
    /// 按官方 favicon（512x512 的 SVG）等比换算到 24 格：
    /// 外框 96..416、描边宽 64、内块 192..320。
    /// </summary>
    private static FrameworkElement CreateOpenCode(double size)
    {
        var canvas = new Canvas
        {
            Width = Design,
            Height = Design,
            Background = Brushes.Transparent,
        };

        var tile = new Rectangle
        {
            Width = Design,
            Height = Design,
            RadiusX = 4.5,
            RadiusY = 4.5,
            Fill = new SolidColorBrush(Color.FromRgb(0x13, 0x10, 0x10)),
        };
        Canvas.SetLeft(tile, 0);
        Canvas.SetTop(tile, 0);
        canvas.Children.Add(tile);

        // 白色方形描边：几何中心在 12,12，外缘 19..5 → 边长 15。
        var frame = new Rectangle
        {
            Width = 15,
            Height = 15,
            Stroke = Brushes.White,
            StrokeThickness = 3,
            SnapsToDevicePixels = false,
        };
        Canvas.SetLeft(frame, 12 - 7.5);
        Canvas.SetTop(frame, 12 - 7.5);
        canvas.Children.Add(frame);

        // 中间灰块：192..320 → 边长 6，居中。
        var inner = new Rectangle
        {
            Width = 6,
            Height = 6,
            Fill = new SolidColorBrush(Color.FromRgb(0x5A, 0x58, 0x58)),
        };
        Canvas.SetLeft(inner, 12 - 3);
        Canvas.SetTop(inner, 12 - 3);
        canvas.Children.Add(inner);

        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size * 0.2),
            Child = new Viewbox
            {
                Width = size,
                Height = size,
                Stretch = Stretch.Uniform,
                Child = canvas,
            },
            SnapsToDevicePixels = false,
        };
    }
}
