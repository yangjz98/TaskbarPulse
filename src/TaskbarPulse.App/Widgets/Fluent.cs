using System.Windows;
using System.Windows.Media;

namespace TaskbarPulse.Widgets;

/// <summary>
/// Win11 视觉基线：颜色、字体、图标字形集中在这里，
/// 保证面板、菜单、弹窗、设置窗到处用的是同一套观感。
/// </summary>
public static class Fluent
{
    // —— 深浅两套底色（Win11 设置 / 通知中心实测值）——
    public static readonly Color DarkSurface = Color.FromRgb(0x2B, 0x2B, 0x2B);
    public static readonly Color DarkSurfaceHover = Color.FromRgb(0x32, 0x32, 0x32);
    public static readonly Color DarkSurfacePressed = Color.FromRgb(0x28, 0x28, 0x28);
    public static readonly Color LightSurface = Color.FromRgb(0xF9, 0xF9, 0xF9);
    public static readonly Color LightSurfaceHover = Color.FromRgb(0xF0, 0xF0, 0xF0);
    public static readonly Color LightSurfacePressed = Color.FromRgb(0xE8, 0xE8, 0xE8);

    public static readonly Color DarkText = Color.FromRgb(0xF3, 0xF3, 0xF3);
    // 次级文字比 Win11 的灰略亮一档（#9A9A9A → #ACACAC）：
    // 卡片用了灰度抗锯齿（透明窗口里系统不给 ClearType），同样灰度在深底上
    // 会比 ClearType 看着更淡，把亮度提一点点正好补回来。
    public static readonly Color DarkSubText = Color.FromRgb(0xAC, 0xAC, 0xAC);
    public static readonly Color LightText = Color.FromRgb(0x1A, 0x1A, 0x1A);
    public static readonly Color LightSubText = Color.FromRgb(0x5D, 0x5D, 0x5D);

    public static readonly Color DarkStroke = Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF);
    public static readonly Color LightStroke = Color.FromArgb(0x1A, 0x00, 0x00, 0x00);

    public static readonly Color Accent = Color.FromRgb(0x4C, 0xC2, 0xFF);
    public static readonly Color AccentLight = Color.FromRgb(0x00, 0x6C, 0xC0);
    public static readonly Color Danger = Color.FromRgb(0xFF, 0x6B, 0x6B);
    public static readonly Color Success = Color.FromRgb(0x6C, 0xC8, 0x4E);

    /// <summary>Win11 正文/控件统一字体。</summary>
    public static readonly FontFamily UiFont = new("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");

    /// <summary>Win11 图标字体（Fluent Icons 在 21H2+ 都有，MDL2 作降级）。</summary>
    public static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    /// <summary>Segoe UI Symbol 兜底那些 Fluent Icons 里没有的符号（✓ ✕ 等）。</summary>
    public static readonly FontFamily SymbolFont = new("Segoe UI Symbol, Segoe UI");

    public static Color AccentFor(bool dark) => dark ? Accent : AccentLight;
    public static Color TextFor(bool dark) => dark ? DarkText : LightText;
    public static Color SubTextFor(bool dark) => dark ? DarkSubText : LightSubText;
    public static Color SurfaceFor(bool dark) => dark ? DarkSurface : LightSurface;
    public static Color SurfaceHoverFor(bool dark) => dark ? DarkSurfaceHover : LightSurfaceHover;
    public static Color SurfacePressedFor(bool dark) => dark ? DarkSurfacePressed : LightSurfacePressed;
    public static Color StrokeFor(bool dark) => dark ? DarkStroke : LightStroke;

    /// <summary>与 Win11 系统一致的柔和投影（通知中心的卡片就是这个调子）。</summary>
    public static System.Windows.Media.Effects.DropShadowEffect CardShadow(bool dark) => new()
    {
        BlurRadius = 24,
        ShadowDepth = 5,
        Direction = 270,
        Opacity = dark ? 0.5 : 0.2,
        Color = Colors.Black,
        // 默认是 Performance，模糊采样粗糙、卡片边缘会出现色阶断层；
        // 卡片数量很少，用 Quality 换那点性能完全值得。
        RenderingBias = System.Windows.Media.Effects.RenderingBias.Quality,
    };

    public static SolidColorBrush Brush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}

/// <summary>面板/菜单/弹窗上用的 Fluent 图标字形码位。本机已验证全部存在。</summary>
public static class Glyphs
{
    public const string Previous = "\uE892";      // Previous
    public const string Next = "\uE893";          // Next
    public const string Play = "\uE768";          // Play
    public const string Pause = "\uE769";         // Pause
    public const string HeartEmpty = "\uEB51";    // Heart
    public const string HeartFilled = "\uEB52";   // HeartFill
    public const string Chat = "\uE8BD";          // Message
    public const string Settings = "\uE713";      // Settings
    public const string Refresh = "\uE72C";       // Refresh
    public const string Folder = "\uE8B7";        // Folder
    public const string Power = "\uE7E8";         // PowerButton
    public const string Eye = "\uE8A7";           // View
    public const string Close = "\uE711";         // Cancel
    public const string Info = "\uE946";          // Info
    public const string Warning = "\uE7BA";       // Warning
    public const string Error = "\uEA39";         // StatusErrorFull
    public const string Music = "\uE8D6";         // MusicInfo
    public const string Microphone = "\uE720";    // Microphone
    public const string Sparkle = "\uE734";       // FavoriteStar
}
