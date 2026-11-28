using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace TaskbarPulse.Agents;

/// <summary>面板上显示的「最近完成」条目。</summary>
public sealed class AgentNotice
{
    public required AgentEvent Event { get; init; }

    public string SourceLabel => Event.SourceLabel;

    public string Title => string.IsNullOrWhiteSpace(Event.Title)
        ? (string.IsNullOrWhiteSpace(Event.Summary) ? "对话已完成" : Event.Summary)
        : Event.Title;

    /// <summary>副标题：来源 · 结果 · 摘要，并在末尾提示可以点。</summary>
    public string Subtitle =>
        $"{Event.Subtitle} · {(string.Equals(Event.Source, "dsh", StringComparison.OrdinalIgnoreCase) ? "点击回到对话" : "点击打开")}";

    public string Glyph => Event.Glyph;

    public DateTimeOffset Timestamp => Event.Timestamp;
}

/// <summary>
/// 「AI 助手完成」气泡：在面板下方弹出，带来源、标题、结果图标，
/// 点一下就把对应的窗口/对话带到前台；不点就自己消失。
///
/// 为什么不做成系统 Toast：系统通知会进操作中心留痕、会打扰、还要额外的权限；
/// 而用户想要的是「任务栏上一个小位置，完成了我一眼看到、点一下就回去」，
/// 所以气泡跟着面板走，鼠标离开面板就浮在它下方。
/// </summary>
public sealed class AgentPopup : Window
{
    private readonly StackPanel _items;
    private readonly DispatcherTimer _lifeTimer;
    private readonly DispatcherTimer _fadeTimer;
    private readonly TimeSpan _lifetime;

    public AgentPopup(TimeSpan? lifetime = null)
    {
        _lifetime = lifetime ?? TimeSpan.FromSeconds(12);

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        SizeToContent = SizeToContent.WidthAndHeight;

        _items = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2) };

        var surface = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(6),
            Background = new SolidColorBrush(Color.FromArgb(0xF0, 0x1A, 0x1E, 0x25)),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 14,
                ShadowDepth = 3,
                Direction = 270,
                Opacity = 0.5,
                Color = Colors.Black,
            },
            Child = _items,
        };

        // 气泡窗口必须带上 WS_EX_TOOLWINDOW + WS_EX_NOACTIVATE：
        // 否则它会以普通置顶窗口的身份出现（还会抢焦点），而且和桌面的图标层抢 z 序时
        // 只有在任务栏子窗口上方才安全。放进样式文件不生效，只能在这里调 Win32。
        SourceInitialized += (_, _) =>
        {
            var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            var exStyle = WindowNative.GetWindowLongPtr(handle, NativeMethods.GWL_EXSTYLE).ToInt64();
            exStyle |= NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE;
            exStyle &= ~NativeMethods.WS_EX_APPWINDOW;
            WindowNative.SetWindowLongPtr(handle, NativeMethods.GWL_EXSTYLE, new IntPtr(exStyle));
        };

        Content = surface;
        _lifeTimer = new DispatcherTimer { Interval = _lifetime };
        _lifeTimer.Tick += (_, _) => Hide();

        _fadeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        _fadeTimer.Tick += (_, _) =>
        {
            if (Opacity <= 0.05)
            {
                _fadeTimer.Stop();
                Hide();
            }
            else
            {
                Opacity -= 0.12;
            }
        };
    }

    /// <summary>气泡锚点（面板的屏幕矩形，物理像素）。</summary>
    public void SetAnchor(NativeMethods.RECT panelRect) => PlaceNear(panelRect, TaskbarEdge.Top);

    /// <summary>把气泡按任务栏所在边摆到面板旁边，并夹在屏幕里。</summary>
    public void PlaceNear(NativeMethods.RECT anchorRect, TaskbarEdge edge)
    {
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        if (scale <= 0)
        {
            scale = 1;
        }

        var width = (ActualWidth > 0 ? ActualWidth : 220) * scale;
        var height = (ActualHeight > 0 ? ActualHeight : 60) * scale;

        var left = anchorRect.Left;
        var top = edge switch
        {
            // 任务栏在底部：气泡浮在面板上方。
            TaskbarEdge.Bottom => anchorRect.Top - height - 6,
            // 任务栏在左/右侧（竖向）：贴着面板内侧往下排。
            TaskbarEdge.Left or TaskbarEdge.Right => anchorRect.Top,
            _ => anchorRect.Bottom + 6,
        };

        Left = left / scale;
        Top = top / scale;
        KeepOnScreen();
    }

    private void KeepOnScreen()
    {
        var work = SystemParameters.WorkArea;
        if (Left + ActualWidth > work.Right)
        {
            Left = Math.Max(work.Left, work.Right - ActualWidth);
        }

        if (Top + ActualHeight > work.Bottom)
        {
            Top = Math.Max(work.Top, work.Bottom - ActualHeight);
        }
    }

    /// <summary>追加一条通知。</summary>
    public void Push(AgentEvent evt, bool autoHide = true)
    {
        var notice = new AgentNotice { Event = evt };
        _items.Children.Add(BuildTile(notice));

        // 最多同时显示 3 条：再多就顶掉最早的，避免气泡横着铺满整条屏幕。
        while (_items.Children.Count > 3)
        {
            _items.Children.RemoveAt(0);
        }

        if (!IsVisible)
        {
            Show();
        }

        Opacity = 1;
        _fadeTimer.Stop();
        if (autoHide)
        {
            _lifeTimer.Stop();
            _lifeTimer.Start();
        }
    }

    /// <summary>立即淡出消失。</summary>
    public void FadeOut()
    {
        _lifeTimer.Stop();
        _fadeTimer.Start();
    }

    private UIElement BuildTile(AgentNotice notice)
    {
        // 用 Segoe UI Symbol 里一定有字的「✓ ✕ –」，而不是 Fluent Icons 的私用区码位：
        // 私用区码位在字体缺字时会变成方框（实测出现了"口"字）。
        var glyph = new TextBlock
        {
            Text = notice.Glyph,
            FontFamily = new FontFamily("Segoe UI Symbol, Segoe UI"),
            FontSize = 12,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(6, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = new SolidColorBrush(notice.Event.IsError
                ? Color.FromRgb(0xFF, 0x6B, 0x6B)
                : Color.FromRgb(0x4C, 0xC2, 0xFF)),
        };

        var title = new TextBlock
        {
            Text = notice.Title,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(0xF3, 0xF6, 0xFB)),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 180,
        };

        var subtitle = new TextBlock
        {
            Text = notice.Subtitle,
            FontSize = 10,
            Foreground = new SolidColorBrush(Color.FromRgb(0x9C, 0xA7, 0xB8)),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 180,
        };

        var text = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children = { title, subtitle },
        };

        var tile = new Border
        {
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(6, 5, 10, 5),
            Margin = new Thickness(2, 0, 2, 0),
            Background = Brushes.Transparent,
            Cursor = System.Windows.Input.Cursors.Hand,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { glyph, text },
            },
        };

        var hover = Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF);
        tile.MouseEnter += (_, _) => tile.Background = new SolidColorBrush(hover);
        tile.MouseLeave += (_, _) => tile.Background = Brushes.Transparent;

        tile.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            AgentNavigator.Navigate(notice.Event);
            FadeOut();
        };

        return tile;
    }
}
