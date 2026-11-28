using Media = System.Windows.Media;
using Color = System.Windows.Media.Color;
using System.Windows.Markup;
using System.Windows.Media;

namespace TaskbarPulse;

/// <summary>面板配色：根据封面主色 / 系统主题 / 用户设置计算出的实际颜色。</summary>
public sealed class PanelPalette
{
    public Color Background { get; init; }

    public Color BackgroundEnd { get; init; }

    public Color Accent { get; init; }

    public Color Text { get; init; }

    public Color MutedText { get; init; }

    public Color Hover { get; init; }

    public Color Stroke { get; init; }

    public static PanelPalette Dark { get; } = new()
    {
        Background = Color.FromArgb(0xF2, 0x1F, 0x23, 0x2A),
        BackgroundEnd = Color.FromArgb(0xF2, 0x18, 0x1B, 0x21),
        Accent = Color.FromRgb(0x31, 0xA0, 0xF0),
        Text = Color.FromRgb(0xF2, 0xF5, 0xFA),
        MutedText = Color.FromRgb(0x9A, 0xA6, 0xB8),
        Hover = Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF),
        Stroke = Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF),
    };

    public static PanelPalette Light { get; } = new()
    {
        Background = Color.FromArgb(0xF4, 0xFC, 0xFD, 0xFE),
        BackgroundEnd = Color.FromArgb(0xF4, 0xF1, 0xF4, 0xF8),
        Accent = Color.FromRgb(0x00, 0x6C, 0xC0),
        Text = Color.FromRgb(0x1A, 0x1D, 0x22),
        MutedText = Color.FromRgb(0x64, 0x6E, 0x7E),
        Hover = Color.FromArgb(0x1A, 0x00, 0x00, 0x00),
        Stroke = Color.FromArgb(0x1F, 0x00, 0x00, 0x00),
    };
}
