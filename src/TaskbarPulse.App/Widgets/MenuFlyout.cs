using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace TaskbarPulse.Widgets;

/// <summary>
/// Win11 风格右键菜单：圆角浮层 + 实色底 + 分组分隔线 + 圆角高亮项。
/// WPF 自带的 ContextMenu 是 Win7/10 的老外观，和任务栏面板放在一起会显得很出戏。
/// </summary>
public sealed class MenuFlyout
{
    private static readonly Color DarkBackground = Color.FromRgb(0x2B, 0x2B, 0x2B);
    private static readonly Color LightBackground = Color.FromRgb(0xF9, 0xF9, 0xF9);
    private static readonly Color DarkStroke = Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF);
    private static readonly Color LightStroke = Color.FromArgb(0x1F, 0x00, 0x00, 0x00);
    private static readonly Color DarkHover = Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF);
    private static readonly Color LightHover = Color.FromArgb(0x14, 0x00, 0x00, 0x00);
    private static readonly Color DarkText = Color.FromRgb(0xF3, 0xF3, 0xF3);
    private static readonly Color LightText = Color.FromRgb(0x1A, 0x1A, 0x1A);
    private static readonly Color DarkSeparator = Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF);
    private static readonly Color LightSeparator = Color.FromArgb(0x14, 0x00, 0x00, 0x00);

    private readonly Window _window;
    private readonly StackPanel _stack;
    private readonly bool _dark;
    private readonly Action _onClosed;

    public MenuFlyout(bool dark, Action onClosed)
    {
        _dark = dark;
        _onClosed = onClosed;

        _stack = new StackPanel { Margin = new Thickness(4) };

        var card = new Border
        {
            Background = new SolidColorBrush(dark ? DarkBackground : LightBackground),
            BorderBrush = new SolidColorBrush(dark ? DarkStroke : LightStroke),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(4),
            Child = _stack,
            Effect = new DropShadowEffect
            {
                BlurRadius = 16,
                ShadowDepth = 3,
                Direction = 270,
                Opacity = dark ? 0.45 : 0.20,
                Color = Colors.Black,
            },
        };

        _window = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ShowInTaskbar = false,
            ShowActivated = false,
            Topmost = true,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            Content = new Border { Padding = new Thickness(12), Child = card },
        };

        _window.SourceInitialized += (_, _) => ApplyPopupStyles();
        _window.Deactivated += (_, _) => Close();
        _window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape)
            {
                Close();
            }
        };
    }

    public bool IsOpen => _window.IsVisible;

    public MenuFlyout Item(string glyph, string text, Action? onClick, bool accent = false)
    {
        var row = new Grid { Margin = new Thickness(0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var icon = new TextBlock
        {
            Text = glyph,
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets, Segoe UI Symbol"),
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = new SolidColorBrush(accent
                ? (IconsViewModel.AccentFor(_dark))
                : (_dark ? DarkText : LightText)),
        };
        Grid.SetColumn(icon, 0);
        row.Children.Add(icon);

        var label = new TextBlock
        {
            Text = text,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = new SolidColorBrush(accent
                ? (IconsViewModel.AccentFor(_dark))
                : (_dark ? DarkText : LightText)),
        };
        Grid.SetColumn(label, 1);
        row.Children.Add(label);

        var host = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 7, 16, 7),
            Background = Brushes.Transparent,
            Cursor = System.Windows.Input.Cursors.Hand,
            Child = row,
        };
        host.MouseEnter += (_, _) => host.Background = new SolidColorBrush(_dark ? DarkHover : LightHover);
        host.MouseLeave += (_, _) => host.Background = Brushes.Transparent;
        host.MouseLeftButtonUp += (_, _) =>
        {
            Close();
            onClick?.Invoke();
        };

        _stack.Children.Add(host);
        return this;
    }

    public MenuFlyout Separator()
    {
        _stack.Children.Add(new Rectangle
        {
            Height = 1,
            Margin = new Thickness(8, 4, 8, 4),
            Fill = new SolidColorBrush(_dark ? DarkSeparator : LightSeparator),
        });
        return this;
    }

    public void ShowAt(double leftDip, double topDip)
    {
        _window.Left = leftDip;
        _window.Top = topDip;
        _window.Show();
        _window.Activate();
        _window.Focus();
    }

    public void Close()
    {
        if (!_window.IsVisible)
        {
            return;
        }

        _window.Close();
        _onClosed();
    }

    private void ApplyPopupStyles()
    {
        var handle = new System.Windows.Interop.WindowInteropHelper(_window).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        // 弹出层：不抢占焦点、不进任务栏、不被 Alt+Tab 捡到。
        var ex = WindowNative.GetWindowLongPtr(handle, NativeMethods.GWL_EXSTYLE).ToInt64();
        ex |= NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE;
        ex &= ~(long)NativeMethods.WS_EX_APPWINDOW;
        WindowNative.SetWindowLongPtr(handle, NativeMethods.GWL_EXSTYLE, (IntPtr)ex);
    }
}

/// <summary>给菜单取强调色的简陋小工具（避免把 PanelPalette 的构造拖进来）。</summary>
internal static class IconsViewModel
{
    public static Color AccentFor(bool dark) => dark
        ? Color.FromRgb(0x4C, 0xC2, 0xFF)
        : Color.FromRgb(0x00, 0x6C, 0xC0);
}
