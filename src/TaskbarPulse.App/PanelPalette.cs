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
    /// <summary>
    /// 这套配色是给浅色任务栏用的吗？
    ///
    /// 必须有这个显式标记：`WithAccent` 会 `new PanelPalette` 复制一套配色，
    /// 于是 `_palette == PanelPalette.Light` 这种引用比较永远是 false ——
    /// 之前就因为这个写出了「采样是浅色、却认定调色板不是浅色」的死循环。
    /// </summary>
    public bool IsLight { get; init; }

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
        IsLight = false,
        Text = Color.FromRgb(0xF3, 0xF6, 0xFB),
        MutedText = Color.FromRgb(0x9C, 0xA7, 0xB8),
        Accent = Color.FromRgb(0x4C, 0xC2, 0xFF),
        Hover = Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF),
        Pressed = Color.FromArgb(0x4D, 0xFF, 0xFF, 0xFF),
    };

    public static PanelPalette Light { get; } = new()
    {
        IsLight = true,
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
    ///
    /// 注意：深浅判定**只看采样到的颜色本身**，不看调用方传进来的 <paramref name="light"/>。
    /// 之前按 light 分支校验亮度区间（深色只收 0.02~0.35），结果是：用户把系统切到浅色时，
    /// 浅色任务栏的采样（亮度 ~0.85）被判定「不可能」而丢弃，面板就一直卡在深色。
    /// </summary>
    public static void AcceptSample(Color color, bool light)
    {
        var luminance = (0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B) / 255.0;

        // 只丢掉明显采到图标/纯黑边的极端值；深浅由亮度自己说了算。
        if (luminance is < 0.02 or > 0.97)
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
    public static Color Sample(out long ageMilliseconds, nint panelHandle = default)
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

            // 优先采「紧挨着面板右侧」的那一小条。
            //
            // 为什么不是采整条右半段：Win11 任务栏本身带一层随壁纸走的横向渐变
            // （左侧偏暗、右侧偏亮时能差 2~4 级），拿远处的颜色去平铺面板，
            // 面板和任务栏的接缝就会留下一道看得见的色差。
            // 贴着面板右侧采样，等于是问"我这里本来该是什么颜色"，
            // 换成任何配色的任务栏都能对上。
            var region = RightOfPanel(rect, panelHandle) ?? new NativeMethods.RECT
            {
                Left = rect.Left + (int)(rect.Width * 0.55),
                Top = rect.Top,
                Right = rect.Right,
                Bottom = rect.Bottom,
            };

            using var bitmap = ScreenSampler.Capture(region);
            if (bitmap is null)
            {
                return _sampled;
            }

            // 众数在"两种颜色样本数打平"时才需要裁决。之前这里写死 `preferDark: true`，
            // 于是浅色任务栏上总会挑到偏暗的那一档 —— 面板比任务栏暗一级，
            // 看着就像「多盖了一层灰」，用户的原话是「浅色模式的底色有点黑了」。
            var color = ScreenSampler.MostCommonColor(bitmap, preferDark: ThemeHelper.AppIsDark);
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
    /// 面板右侧紧邻的一小条任务栏（120px 宽），用来问"这个位置本该是什么颜色"。
    /// 拿不到面板矩形就返回 null，调用方退回整条右半段采样。
    /// </summary>
    private static NativeMethods.RECT? RightOfPanel(NativeMethods.RECT tray, nint panelHandle)
    {
        if (panelHandle == IntPtr.Zero || !NativeMethods.IsWindow(panelHandle))
        {
            return null;
        }

        if (!NativeMethods.GetWindowRect(panelHandle, out var panel))
        {
            return null;
        }

        const int gap = 6;
        var left = panel.Right + gap;
        var right = left + 120;
        if (right > tray.Right)
        {
            right = tray.Right;
        }

        // 条子太窄就别用了（面板几乎占满整条任务栏时会出现），否则众数会退化成噪声。
        if (right - left < 40)
        {
            return null;
        }

        return new NativeMethods.RECT
        {
            Left = left,
            Top = tray.Top,
            Right = right,
            Bottom = tray.Bottom,
        };
    }

    /// <summary>
    /// 生成面板底色。**只用平铺实色**：
    ///
    /// 之前试过"右端淡出到透明"来收边，结果在 DWM 合成下整条底色被层叠成
    /// 一坨偏亮/偏紫的雾（实测任务栏 #1E232A，面板却呈现 #22282E 并且右半边
    /// 越来越怪），用户看到的就是"贴了一块脏玻璃"。既然横向任务栏上面板
    /// 就是通栏的一条，收边交给高度和圆角就够了，颜色必须和任务栏一模一样。
    /// </summary>
    public static System.Windows.Media.Brush BuildBackdrop(Color taskbarColor, bool solid, double widthDip)
    {
        return new System.Windows.Media.SolidColorBrush(
            Color.FromRgb(taskbarColor.R, taskbarColor.G, taskbarColor.B));
    }
}
