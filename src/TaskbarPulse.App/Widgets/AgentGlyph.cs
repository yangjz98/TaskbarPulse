using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace TaskbarPulse.Widgets;

/// <summary>
/// 「AI 助手」入口图标：一块圆角方片 + 一段开口的双色环带。
///
/// 为什么是这个形状（前三版都试过、都被否了）：
/// - 第一版「三角环 + 辐条 + 卫星点」，缩到 15px 时辐条把三角形填满，糊成一团；
/// - 第二版「淡色三角环 + 空心卫星」，环变成毛边、卫星叠成灰团；
/// - 第三版「三颗实心卫星 + 中心点」，虽然清楚，但读不出「这是什么」。
///
/// 这一版换成**丝带感**：一段 200° 的浅蓝弧加一段 130° 的深蓝弧，中间留缺口。
/// 好处是形状本身就带"环流/持续运行"的暗示，而且只剩两条弧线，
/// 17px 下也不会互相糊在一起 —— 小图标的清晰度靠减法，不靠细节。
///
/// 外形做成"应用方片"而不是裸线条，是为了跟任务栏上其它彩色应用图标同一个视觉语言。
/// </summary>
public static class AgentGlyph
{
    /// <summary>设计稿边长：所有坐标都按 24 写，最后整体缩放到目标尺寸。</summary>
    private const double Design = 24;

    /// <summary>
    /// 环带半径（设计坐标）。6.4 → 5.6：环的外缘从 8.25 收到 7.2，
    /// 方片边到环的留白就从 15% 提到 20%。小图标里这点留白决定了它
    /// 看起来是「画得满」还是「画得稳」—— 方片四周透气，图形才立得住。
    /// </summary>
    private const double RingRadius = 5.6;

    /// <summary>环带粗细（设计坐标）。3.7 → 3.2，与缩小的半径保持同比例，避免环变得又细又挤。</summary>
    private const double RingThickness = 3.2;

    /// <summary>品牌色：浅弧的蓝。深浅主题都用这一支，图标不随主题换色。</summary>
    public static readonly Color BrandRing = Color.FromRgb(0x3A, 0xA8, 0xF0);

    /// <summary>品牌色：方片底。浅色/深色任务栏上都用同一块白，保证辨识度一致。</summary>
    public static readonly Color BrandPlate = Color.FromRgb(0xF7, 0xF9, 0xFC);

    /// <summary>
    /// 任务栏上那个固定样式的品牌图标：白方片 + 双色蓝环，**不跟随深浅主题**。
    ///
    /// 之前让它跟 `_palette.Text` 走，结果浅色主题下变成「深色方片 + 深蓝环」，
    /// 和托盘里其它应用的彩色图标不是一套语言；改成固定白底之后，
    /// 两种主题下都是同一个小蓝环，反而更像"一个应用"。
    /// </summary>
    public static FrameworkElement CreateBrand(double size)
    {
        var plate = new SolidColorBrush(BrandPlate);
        var ring = new SolidColorBrush(BrandRing);
        plate.Freeze();
        ring.Freeze();
        return Create(size, plate, ring);
    }

    public static FrameworkElement Create(double size, Brush tileBrush, Brush? accent = null)
    {
        var ringLight = accent ?? new SolidColorBrush(BrandRing);
        var ringDeep = Darken(ringLight, 0.28);

        var canvas = new Canvas
        {
            Width = Design,
            Height = Design,
            Background = Brushes.Transparent,
        };

        // 浅色主弧：从 -40° 顺时针扫 200°，缺口留在右上。
        canvas.Children.Add(Arc(ringLight, -40, 200));
        // 深色副弧：接在下方，扫 130°，与主弧留一条细缝形成双色环。
        canvas.Children.Add(Arc(ringDeep, 162, 128));

        var scaled = new Viewbox
        {
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            Child = canvas,
        };

        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size * 5.6 / Design),
            Background = tileBrush,
            Child = scaled,
            SnapsToDevicePixels = false,
        };
    }

    /// <summary>在 24x24 的设计画布上画一段圆弧。</summary>
    private static Path Arc(Brush stroke, double startDegrees, double sweepDegrees)
    {
        var start = PointOnCircle(startDegrees);
        var end = PointOnCircle(startDegrees + sweepDegrees);

        var figure = new PathFigure
        {
            StartPoint = start,
            IsClosed = false,
            IsFilled = false,
        };
        figure.Segments.Add(new ArcSegment
        {
            Point = end,
            Size = new Size(RingRadius, RingRadius),
            IsLargeArc = Math.Abs(sweepDegrees) > 180,
            SweepDirection = sweepDegrees >= 0 ? SweepDirection.Clockwise : SweepDirection.Counterclockwise,
        });

        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);

        return new Path
        {
            Data = geometry,
            Stroke = stroke,
            StrokeThickness = RingThickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
        };
    }

    private static Point PointOnCircle(double degrees)
    {
        var radians = degrees * Math.PI / 180.0;
        var center = Design / 2;
        return new Point(
            center + RingRadius * Math.Cos(radians),
            center + RingRadius * Math.Sin(radians));
    }

    /// <summary>把颜色压暗，用来做双色环的第二色。</summary>
    private static Brush Darken(Brush source, double amount)
    {
        if (source is not SolidColorBrush { Color: var color })
        {
            return source;
        }

        byte Scale(byte channel) => (byte)Math.Round(channel * (1 - amount));

        var darkened = Color.FromArgb(color.A, Scale(color.R), Scale(color.G), Scale(color.B));
        var brush = new SolidColorBrush(darkened);
        brush.Freeze();
        return brush;
    }
}
