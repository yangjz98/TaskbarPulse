using System.Windows;
using System.Windows.Media;
using TaskbarPulse.Agents;

namespace TaskbarPulse.Widgets;

/// <summary>
/// 面板下方「Windows 通知风格」的提示条底座。
///
/// 复刻的是 Windows 11 里系统通知的几个关键特征，而不是随便画个圆角框：
/// - 头行是「应用图标 + 应用名」，右侧放时间，和系统通知一个布局；
/// - 主体是**实色**亚克力底（Win11 通知亚克力约 #202020 97% 不透明），
///   **不是半透明**——半透明叠在桌面图标上会糊成一片，一眼就假；
/// - 1px 白 8% 的描边 + 柔和外投影，圆角 8px，左右内边距 12px；
/// - 字体统一 Segoe UI Variable Text，应用名 12px、正文 13px。
/// </summary>
public class NotificationSurface : System.Windows.Controls.Border
{
    /// <summary>Win11 深色通知的亚克力本色。</summary>
    public static readonly Color DarkAcrylic = Color.FromRgb(0x2B, 0x2B, 0x2B);

    /// <summary>Win11 浅色通知的亚克力本色。</summary>
    public static readonly Color LightAcrylic = Color.FromRgb(0xF3, 0xF3, 0xF3);

    public static readonly Color DarkText = Color.FromRgb(0xFF, 0xFF, 0xFF);
    public static readonly Color DarkSubText = Color.FromRgb(0xC5, 0xC5, 0xC5);
    public static readonly Color LightText = Color.FromRgb(0x1A, 0x1A, 0x1A);
    public static readonly Color LightSubText = Color.FromRgb(0x5D, 0x5D, 0x5D);
    public static readonly Color Success = Color.FromRgb(0x6C, 0xC8, 0x4E);
    public static readonly Color Danger = Color.FromRgb(0xFF, 0x6B, 0x6B);
    public static readonly Color Neutral = Color.FromRgb(0x8A, 0x8A, 0x8A);
    public static readonly Color Accent = Color.FromRgb(0x4C, 0xC2, 0xFF);

    /// <summary>
    /// <paramref name="opaque"/> = true 时不再自己画圆角/描边/投影，
    /// 因为此时宿主窗口是不透明窗口、由 DWM 负责磨圆四角（见 <see cref="WindowCorners"/>）。
    /// 这样做是为了换回 ClearType —— 分层窗口上系统禁用子像素渲染，小字会发虚。
    /// </summary>
    public NotificationSurface(bool opaque = false)
    {
        _opaque = opaque;

        // 不透明模式下圆角仍由卡片自己画（半径与窗口区域一致，两者叠起来看不出差别）：
        // 多张卡片竖排时，只有窗口最外圈能被区域剪到，中间那些卡片的角必须自己圆，
        // 否则会出现「第一张圆角、第二张方角」的割裂感。
        CornerRadius = new CornerRadius(8);
        Padding = new Thickness(14, 12, 14, 14);
        BorderThickness = new Thickness(1);

        // SnapsToDevicePixels 会把圆角轮廓强行对齐到整数像素，
        // 结果拐角出现一截一截的硬锯齿 —— 这是「不够圆滑」最直接的原因。
        // 关掉它，让 WPF 用抗锯齿把圆弧画出来。
        SnapsToDevicePixels = false;

        // 但子元素的**布局**要取整：不然 125% 缩放下每行文字都落在半像素上，
        // 整张卡片的字被插值糊一遍，看着就是「分辨率不够」。
        UseLayoutRounding = true;

        // 不透明窗口里可以开 ClearType：深色底上小字号比灰度抗锯齿锐利得多。
        // 分层窗口的系统行为会把它降级，所以这里按模式选。
        TextOptions.SetTextRenderingMode(this, opaque ? TextRenderingMode.ClearType : TextRenderingMode.Grayscale);
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
    }

