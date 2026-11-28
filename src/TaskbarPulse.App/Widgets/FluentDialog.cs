using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace TaskbarPulse.Widgets;

/// <summary>
/// Win11 风格的对话框，替代系统 <see cref="MessageBox"/>。
///
/// 原生 MessageBox 是 Win7/8 的外观（方按钮、灰渐变、黑色描边），
/// 在任务栏小工具里弹出来非常出戏。这里用无边框窗口自绘：
/// 圆角卡片 + Fluent 图标 + 蓝色强调按钮 + Esc/Enter 快捷键。
/// </summary>
public sealed class FluentDialog : Window
{
    private FluentDialog(bool dark)
    {
        _dark = dark;

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Height;
        Width = 380;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = Fluent.UiFont;
        FontSize = 13;

        SourceInitialized += (_, _) => ApplyWindowStyles();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Result = false;
                Close();
            }
            else if (e.Key == Key.Enter)
            {
                Result = true;
                Close();
            }
        };
    }

    private readonly bool _dark;

    /// <summary>true = 用户点了主按钮。</summary>
    public bool Result { get; private set; }

    /// <summary>信息提示：只有一个「确定」按钮，返回 null 也行（不等结果）。</summary>
    public static void Info(string title, string message, Window? owner = null)
    {
        var dark = SystemParameters.HighContrast || IsSystemDark();
        var dialog = Build(dark, title, message, Glyphs.Info, primary: "确定", secondary: null, showCancel: false);
        dialog.Owner = owner is { IsVisible: true } ? owner : null;
        dialog.ShowDialog();
    }

    /// <summary>两按钮确认：返回 true 表示点了主按钮。</summary>
    public static bool Confirm(string title, string message, string primary = "确定", string secondary = "取消", Window? owner = null)
    {
        var dark = SystemParameters.HighContrast || IsSystemDark();
        var dialog = Build(dark, title, message, Glyphs.Info, primary, secondary, showCancel: true);
        dialog.Owner = owner is { IsVisible: true } ? owner : null;
        dialog.ShowDialog();
        return dialog.Result;
    }

    private static FluentDialog Build(
        bool dark,
        string title,
        string message,
        string glyph,
        string primary,
        string? secondary,
        bool showCancel)
    {
        var dialog = new FluentDialog(dark);

        var header = new Grid { Margin = new Thickness(0, 0, 0, 0) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleText = new TextBlock
        {
            Text = title,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = Fluent.Brush(Fluent.TextFor(dark)),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(titleText, 0);
        header.Children.Add(titleText);

        var close = new Button
        {
            Content = Glyphs.Close,
            FontFamily = Fluent.IconFont,
            FontSize = 10,
            Width = 28,
            Height = 28,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Foreground = Fluent.Brush(Fluent.SubTextFor(dark)),
            Focusable = false,
            Cursor = Cursors.Hand,
            ToolTip = "关闭",
        };
        close.Click += (_, _) => dialog.Close();
        close.MouseEnter += (_, _) => close.Background = Fluent.Brush(Fluent.SurfaceHoverFor(dark));
        close.MouseLeave += (_, _) => close.Background = Brushes.Transparent;
        Grid.SetColumn(close, 1);
        header.Children.Add(close);

        var body = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var icon = new TextBlock
        {
            Text = glyph,
            FontFamily = Fluent.IconFont,
            FontSize = 26,
            Foreground = Fluent.Brush(Fluent.AccentFor(dark)),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 0, 14, 0),
        };
        Grid.SetColumn(icon, 0);
        body.Children.Add(icon);

        var text = new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13,
            LineHeight = 20,
            Foreground = Fluent.Brush(Fluent.TextFor(dark)),
        };
        Grid.SetColumn(text, 1);
        body.Children.Add(text);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 22, 0, 0),
        };

        if (showCancel && secondary is not null)
        {
            var cancel = MakeButton(secondary, dark, accent: false);
            cancel.Click += (_, _) =>
            {
                dialog.Result = false;
                dialog.Close();
            };
            cancel.Margin = new Thickness(0, 0, 8, 0);
            buttons.Children.Add(cancel);
        }

        var okButton = MakeButton(primary, dark, accent: true);
        okButton.IsDefault = true;
        okButton.Click += (_, _) =>
        {
            dialog.Result = true;
            dialog.Close();
        };
        buttons.Children.Add(okButton);

        var stack = new StackPanel();
        stack.Children.Add(header);
        stack.Children.Add(body);
        stack.Children.Add(buttons);

        var card = new Border
        {
            Background = Fluent.Brush(Fluent.SurfaceFor(dark)),
            BorderBrush = Fluent.Brush(Fluent.StrokeFor(dark)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(24, 20, 24, 20),
            Child = stack,
            Effect = Fluent.CardShadow(dark),
        };

        dialog.Content = new Border { Padding = new Thickness(14), Child = card };
        return dialog;
    }

    private static Button MakeButton(string text, bool dark, bool accent)
    {
        var button = new Button
        {
            Content = text,
            MinWidth = 96,
            Height = 32,
            Padding = new Thickness(16, 0, 16, 0),
            FontSize = 13,
            FontFamily = Fluent.UiFont,
            BorderThickness = new Thickness(1),
            BorderBrush = accent
                ? Fluent.Brush(Colors.Transparent)
                : Fluent.Brush(Fluent.StrokeFor(dark)),
            Background = accent
                ? Fluent.Brush(Fluent.AccentFor(dark))
                : Fluent.Brush(Fluent.SurfaceFor(dark)),
            Foreground = accent
                ? Fluent.Brush(Color.FromRgb(0x10, 0x10, 0x10))
                : Fluent.Brush(Fluent.TextFor(dark)),
            Cursor = Cursors.Hand,
            Focusable = true,
        };

        button.Template = BuildTemplate(dark, accent);
        return button;
    }

    private static ControlTemplate BuildTemplate(bool dark, bool accent)
    {
        var border = new FrameworkElementFactory(typeof(Border), "Background");
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
        border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding(nameof(Background)) { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent) });
        border.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding(nameof(BorderBrush)) { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent) });

        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        presenter.SetValue(ContentPresenter.MarginProperty, new Thickness(0));
        border.AppendChild(presenter);

        var template = new ControlTemplate(typeof(Button)) { VisualTree = border };

        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty,
            Fluent.Brush(accent
                ? Color.FromRgb(0x6F, 0xD0, 0xFF)
                : Fluent.SurfaceHoverFor(dark)), "Background"));
        template.Triggers.Add(hover);

        var pressed = new Trigger { Property = ButtonBase.IsPressedProperty, Value = true };
        pressed.Setters.Add(new Setter(Border.BackgroundProperty,
            Fluent.Brush(accent
                ? Color.FromRgb(0x3F, 0xB0, 0xEC)
                : Fluent.SurfacePressedFor(dark)), "Background"));
        template.Triggers.Add(pressed);

        return template;
    }

    private void ApplyWindowStyles()
    {
        var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        // 对话框需要能拿到焦点（有默认按钮、能按 Esc），所以只去掉 Alt+Tab 条目。
        var ex = WindowNative.GetWindowLongPtr(handle, NativeMethods.GWL_EXSTYLE).ToInt64();
        ex |= NativeMethods.WS_EX_TOOLWINDOW;
        ex &= ~(long)NativeMethods.WS_EX_APPWINDOW;
        WindowNative.SetWindowLongPtr(handle, NativeMethods.GWL_EXSTYLE, (IntPtr)ex);
    }

    private static bool IsSystemDark()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
        }
        catch
        {
            return true;
        }
    }
}
