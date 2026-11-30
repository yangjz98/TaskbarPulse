using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TaskbarPulse.Agents;

namespace TaskbarPulse.Widgets;

/// <summary>
/// 点面板上的气泡图标后弹出的卡片：**上半部分是助手入口，下半部分是未读完成通知**。
///
/// 为什么做成一整张卡而不是两个菜单：用户会连着做两件事 ——
/// 「刚看到 dsh 干完了，点回去看看」和「顺手把 gpt 叫出来」，
/// 拆成两个面板反而要来回点。
/// </summary>
public sealed class AgentCardWindow : Window
{
    /// <summary>卡片宽度（DIP）。320 是为了四行助手名 + 状态胶囊不换行。</summary>
    private const double CardWidth = 320;

    /// <summary>行内边距：上下 10 让每行有 40 左右的点击热区，别挤成一堆文字。</summary>
    private static readonly Thickness RowPadding = new(12, 10, 12, 10);

    /// <summary>分组标题：上边留 14 跟上一组拉开，下边 6 跟内容贴近。</summary>
    private static readonly Thickness HeaderPadding = new(12, 14, 12, 6);

    private readonly bool _dark;
    private readonly StackPanel _root;
    private readonly TextBlock _status;
    private readonly Action? _onClosed;

    /// <summary>弹出时刻（TickCount64），用来给「失焦自动关闭」加一个启动闸门。</summary>
    private long _shownAt;

