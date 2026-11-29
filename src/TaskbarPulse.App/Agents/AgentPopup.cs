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

    public string SourceLabel => string.IsNullOrWhiteSpace(Event.SourceLabel)
        ? NormalizeSource(Event.Source)
        : Event.SourceLabel;

    /// <summary>
    /// 「谁完成的一轮对话」——这一行要能单独读懂，
    /// 不能只写「已完成」让用户猜是哪个程序。
    /// 优先用生产方给的名字（DSH / ChatGPT / 豆包），
    /// 没给就从 source id 翻成一个能看的中文名。
    /// </summary>
    public string SourceDisplay => NormalizeSource(Event.Source);

    /// <summary>
    /// 来源对应的可执行文件路径，用来抠那个应用自己的图标。
    /// 抠不到就退回 Fluent 字形（见 <see cref="Glyph"/>）。
    /// </summary>
    public string? SourceExecutable => ResolveExecutable(Event);

    public string Title => string.IsNullOrWhiteSpace(Event.Title)
        ? (string.IsNullOrWhiteSpace(Event.Summary) ? "对话已完成" : Event.Summary)
        : Event.Title;

    /// <summary>
    /// 副标题：只留结果和时间。
    /// 原来这里是「DSH · 本轮已完成 · 点击回到对话」——
    /// 来源、状态、操作提示三样东西挤在一行小字里，扫一眼根本分不清是谁完成的。
    /// 现在来源上移到标题行（带应用图标），这里只交代结果。
    /// </summary>
    public string Subtitle
    {
        get
        {
            var parts = new List<string>(3);

            var outcome = Event.Status.ToLowerInvariant() switch
            {
                "error" => "出错了",
                "cancelled" => "已取消",
                _ => "本轮已完成",
            };
            parts.Add(outcome);

            // 摘要和结果词重复时（生产者常写「本轮已完成」）不再叠一遍
            if (!string.IsNullOrWhiteSpace(Event.Summary) &&
                !Event.Summary.Contains(outcome, StringComparison.Ordinal) &&
                !outcome.Contains(Event.Summary, StringComparison.Ordinal))
            {
                parts.Add(Event.Summary);
            }

            parts.Add(Event.Timestamp.ToLocalTime().ToString("HH:mm"));
            return string.Join(" · ", parts);
        }
    }

    public string Glyph => Event.Glyph;

    public DateTimeOffset Timestamp => Event.Timestamp;

    /// <summary>把 source id 翻成人能读的名字。</summary>
    private static string NormalizeSource(string source) => source.ToLowerInvariant() switch
    {
        "dsh" => "DeepSeek Harness",
        "chatgpt" or "gpt" or "codex" => "ChatGPT",
        "doubao" or "豆包" => "豆包",
        "claude" => "Claude",
        "taskbarpulse" => "TaskbarPulse",
        _ => string.IsNullOrWhiteSpace(source) ? "AI 助手" : source,
    };

    /// <summary>从 source 或进程名推一个 exe 路径，供卡片/气泡抠图标用。</summary>
    private static string? ResolveExecutable(AgentEvent evt)
    {
        // ① 事件里给了进程名 —— 直接去系统里问这个进程的 exe 在哪。
        //    这条最可靠：消息生产者自己知道自己是谁。
        var processName = evt.ProcessName;
        if (!string.IsNullOrWhiteSpace(processName))
        {
            var running = AgentHub.FindRunningExecutable(processName);
            if (!string.IsNullOrWhiteSpace(running))
            {
                return running;
            }

            // 进程已经退了（比如 dsh 处理完就空了），退回按进程名在助手表里找安装路径。
            foreach (var app in AgentHub.Defaults)
            {
                if (string.Equals(app.ProcessName, processName, StringComparison.OrdinalIgnoreCase))
                {
                    var installed = AgentHub.ResolveExecutable(app);
                    if (!string.IsNullOrWhiteSpace(installed))
                    {
                        return installed;
                    }
                }
            }
        }

        // ② 只有 source id 时，按 id 找内置助手的安装路径。
        foreach (var app in AgentHub.Defaults)
        {
            if (string.Equals(app.Id, evt.Source, StringComparison.OrdinalIgnoreCase))
            {
                var installed = AgentHub.ResolveExecutable(app);
                if (!string.IsNullOrWhiteSpace(installed))
                {
                    return installed;
                }
            }
        }

        return null;
    }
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
    private readonly DispatcherTimer _fadeTimer;
    private readonly TimeSpan _lifetime;
    private readonly Dictionary<UIElement, long> _deadlines = new();
    private readonly DispatcherTimer _sweep;
    private bool _dark = true;

    public AgentPopup(bool dark = true, TimeSpan? lifetime = null)
    {
        _dark = dark;
        _lifetime = lifetime ?? TimeSpan.FromSeconds(12);

        WindowStyle = WindowStyle.None;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        SizeToContent = SizeToContent.WidthAndHeight;

        // 不透明窗口 + 区域剪圆角：这样卡片里的字才能用 ClearType（详见 OpaqueFlyout）。
        Widgets.OpaqueFlyout.Apply(this, dark, Widgets.OpaqueFlyout.NotificationRadius);

        _items = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(2) };

        // 窗口这层现在是不透明的（底色由 OpaqueFlyout 铺），
        // 里面的通知卡片也是实色，不会把桌面的东西透进来。
        var surface = new Border
        {
            Background = Brushes.Transparent,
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

        _sweep = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _sweep.Tick += (_, _) => SweepExpired();

        _fadeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        _fadeTimer.Tick += (_, _) =>
        {
            if (Opacity <= 0.05)
            {
                _fadeTimer.Stop();
                Hide();

                // 淡出结束就清空：否则下次来通知时上一批卡片会跟着一起回来。
                _items.Children.Clear();
                _deadlines.Clear();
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

        // 任务栏在顶部时，气泡正好压在桌面图标那一排上。把 Y 方向拉到
        // 任务栏高度 + 一点边距，让开「此电脑 / 桌面」这些图标。
        if (edge is TaskbarEdge.Top or TaskbarEdge.Unknown)
        {
            var clear = (anchorRect.Bottom - anchorRect.Top) + 14;
            top = Math.Max(top, clear);
        }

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
        var card = BuildTile(notice);
        AttachClickGuard(card);
        _items.Children.Add(card);

        // 每条通知各自计时：以前所有卡片共用窗口上的一个 _lifeTimer，
        // 来一条新通知就 Stop/Start 一次，结果旧卡片被新事件「续命」，
        // 屏幕上会积压一堆早该消失的通知。改成每张卡记自己的截止时刻。
        _deadlines[card] = autoHide
            ? Environment.TickCount64 + (long)_lifetime.TotalMilliseconds
            : long.MaxValue;

        // 最多同时显示 3 条：再多就顶掉最早的，避免气泡横着铺满整条屏幕。
        while (_items.Children.Count > 3)
        {
            DropTile((UIElement)_items.Children[0]);
        }

        if (!IsVisible)
        {
            Show();
        }

        Opacity = 1;
        _fadeTimer.Stop();
        _sweep.Start();
    }

    /// <summary>把一张卡片从视觉树和截止表里一起摘掉。</summary>
    private void DropTile(UIElement tile)
    {
        _deadlines.Remove(tile);
        _items.Children.Remove(tile);
    }

    /// <summary>每 250ms 扫一遍到期卡片；全部清空后整窗淡出。</summary>
    private void SweepExpired()
    {
        var now = Environment.TickCount64;
        var expired = new List<UIElement>();
        foreach (var pair in _deadlines)
        {
            if (pair.Value <= now)
            {
                expired.Add(pair.Key);
            }
        }

        foreach (var tile in expired)
        {
            DropTile(tile);
        }

        if (_items.Children.Count == 0)
        {
            _sweep.Stop();
            if (IsVisible)
            {
                FadeOut();
            }
        }
    }

    /// <summary>
    /// 点击守卫：气泡是「完成时自动弹出」的窗口，弹出过程本身会触发一次
    /// 没有前置按下的 <c>MouseLeftButtonUp</c>（鼠标捕获在手、视觉树刚挂上元素时，
    /// WPF 会把一次捕获变化当成「在该元素上抬起」），于是通知会自己跳走。
    ///
    /// 因此点击必须同时满足三件事才认：
    /// ① 在这个卡片上按下过（<paramref name="pressedOnCard"/>）；
    /// ② 卡片显示已满 300ms；
    /// ③ 上一次按下还没被别的抬起消费掉（<paramref name="consumed"/> 防重复触发）。
    /// 任一条不满足就吃掉这次抬起，不让它冒泡到卡片自己的 MouseLeftButtonUp。
    /// </summary>
    private void AttachClickGuard(UIElement card)
    {
        var pressedOnCard = false;
        var consumed = false;
        var bornAt = Environment.TickCount64;

        card.PreviewMouseLeftButtonDown += (_, _) =>
        {
            pressedOnCard = true;
            consumed = false;
        };

        card.PreviewMouseLeftButtonUp += (_, e) =>
        {
            var settled = Environment.TickCount64 - bornAt >= 300;
            if (!pressedOnCard || consumed || !settled)
            {
                // 没有任何按下记录的抬起 = 幽灵事件，直接吃掉。
                e.Handled = true;
                Log.Debug($"忽略无按下的抬起事件（pressed={pressedOnCard} settled={settled}）");
                return;
            }

            consumed = true;
            pressedOnCard = false;
        };
    }

    /// <summary>立即淡出消失。</summary>
    public void FadeOut()
    {
        _sweep.Stop();
        _fadeTimer.Start();
    }

    private UIElement BuildTile(AgentNotice notice)
    {
        var dark = _dark;
        // opaque: true —— 宿主窗口已经不是分层窗口，圆角/投影交给 DWM，
        // 卡片自己只负责铺底和排版，这样文字能用 ClearType 渲染。
        var card = new Widgets.NotificationSurface(opaque: true);
        card.ApplyWindowsStyle(dark);
        card.Width = 340;
        card.Margin = new Thickness(0, 0, 0, 8);
        card.Cursor = System.Windows.Input.Cursors.Hand;

        // 头行用发起方自己的应用图标 + 全名（DeepSeek Harness / ChatGPT / 豆包），
        // 这样一眼就知道是哪个程序完成的那一轮对话，而不是一个通用的星星。
        var header = Widgets.NotificationSurface.BuildHeader(
            notice.SourceDisplay,
            notice.Timestamp.ToLocalTime().ToString("HH:mm", System.Globalization.CultureInfo.CurrentCulture),
            dark,
            "\u2726",
            Widgets.AppIcons.Get(notice.SourceExecutable));

        // 主体：左边状态图标 + 标题 + 一行结果说明，和系统通知「应用名 → 标题 → 正文」的顺序一致。
        var glyph = new TextBlock
        {
            Text = notice.Glyph,
            FontFamily = new FontFamily("Segoe UI Symbol, Segoe UI"),
            FontSize = 14,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 2, 9, 0),
            VerticalAlignment = VerticalAlignment.Top,
            Foreground = new SolidColorBrush(notice.Event.IsError
                ? Widgets.NotificationSurface.Danger
                : Widgets.NotificationSurface.Success),
        };

        var title = new TextBlock
        {
            Text = notice.Title,
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI"),
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Widgets.NotificationSurface.TextColor(dark)),
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 264,
        };

        // 小字号 + ClearType 在深色底上会发虚；用灰度抗锯齿更实。
        TextOptions.SetTextFormattingMode(title, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(title, TextRenderingMode.Grayscale);
        TextOptions.SetTextHintingMode(title, TextHintingMode.Fixed);

        var subtitle = new TextBlock
        {
            Text = notice.Subtitle,
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI"),
            FontSize = 12.5,
            Foreground = new SolidColorBrush(Widgets.NotificationSurface.SubTextColor(dark)),
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 262,
            Margin = new Thickness(0, 3, 0, 0),
        };

        var textStack = new StackPanel { Children = { title, subtitle } };

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(glyph, 0);
        Grid.SetColumn(textStack, 1);
        body.Children.Add(glyph);
        body.Children.Add(textStack);

        card.Child = new StackPanel { Children = { header, body } };

        var hover = Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF);
        var resting = (Brush)card.Background;
        card.MouseEnter += (_, _) => card.Background = new SolidColorBrush(
            dark ? Color.FromArgb(0xFF, 0x2B, 0x2B, 0x2B) : Color.FromArgb(0xFF, 0xF7, 0xF7, 0xF7));
        card.MouseLeave += (_, _) => card.Background = resting;

        card.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            Log.Info($"用户点了通知：{notice.Title}");
            AgentNavigator.Navigate(notice.Event);
            FadeOut();
        };

        _ = hover;
        return card;
    }

    [Obsolete("旧的自绘 tile，保留做参考，不再使用。")]
    private UIElement BuildTileLegacy(AgentNotice notice)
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