    /// <summary>不透明模式（由 DWM 负责圆角与边框）。</summary>
    private readonly bool _opaque;

    /// <summary>按 Win11 的深浅色规则刷一遍：实色底 + 8% 描边 + 柔和投影。</summary>
    public void ApplyWindowsStyle(bool dark)
    {
        Background = new SolidColorBrush(dark ? DarkAcrylic : LightAcrylic);
        BorderBrush = new SolidColorBrush(dark
            ? Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0x1A, 0x00, 0x00, 0x00));

        if (_opaque)
        {
            // 不透明窗口：窗口自己不透明，投影画不出来（WPF 只能在窗口内部画，
            // 加上就会变成贴着边缘的一圈灰）。改由 DWM 给窗口投影和圆角。
            Effect = null;
            return;
        }

        Effect = new System.Windows.Media.Effects.DropShadowEffect
        {
            BlurRadius = 24,
            ShadowDepth = 5,
            Direction = 270,
            Opacity = dark ? 0.5 : 0.24,
            Color = Colors.Black,
            // 用 Quality 而不是 Performance：后者为了速度会降低模糊采样，
            // 投影边缘会出现明显的色阶断层，卡片看起来「脏」。
            RenderingBias = System.Windows.Media.Effects.RenderingBias.Quality,
        };
    }

    public static Color TextColor(bool dark) => dark ? DarkText : LightText;

    public static Color SubTextColor(bool dark) => dark ? DarkSubText : LightSubText;

    /// <summary>
    /// 通知头行：左边「应用图标 + 应用名」，右边时间。
    /// <paramref name="appIcon"/> 给了就用应用自己的图标（认得出是哪个程序），
    /// 没给才退回到 <paramref name="glyph"/> 那个通用字形。
    /// </summary>
    public static UIElement BuildHeader(string appName, string? time, bool dark, string glyph = "\u266B", ImageSource? appIcon = null)
    {
        var row = new System.Windows.Controls.Grid();
        row.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = GridLength.Auto });

        var badge = new System.Windows.Controls.Border
        {
            Width = 14,
            Height = 14,
            CornerRadius = new CornerRadius(3),
            Background = new SolidColorBrush(Accent),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
            Child = new System.Windows.Controls.TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe UI Symbol, Segoe UI"),
                FontSize = 9,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };

        // 能拿到发起方自己的应用图标时用它，替换掉那个蓝色方块字形 ——
        // 「是哪个程序完成的」靠一个通用星号是认不出来的。
        // 尺寸给到 20px：16px 下商店应用的图标（自带留白）实际内容只剩 12px，
        // 搁在深色底上看着就是一个糊点，认不出是谁。
        if (appIcon is not null)
        {
            badge.Background = Brushes.Transparent;
            badge.Width = 20;
            badge.Height = 20;
            badge.CornerRadius = new CornerRadius(0);
            badge.Child = new System.Windows.Controls.Image
            {
                Source = appIcon,
                Width = 20,
                Height = 20,
                Stretch = Stretch.Uniform,
                // 缩小时用高质量插值，避免图标边缘出现硬锯齿。
                SnapsToDevicePixels = true,
            };
        }

        var name = new System.Windows.Controls.TextBlock
        {
            Text = appName,
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(TextColor(dark)),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        var stamp = new System.Windows.Controls.TextBlock
        {
            Text = time ?? string.Empty,
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 12,
            Foreground = new SolidColorBrush(SubTextColor(dark)),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
        };

        System.Windows.Controls.Grid.SetColumn(badge, 0);
        System.Windows.Controls.Grid.SetColumn(name, 1);
        System.Windows.Controls.Grid.SetColumn(stamp, 2);
        row.Children.Add(badge);
        row.Children.Add(name);
        row.Children.Add(stamp);
        row.Margin = new Thickness(0, 0, 0, 6);
        return row;
    }
}