    public AgentCardWindow(bool dark, Action? onClosed = null)
    {
        _dark = dark;
        _onClosed = onClosed;

        WindowStyle = WindowStyle.None;
        ShowInTaskbar = false;
        ShowActivated = true;
        Topmost = true;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ResizeMode = ResizeMode.NoResize;
        Width = CardWidth;

        // 与通知卡一致：不透明窗口 + 区域剪圆角，换取 ClearType。
        OpaqueFlyout.Apply(this, dark, OpaqueFlyout.CardRadius);

        _root = new StackPanel { Margin = new Thickness(0, 4, 0, 6) };

        _status = new TextBlock
        {
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Fluent.Brush(Fluent.SubTextFor(dark)),
            Margin = new Thickness(12, 8, 12, 0),
            Text = string.Empty,
            Visibility = Visibility.Collapsed,
        };

        var card = new Border
        {
            // 窗口已经是不透明的、四角由区域剪出来，所以这里不再画自己的圆角、
            // 描边和投影 —— 否则会在圆角处露出一圈方角底板。
            CornerRadius = new CornerRadius(0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Margin = new Thickness(0),
            Child = _root,
        };

        // 不透明窗口里可以开 ClearType —— 这是这次「清晰度」改动的重点。
        // 格式化模式仍然用 Display：Ideal 是理想字宽，小字号在 125% 缩放下
        // 笔划过半像素，读起来像散焦。
        TextOptions.SetTextRenderingMode(card, TextRenderingMode.ClearType);
        TextOptions.SetTextFormattingMode(card, TextFormattingMode.Display);

        Content = card;
    }

    public bool IsShown { get; private set; }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        var handle = new WindowInteropHelper(this).Handle;
        var exStyle = WindowNative.GetWindowLongPtr(handle, NativeMethods.GWL_EXSTYLE).ToInt64();
        exStyle |= NativeMethods.WS_EX_TOOLWINDOW;
        exStyle &= ~NativeMethods.WS_EX_APPWINDOW;
        // 这里**必须**保留可激活：卡片要接 Esc、要被 Deactivated 事件关掉。
        exStyle &= ~0x08000000L;
        WindowNative.SetWindowLongPtr(handle, NativeMethods.GWL_EXSTYLE, new nint(exStyle));

        PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Key.Escape)
            {
                Close();
            }
        };
    }

    /// <summary>
    /// 点到别处就收起。
    ///
    /// 注意这个事件只在**卡片真的拿到过焦点**之后才有意义：
    /// 面板是 NOACTIVATE 子窗口，点气泡时焦点其实还在别人那儿，
    /// 如果一 Show 就依赖 Deactivated 会被立刻关掉（这正是之前
    /// 「刚弹出来就没了」的原因）。所以这里再用一个时间闸门兜一层。
    /// </summary>
    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);

        if (!IsShown)
        {
            return;
        }

        // 弹出后 400ms 内的失焦不算数：那多半是 Popup 初始化时的抖动。
        if (Environment.TickCount64 - _shownAt < 400)
        {
            return;
        }

        // 点条目跳转时别的窗口被激活，会先触发这里；如果卡片已经在关闭流程里，
        // 再调一次 Close() 会抛「在窗口关闭期间，无法将可见性设置为可见…」——
        // 实测日志 15:33:33 就炸过一次（被全局异常处理吃掉，但没必要留）。
        if (!IsLoaded || !Dispatcher.HasShutdownStarted)
        {
            try
            {
                Close();
            }
            catch (InvalidOperationException)
            {
                // 正在关，忽略。
            }
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        IsShown = false;
        _onClosed?.Invoke();
        base.OnClosed(e);
    }

    /// <summary>
    /// 重新构建卡片内容：上半部分列为助手，下半部分是最近完成通知。
    /// 每次弹出都重建，因为进程状态（开着/没开）随时会变。
    /// </summary>
    public void Build(IReadOnlyList<AgentApp> apps, IReadOnlyList<AgentNotice> notices, Action? onClear = null)
    {
        _root.Children.Clear();
        _root.Children.Add(_status);

        if (apps.Count > 0)
        {
            _root.Children.Add(SectionHeader("助手"));
            foreach (var app in apps)
            {
                _root.Children.Add(BuildAgentRow(app));
            }
        }

        if (notices.Count > 0)
        {
            if (onClear is not null)
            {
                _root.Children.Add(SectionHeaderWithAction("最近完成", "清空", onClear));
            }
            else
            {
                _root.Children.Add(SectionHeader("最近完成"));
            }
            foreach (var notice in notices.Take(5))
            {
                _root.Children.Add(BuildNoticeRow(notice));
            }
        }
    }

    private UIElement SectionHeader(string text) => new TextBlock
    {
        Text = text,
        FontSize = 11,
        FontWeight = FontWeights.SemiBold,
        Foreground = Fluent.Brush(Fluent.SubTextFor(_dark)),
        Margin = HeaderPadding,
    };

    /// <summary>分组标题 + 右侧小动作按钮（现在只有「最近完成 → 清空」在用）。</summary>
    private UIElement SectionHeaderWithAction(string text, string action, Action onAction)
    {
        var label = new TextBlock
        {
            Text = text,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = Fluent.Brush(Fluent.SubTextFor(_dark)),
            VerticalAlignment = VerticalAlignment.Center,
        };

        var button = new Button
        {
            Content = action,
            FontSize = 11,
            Focusable = false,
            Cursor = Cursors.Hand,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(6, 2, 6, 2),
            Template = BuildRowTemplate(),
            Foreground = Fluent.Brush(Fluent.AccentFor(_dark)),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "清空全部通知记录",
        };
        button.Click += (_, _) => onAction();

        var row = new Grid { Margin = HeaderPadding };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(label, 0);
        Grid.SetColumn(button, 1);
        row.Children.Add(label);
        row.Children.Add(button);
        return row;
    }

    /// <summary>
    /// 助手的图标：优先用 exe 自带的应用图标（ChatGPT 的、豆包的、DSH 的），
    /// 抠不到才退回 Fluent 字形 —— 线条图标识别度太低，一排下来全长得差不多。
    /// </summary>
    private UIElement BuildAgentIcon(AgentApp app)
    {
        var image = AppIcons.Get(app.ResolvedExecutable);
        if (image is not null)
        {
            return new Image
            {
                Source = image,
                Width = 18,
                Height = 18,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }

        // 没有 exe 可抠（比如没安装的命令行工具）：用内置矢量标记，
        // 还是认不出才退回 Fluent 字形。
        var mark = AgentMark.Create(app.MarkKind, 18);
        if (mark is not null)
        {
            mark.VerticalAlignment = VerticalAlignment.Center;
            return mark;
        }

        return new TextBlock
        {
            Text = app.Glyph,
            FontFamily = Fluent.IconFont,
            FontSize = 16,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = Fluent.Brush(app.IsRunning ? Fluent.AccentFor(_dark) : Fluent.TextFor(_dark)),
        };
    }

    private UIElement BuildAgentRow(AgentApp app)
    {
        var iconHost = new Grid
        {
            Width = 24,
            Height = 20,
            VerticalAlignment = VerticalAlignment.Center,
        };
        iconHost.Children.Add(BuildAgentIcon(app));

        var name = new TextBlock
        {
            Text = app.Display,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
            Foreground = Fluent.Brush(Fluent.TextFor(_dark)),
        };

        var status = new TextBlock
        {
            Text = app.IsRunning ? "已打开" : "未启动",
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Foreground = Fluent.Brush(app.IsRunning ? Fluent.Success : Fluent.SubTextFor(_dark)),
        };

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Grid.SetColumn(iconHost, 0);
        Grid.SetColumn(name, 1);
        Grid.SetColumn(status, 2);
        row.Children.Add(iconHost);
        row.Children.Add(name);
        row.Children.Add(status);

        var button = new Button
        {
            Content = row,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Cursor = Cursors.Hand,
            Focusable = false,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = RowPadding,
            Template = BuildRowTemplate(),
            ToolTip = app.IsRunning ? $"切到 {app.Display}" : $"启动 {app.Display}",
        };

        var captured = app;
        button.Click += (_, _) => OnAgentClicked(captured);
        return button;
    }

    private void OnAgentClicked(AgentApp app)
    {
        string message;
        try
        {
            message = AgentHub.LaunchOrActivate(app);
        }
        catch (Exception ex)
        {
            message = $"操作失败：{ex.Message}";
        }

        Log.Info($"助手卡片：{message}");
        ShowStatus(message, failed: message.StartsWith("找不到", StringComparison.Ordinal) || message.StartsWith("操作失败", StringComparison.Ordinal));

        if (message.StartsWith("找不到", StringComparison.Ordinal) || message.StartsWith("操作失败", StringComparison.Ordinal))
        {
            return;
        }

        // 成功就收起卡片，稍等一下让状态文字先刷出来。
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Close();
        };
        timer.Start();
    }

    private void ShowStatus(string text, bool failed)
    {
        _status.Text = text;
        _status.Foreground = Fluent.Brush(failed ? Fluent.Danger : Fluent.SubTextFor(_dark));
        _status.Visibility = Visibility.Visible;
    }

    private UIElement BuildNoticeRow(AgentNotice notice)
    {
        // 图标：优先用「来源应用」自己的 logo —— 卡片里「最近完成」的意义就是
        // 「哪个程序完成了一轮对话」，一个通用五角星传递不了这个信息。
        // 拿不到 logo（应用已卸载/路径探测失败）才退回状态字形。
        var iconHost = new Grid
        {
            Width = 26,
            Height = 22,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 2, 0),
        };

        var appIcon = AppIcons.Get(notice.SourceExecutable);
        if (appIcon is not null)
        {
            var image = new Image
            {
                Source = appIcon,
                Width = 18,
                Height = 18,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            iconHost.Children.Add(image);

            // 状态用小徽标压在图标右下角：既有应用身份，又不丢成功/失败信息。
            var badge = new Border
            {
                Width = 10,
                Height = 10,
                CornerRadius = new CornerRadius(5),
                Background = Fluent.Brush(notice.Event.IsError ? Fluent.Danger : Fluent.Success),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 0),
                Child = new TextBlock
                {
                    Text = notice.Event.IsError ? "\u00D7" : "\u2713",
                    FontFamily = new FontFamily("Segoe UI"),
                    FontSize = 7.5,
                    FontWeight = FontWeights.Bold,
                    Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            iconHost.Children.Add(badge);
        }
        else
        {
            iconHost.Children.Add(new TextBlock
            {
                Text = notice.Event.IsError ? Glyphs.Error : Glyphs.Sparkle,
                FontFamily = Fluent.IconFont,
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Foreground = Fluent.Brush(notice.Event.IsError ? Fluent.Danger : Fluent.AccentFor(_dark)),
            });
        }

        var title = new TextBlock
        {
            Text = notice.Title,
            FontSize = 12.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = Fluent.Brush(Fluent.TextFor(_dark)),
        };

        // 副标题把「谁完成的」也带出来：卡片里没有单独的应用名列，
        // 只靠一个 26px 的小 logo 用户未必一眼认得出。
        var subtitle = new TextBlock
        {
            Text = $"{notice.SourceDisplay} · {notice.Subtitle}",
            FontSize = 11,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = Fluent.Brush(Fluent.SubTextFor(_dark)),
            Margin = new Thickness(0, 2, 0, 0),
        };

        // 小字号在深色底上用灰度抗锯齿更实，不至于发虚。
        foreach (var block in new[] { title, subtitle })
        {
            TextOptions.SetTextFormattingMode(block, TextFormattingMode.Display);
            TextOptions.SetTextRenderingMode(block, TextRenderingMode.Grayscale);
            TextOptions.SetTextHintingMode(block, TextHintingMode.Fixed);
        }

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(title);
        text.Children.Add(subtitle);

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(iconHost, 0);
        Grid.SetColumn(text, 1);
        row.Children.Add(iconHost);
        row.Children.Add(text);

        var button = new Button
        {
            Content = row,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Cursor = Cursors.Hand,
            Focusable = false,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = RowPadding,
            Template = BuildRowTemplate(),
            ToolTip = "回到这个会话",
        };

        var captured = notice;
        button.Click += (_, _) =>
        {
            var message = AgentHub.Navigate(captured.Event);
            Log.Info($"通知跳转：{message}");
            Close();
        };

        return button;
    }

    /// <summary>行模板：Win11 列表项那种圆角悬停，不要默认 Button 的浅色底和边框。</summary>
    private ControlTemplate BuildRowTemplate()
    {
        var border = new FrameworkElementFactory(typeof(Border), "Background");
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
        border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        border.SetValue(Border.MarginProperty, new Thickness(6, 0, 6, 0));

        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        border.AppendChild(presenter);

        var template = new ControlTemplate(typeof(Button)) { VisualTree = border };

        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)), "Background"));

        var pressed = new Trigger { Property = ButtonBase.IsPressedProperty, Value = true };
        pressed.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF)), "Background"));

        template.Triggers.Add(hover);
        template.Triggers.Add(pressed);
        return template;
    }

    /// <summary>把卡片摆到面板旁边（跟歌词/通知浮层同一套定位策略）。</summary>
    public void PlaceNear(NativeMethods.RECT anchorRect, TaskbarEdge edge)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var scaleX = dpi.DpiScaleX <= 0 ? 1 : dpi.DpiScaleX;
        var scaleY = dpi.DpiScaleY <= 0 ? 1 : dpi.DpiScaleY;

        UpdateLayout();
        var panelLeft = anchorRect.Left / scaleX;
        var panelTop = anchorRect.Top / scaleY;
        var panelWidth = (anchorRect.Right - anchorRect.Left) / scaleX;
        var panelHeight = (anchorRect.Bottom - anchorRect.Top) / scaleY;

        var width = ActualWidth > 0 ? ActualWidth : CardWidth;
        var height = ActualHeight > 0 ? ActualHeight : 260;
        var work = SystemParameters.WorkArea;

        double left;
        double top;
        switch (edge)
        {
            case TaskbarEdge.Top:
                left = panelLeft;
                top = panelTop + panelHeight + 4;
                break;
            case TaskbarEdge.Bottom:
                left = panelLeft;
                top = panelTop - height - 4;
                break;
            case TaskbarEdge.Left:
                left = panelLeft + panelWidth + 4;
                top = panelTop;
                break;
            default:
                left = panelLeft - width - 4;
                top = panelTop;
                break;
        }

        left = Math.Clamp(left, work.Left + 4, Math.Max(work.Left + 4, work.Right - width - 4));
        top = Math.Clamp(top, work.Top + 4, Math.Max(work.Top + 4, work.Bottom - height - 4));

        Left = left;
        Top = top;
    }

    public void ShowAtCard(NativeMethods.RECT anchorRect, TaskbarEdge edge)
    {
        Show();
        PlaceNear(anchorRect, edge);
        _shownAt = Environment.TickCount64;
        IsShown = true;

        // 拿一次焦点，好让 Esc / Deactivated 生效；拿不到也不影响用鼠标。
        Activate();
    }
}
