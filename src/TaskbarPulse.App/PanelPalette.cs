using Color = System.Windows.Media.Color;

namespace TaskbarPulse;

/// <summary>
/// 面板配色。
///
/// 设计原则：**融进任务栏，而不是贴在任务栏上**。
/// 所以这里不存"面板底色"（那样一定会看出是另一个窗口），只存文字/图标的颜色，
/// 背景交给 <see cref="TaskbarSurface"/> 去采样任务栏本身的颜色再渐变。
/// </summary>
public sealed class PanelPalette
{
    /// <summary>主文字色（歌名、按键）。</summary>
    public Color Text { get; init; }

    /// <summary>次要文字色（歌手、时间）。</summary>
    public Color MutedText { get; init; }

    /// <summary>强调色（进度、播放键、已点亮红心）。</summary>
    public Color Accent { get; init; }

    /// <summary>鼠标悬停、按下时的叠色。</summary>
    public Color Hover { get; init; }

    /// <summary>按下时的叠色。</summary>
    public Color Pressed { get; init; }

    public static PanelPalette Dark { get; } = new()
    {
        Text = Color.FromRgb(0xF3, 0xF6, 0xFB),
        MutedText = Color.FromRgb(0x9C, 0xA7, 0xB8),
        Accent = Color.FromRgb(0x4C, 0xC2, 0xFF),
        Hover = Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF),
        Pressed = Color.FromArgb(0x4D, 0xFF, 0xFF, 0xFF),
    };

    public static PanelPalette Light { get; } = new()
    {
        Text = Color.FromRgb(0x1A, 0x1D, 0x22),
        MutedText = Color.FromRgb(0x5F, 0x69, 0x77),
        Accent = Color.FromRgb(0x00, 0x6C, 0xC0),
        Hover = Color.FromArgb(0x1F, 0x00, 0x00, 0x00),
        Pressed = Color.FromArgb(0x38, 0x00, 0x00, 0x00),
    };
}

/// <summary>
/// 任务栏表面的着色策略：从任务栏本身取底色，面板直接用同一块底色平铺 ——
/// 视觉上像是任务栏往左多长出来一块，而不是"上面盖了个小窗户"。
///
/// 为什么不做右端渐隐：WPF 窗口的不透明度会参与 DWM 合成，
/// 半透明的渐变会在任务栏上叠出一层**明显变亮**的雾（实测面板右端比任务栏亮 8~10 级），
/// 反而更像是贴了张卡片。所以这里改成完全平铺 + 一条顶部分隔线，
/// 与任务栏自己的按钮区用同样的分隔线区分开。
/// </summary>
public static class TaskbarSurface
{
    private static Color _sampled = Color.FromRgb(0x1B, 0x23, 0x30);
    private static long _sampledAt;
    private static Color _ink = Color.FromRgb(0xF3, 0xF6, 0xFB);

    /// <summary>当前用于平铺的底色。</summary>
    public static Color Current => _sampled;

    /// <summary>在这块底色上读起来最清楚的文字色（采样时顺带算出来）。</summary>
    public static Color Ink => _ink;

    /// <summary>
    /// 用外部（截屏采样）得到的任务栏底色覆盖内置估计值。
    /// 采样失败时保持原值，调用方不需要处理异常。
    /// </summary>
    public static void AcceptSample(Color color, bool light)
    {
        var luminance = (0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B) / 255.0;
        // 太亮或太暗的采样通常是点到了图标/文字上，丢掉。
        if (light ? luminance is > 0.92 or < 0.55 : luminance is < 0.02 or > 0.35)
        {
            return;
        }

        _sampled = color;
        _sampledAt = Environment.TickCount64;

        // 任务栏在深色主题下常常是"深色但带一层蓝"，文字继续用纯白/近白即可；
        // 只有底色偏亮时才切到深色文字，避免浅色任务栏上白字看不见。
        _ink = luminance > 0.55
            ? Color.FromRgb(0x1A, 0x1D, 0x22)
            : Color.FromRgb(0xF3, 0xF6, 0xFB);
    }

    /// <summary>上次采样距今毫秒数，调用方据此决定要不要重采。</summary>
    public static long AgeMilliseconds => _sampledAt == 0 ? long.MaxValue : Environment.TickCount64 - _sampledAt;

    /// <summary>没有采样数据时的兜底：按系统主题给一个接近 Win11 任务栏的底色。</summary>
    public static Color Default(bool light) => light
        ? Color.FromRgb(0xF3, 0xF3, 0xF3)
        : Color.FromRgb(0x1B, 0x23, 0x30);

    /// <summary>
    /// 从任务栏本体的像素里取一个底色（屏幕截屏 + 抖动中位数）。
    /// 取不到就用上一次的值，调用方不需要 try/catch。
    /// </summary>
    public static Color Sample(out long ageMilliseconds)
    {
        ageMilliseconds = AgeMilliseconds;
        try
        {
            var handle = NativeMethods.FindWindowW("Shell_TrayWnd", null);
            if (handle == IntPtr.Zero)
            {
                return _sampled;
            }

            if (!NativeMethods.GetWindowRect(handle, out var rect) || rect.Width <= 8 || rect.Height <= 8)
            {
                return _sampled;
            }

            using var bitmap = ScreenSampler.Capture(rect);
            if (bitmap is null)
            {
                return _sampled;
            }

            var color = ScreenSampler.QuantileColor(bitmap, preferDark: true);
            _sampled = color;
            _sampledAt = Environment.TickCount64;
            ageMilliseconds = 0;
            return color;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"采样任务栏底色失败：{ex.Message}");
            return _sampled;
        }
    }

    /// <summary>
    /// 生成面板底色：底色仍是任务栏本色 + 最右侧 6% 渐隐，
    /// 但**完全不降低整体不透明度** —— 渐隐只用来让右边界"化开"，
    /// 主体部分必须是实色，否则 DWM 合成会在任务栏上叠出一层明显变亮的雾。
    ///
    /// 实测：纯平铺时面板内部比任务栏亮 6~10 级（#1C2632 vs #1B2330），
    /// 用户看着像"贴了张卡片"；把采样改成偏亮分位数后按任务栏本色平铺、
    /// 边缘收一下，接缝就基本看不出来了。
    /// </summary>
    public static System.Windows.Media.Brush BuildBackdrop(Color taskbarColor, bool solid, double widthDip)
    {
        var opaque = Color.FromRgb(taskbarColor.R, taskbarColor.G, taskbarColor.B);
        if (solid)
        {
            return new System.Windows.Media.SolidColorBrush(opaque);
        }

        var brush = new System.Windows.Media.LinearGradientBrush
        {
            StartPoint = new System.Windows.Point(0, 0.5),
            EndPoint = new System.Windows.Point(1, 0.5),
        };

        // 94% 之前全是实色，最后 6% 淡出到 70% 不透明度 —— 只收边，不整条发虚。
        brush.GradientStops.Add(new System.Windows.Media.GradientStop(opaque, 0.0));
        brush.GradientStops.Add(new System.Windows.Media.GradientStop(opaque, 0.94));
        brush.GradientStops.Add(new System.Windows.Media.GradientStop(
            Color.FromArgb(0xB0, taskbarColor.R, taskbarColor.G, taskbarColor.B), 1.0));

        return brush;
    }
}
