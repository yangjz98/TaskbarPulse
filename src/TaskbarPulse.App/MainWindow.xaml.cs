using System.IO;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using TaskbarPulse.Agents;
using TaskbarPulse.Media;
using TaskbarPulse.Netease;
using TaskbarPulse.Settings;

namespace TaskbarPulse;

/// <summary>
/// 主面板窗口：无边框、不抢焦点的 AppBar/浮层窗口，停靠在任务栏左端（或上端）。
/// </summary>
public class MainWindow : Window
{
    private readonly Border _root;
    private readonly Border _barBackground;
    private readonly Border _artworkLayer;
    private readonly Grid _panelGrid;
    private readonly Border _content;
    private readonly Image _cover;
    private readonly Border _coverBorder;
    private readonly TextBlock _title;
    private readonly TextBlock _artist;
    private readonly TextBlock _time;
    private readonly Rectangle _progressFill;
    private readonly Rectangle _progressTrack;
    private readonly Grid _progressBar;
    private readonly StackPanel _transport;
    private readonly Button _playButton;
    private readonly Button _prevButton;
    private readonly Button _nextButton;
    private readonly Button _likeButton;
    private readonly Grid _layout;
    private readonly Canvas _titleCanvas;
    private readonly TranslateTransform _titleTransform;
    private bool _liked;

    private readonly SettingsStore _store;
    private readonly NeteaseClient _netease = new();
    private readonly IMediaService _media;
    private readonly AppBarDock _appBar;
    private readonly WindowCallbacks _callbacks;

    private TaskbarSnapshot _taskbar = TaskbarSnapshot.Empty;
    private AppSettings _settings;
    private MediaSnapshot _snapshot = MediaSnapshot.Empty;
    private PanelPalette _palette = PanelPalette.Dark;
    private string _lastTrackKey = string.Empty;
    private DispatcherTimer? _ticker;
    private DispatcherTimer? _scrollTimer;
    private CancellationTokenSource? _pollCts;
    private IntPtr _windowHandle;
    private int _lastApplySignature = int.MinValue;
    private Color _surfaceColor;
    private readonly TaskbarWatcher _taskbarWatcher;

    // ---- AI 助手完成通知 ----
    private readonly AgentInbox _inbox = new();
    private AgentPopup? _popup;
    private readonly ObservableCollection<AgentNotice> _notices = [];
    private readonly HashSet<string> _dedupe = new(StringComparer.OrdinalIgnoreCase);
    private readonly Button _agentButton;
    private readonly TextBlock _agentBadge;
    private int _unseenAgentEvents;

    public MainWindow(SettingsStore store, IMediaService media)
    {
        _store = store;
        _media = media;
        _settings = store.Current;
        _taskbarWatcher = new TaskbarWatcher(this);

        Title = "TaskbarPulse";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
        Topmost = false;
        Width = 320;
        Height = 36;

        _titleTransform = new TranslateTransform();
        _title = new TextBlock
        {
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransform = _titleTransform,
        };

        _artist = new TextBlock
        {
            FontSize = 10.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };

        _titleCanvas = new Canvas { ClipToBounds = true };

        _cover = new Image
        {
            Stretch = Stretch.UniformToFill,
            SnapsToDevicePixels = true,
        };
        RenderOptions.SetBitmapScalingMode(_cover, BitmapScalingMode.HighQuality);

        _coverBorder = new Border
        {
            CornerRadius = new CornerRadius(6),
            ClipToBounds = true,
            Child = _cover,
            VerticalAlignment = VerticalAlignment.Center,
            Width = 26,
            Height = 26,
        };

        _progressTrack = new Rectangle { RadiusX = 1.5, RadiusY = 1.5 };
        _progressFill = new Rectangle
        {
            RadiusX = 1.5,
            RadiusY = 1.5,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        _progressBar = new Grid { Height = 3, VerticalAlignment = VerticalAlignment.Bottom };
        _progressBar.Children.Add(_progressTrack);
        _progressBar.Children.Add(_progressFill);

        _time = new TextBlock
        {
            FontSize = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0),
        };

        _prevButton = CreateIconButton("\u23EE", 22);
        _playButton = CreateIconButton("\u25B6", 24);
        _nextButton = CreateIconButton("\u23ED", 22);
        _prevButton.Click += (_, _) => _ = ExecuteAsync(() => _media.SkipPreviousAsync());
        _playButton.Click += (_, _) => _ = ExecuteAsync(() => _media.TogglePlayPauseAsync());
        _nextButton.Click += (_, _) => _ = ExecuteAsync(() => _media.SkipNextAsync());

        _likeButton = CreateIconButton("\u2661", 22);
        _likeButton.ToolTip = "喜欢这首歌（需要配置网易云 API）";
        _likeButton.Click += (_, _) => _ = ToggleLikeAsync();

        _agentBadge = new TextBlock
        {
            Text = string.Empty,
            FontSize = 9,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, -1, -1, 0),
            Visibility = Visibility.Collapsed,
        };

        // 「AI」入口：默认藏在右侧；有助手完成任务时点亮并带一个数字角标，
        // 点一下会展开最近完成的对话列表（点条目直接跳回去）。
        //
        // 这里不能复用 CreateIconButton：那个按钮的内容是一个 TextBlock，
        // 换成 Grid（图标 + 角标）之后 TextBlock 的隐藏样式就失效了，
        // WPF 会把默认按钮外观（浅色底方块）画出来。
        _agentButton = new Button
        {
            Width = 20,
            Height = 20,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Focusable = false,
            Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "AI 助手完成通知（点开最近完成）",
            Visibility = Visibility.Collapsed,
        };
        _agentButton.Click += (_, _) => ShowAgentMenu();
        _agentButton.Content = new Grid
        {
            Width = 20,
            Height = 20,
            Children =
            {
                new TextBlock
                {
                    Text = "\uE8BD",
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = 13,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
                _agentBadge,
            },
        };

        _transport = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _transport.Children.Add(_prevButton);
        _transport.Children.Add(_playButton);
        _transport.Children.Add(_nextButton);
        _transport.Children.Add(_likeButton);
        _transport.Children.Add(_agentButton);

        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        textStack.Children.Add(_title);
        textStack.Children.Add(_artist);
        _titleCanvas.Children.Add(textStack);
        _titleCanvas.SizeChanged += (_, _) => UpdateTitleClip();

        _layout = new Grid { Margin = new Thickness(0) };
        _layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _layout.Children.Add(_coverBorder);
        Grid.SetColumn(_titleCanvas, 1);
        _layout.Children.Add(_titleCanvas);
        Grid.SetColumn(_time, 2);
        _layout.Children.Add(_time);
        Grid.SetColumn(_transport, 3);
        _layout.Children.Add(_transport);

        // 内容层单独加边距：左 8 让封面不贴任务栏边缘（和 Win11 图标的留白一致），
        // 右边只留 2 —— 任务栏右半段是托盘的固定地盘，碰不到面板，留白多了反而会
        // 在左侧堆出一截空白，看起来像"面板左边有个缺口"。
        _content = new Border
        {
            Child = _layout,
            Padding = new Thickness(8, 0, 2, 0),
        };

        // 顶部 1px 分隔线：复刻任务栏在按钮区上方那条极淡的边线，
        // 有了它面板才像"任务栏的一部分"，而不是叠上去的卡片。
        // （保留字段：样式调整时还可以再打开）
        var sepLine = new Border
        {
            Height = 1,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
            Background = Brushes.Transparent,
        };

        _barBackground = new Border
        {
            CornerRadius = new CornerRadius(0),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(TaskbarSurface.Default(false)),
        };

        // 封面毛玻璃层：很淡地垫在最底下，只负责「有音乐时任务栏有点温度」，
        // 上面再用任务栏本色盖一层，保证不会显得是另一块面板。
        _artworkLayer = new Border
        {
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };

        // 层级：任务栏本色底 → 封面微光 → 内容 → 进度条 → 顶部分隔线
        _panelGrid = new Grid
        {
            Children =
            {
                _barBackground,
                _artworkLayer,
                _content,
                _progressBar,
                sepLine,
            },
        };

        _root = new Border
        {
            Background = Brushes.Transparent,
            Child = _panelGrid,
        };

        Content = _root;

        _callbacks = new WindowCallbacks(this);
        _appBar = new AppBarDock(nint.Zero, NativeMethods.WM_APP + 101);

        MouseLeftButtonDown += OnMouseLeftButtonDown;
        MouseRightButtonUp += (_, _) => ShowContextMenu();
        MouseEnter += (_, _) => SetHover(true);
        MouseLeave += (_, _) => SetHover(false);
    }

    public SettingsStore Store => _store;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        _windowHandle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        _callbacks.Attach(_windowHandle);

        // 工具窗口 + 不激活：不出现在 Alt+Tab/任务栏，也不会抢走输入焦点。
        var exStyle = WindowNative.GetWindowLongPtr(_windowHandle, NativeMethods.GWL_EXSTYLE).ToInt64();
        exStyle |= NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE;
        exStyle &= ~NativeMethods.WS_EX_APPWINDOW;
        WindowNative.SetWindowLongPtr(_windowHandle, NativeMethods.GWL_EXSTYLE, new IntPtr(exStyle));

        RefreshTaskbar(force: true);
        ApplySettings(_settings, reposition: true);
        StartTimers();
        _taskbarWatcher.Start();
        _inbox.EventReceived += OnAgentEvent;
        _ = PollAsync();
    }

    protected override void OnClosed(EventArgs e)
    {
        StopTimers();
        _taskbarWatcher.Dispose();
        _inbox.EventReceived -= OnAgentEvent;
        _inbox.Dispose();
        _popup?.Close();
        _appBar.Dispose();
        base.OnClosed(e);
    }

    /// <summary>重新读取任务栏几何，必要时重新停靠。</summary>
    public bool RefreshTaskbar(bool force = false)
    {
        var handle = NativeMethods.FindWindowW("Shell_TrayWnd", null);
        if (handle == nint.Zero)
        {
            return false;
        }

        var snapshot = TaskbarLocator.Describe(handle);
        if (!snapshot.IsValid)
        {
            return false;
        }

        var changed = force || snapshot.GeometryKey() != _taskbar.GeometryKey();
        _taskbar = snapshot;
        if (changed)
        {
            Log.Info($"任务栏几何：edge={snapshot.Edge} rect={snapshot.TaskbarRect} thickness={snapshot.Thickness}");
            Reposition();
        }

        return changed;
    }

    /// <summary>
    /// 收到一条「AI 助手完成」事件。
    ///
    /// 会在后台线程上被调用，所以一切都丢回 UI 线程。
    /// 依次：按来源过滤 → 去重 → 记进最近列表 → 更新角标 → 弹气泡。
    /// </summary>
    private void OnAgentEvent(object? sender, AgentEvent evt)
    {
        Dispatcher.BeginInvoke(() =>
        {
            var cfg = _settings.Agents;
            if (!cfg.Enabled)
            {
                return;
            }

            if (cfg.Sources is { Count: > 0 } &&
                !cfg.Sources.Any(s => string.Equals(s, evt.Source, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            if (!_dedupe.Add(evt.DedupeKey))
            {
                return;
            }

            // 去重集合只留最近 200 条，避免长期运行越攒越多。
            if (_dedupe.Count > 200)
            {
                _dedupe.Clear();
            }

            Log.Info($"AI 完成事件：source={evt.Source} title={evt.Title} status={evt.Status}");

            _notices.Insert(0, new AgentNotice { Event = evt });
            while (_notices.Count > Math.Max(5, _settings.RecentEvents))
            {
                _notices.RemoveAt(_notices.Count - 1);
            }

            _unseenAgentEvents++;
            UpdateAgentBadge();

            if (cfg.ShowPopup)
            {
                ShowAgentPopup(evt);
            }
        });
    }

    private void UpdateAgentBadge()
    {
        var show = _settings.Agents.Enabled && _settings.Agents.ShowInPanel;
        _agentButton.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show)
        {
            return;
        }

        _agentBadge.Text = _unseenAgentEvents <= 0
            ? string.Empty
            : _unseenAgentEvents > 9 ? "9+" : _unseenAgentEvents.ToString();
        _agentBadge.Visibility = _unseenAgentEvents <= 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowAgentPopup(AgentEvent evt)
    {
        _popup ??= new AgentPopup(TimeSpan.FromSeconds(Math.Clamp(_settings.Agents.PopupSeconds, 3, 120)));
        _popup.Push(evt);

        // Push 之后窗口已经有实际尺寸，这时再按任务栏所在边把气泡摆到面板旁边。
        _popup.PlaceNear(
            _taskbar.ToPanelDockRect(
                (int)Math.Round(_settings.PanelWidth * WindowNative.GetDpiScale(_windowHandle)),
                (int)Math.Max(12, Math.Round(_taskbar.Thickness * _settings.ThicknessRatio)),
                0,
                0),
            _taskbar.Edge);
    }

    /// <summary>点「AI」按钮：展开最近完成的对话，点条目直接跳回去。</summary>
    private void ShowAgentMenu()
    {
        _unseenAgentEvents = 0;
        UpdateAgentBadge();

        if (_notices.Count == 0)
        {
            MessageBox.Show(
                $"还没有收到助手完成通知。\n\n收件箱目录：\n{_inbox.Directory}\n\n" +
                "任何程序往该目录写一个事件 json 就能推到这里；dsh 的插件会自动写。",
                "TaskbarPulse",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var menu = new ContextMenu
        {
            PlacementTarget = _agentButton,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
        };

        foreach (var notice in _notices.Take(8))
        {
            var evt = notice.Event;
            var item = new MenuItem
            {
                Header = $"{notice.Glyph}  {notice.Title}  ·  {evt.Source}  {evt.Timestamp:HH:mm}",
                ToolTip = string.IsNullOrWhiteSpace(evt.Summary) ? evt.Link : evt.Summary,
            };
            item.Click += (_, _) => AgentNavigator.Navigate(evt);
            menu.Items.Add(item);
        }

        menu.Items.Add(new Separator());
        var open = new MenuItem { Header = "打开收件箱目录" };
        open.Click += (_, _) => _inbox.OpenInExplorer();
        menu.Items.Add(open);

        var clear = new MenuItem { Header = "清空最近完成" };
        clear.Click += (_, _) =>
        {
            _notices.Clear();
            _unseenAgentEvents = 0;
            UpdateAgentBadge();
        };
        menu.Items.Add(clear);

        menu.IsOpen = true;
    }

    /// <summary>
    /// 横向任务栏：面板就是一条横条；
    /// 竖向任务栏（左/右）：把横条整体旋转 90°，让它顺着任务栏往下排，
    /// 这样按钮、文字的方向仍然和正常阅读方向一致（和 TaskbarLyrics 的做法一样）。
    /// </summary>
    private void ApplyOrientation(int crossAxisPx, double dpiScale)
    {
        var vertical = _taskbar.IsVertical;
        var transform = vertical
            ? new RotateTransform(_taskbar.Edge == TaskbarEdge.Left ? 90 : 270)
            : null;
        if (!ReferenceEquals(_root.LayoutTransform, transform))
        {
            _root.LayoutTransform = transform;
        }

        // 旋转后 WPF 的 DesiredSize 会跟着换轴，这里直接按屏幕像素反推逻辑尺寸。
        var logicalThickness = crossAxisPx / (dpiScale <= 0 ? 1.0 : dpiScale);
        _root.Width = vertical ? logicalThickness : double.NaN;
        _root.Height = vertical ? double.NaN : logicalThickness;
    }

    /// <summary>把窗口摆到面板应有的位置。</summary>
    public void Reposition()
    {
        if (_windowHandle == nint.Zero || !_taskbar.IsValid)
        {
            return;
        }

        var ratio = WindowNative.GetDpiScale(_windowHandle);
        var crossAxisPx = (int)Math.Max(12, Math.Round(_taskbar.Thickness * _settings.ThicknessRatio));

        // 面板钉在任务栏起端（原天气挂件的位置），**不跟着开始按钮跑**。
        // 开始按钮/应用图标是居中的，如果让面板去避让它们，面板就会跟着一起飘，
        // 还会反过来盖住右边的图标。正确的做法是反客为主：
        // 面板从起端开始长，但长度上限卡在「任务栏中间内容区」的最左边界，
        // 这样图标再多、面板再宽也绝不会挤到它们（见 ComputePanelLength）。
        var gapPx = (int)Math.Round(6 * ratio);

        // 面板主体永远是横向排版的；竖向任务栏时靠 LayoutTransform 旋转 90°，
        // 所以"沿任务栏方向"的长度就是面板的逻辑宽度。
        var alongPx = ComputePanelLength(ratio, gapPx);
        var desired = _taskbar.ToPanelDockRect(alongPx, crossAxisPx, 0, gapPx);

        ApplyOrientation(crossAxisPx, ratio);

        if (_settings.DockMode == DockMode.AppBar)
        {
            if (!_appBar.IsRegistered || _appBar.WindowHandle != _windowHandle)
            {
                _appBar.Remove();
                _appBar.WindowHandle = _windowHandle;
            }

            // 面板横向生长：横向任务栏用 ABE_LEFT，竖左任务栏用 ABE_TOP，竖右任务栏用 ABE_BOTTOM。
            _appBar.SetPosition(desired, TaskbarLocator.ToPanelAppBarEdge(_taskbar.Edge));
            if (_appBar.DockedRect.Width > 0)
            {
                desired = _appBar.DockedRect;
            }
        }
        else
        {
            // Docker 式叠靠：贴在任务栏内侧，但不向 shell 申请独占空间，
            // 因此不会把桌面窗口挤走（AppBar 模式会）。
            if (_appBar.IsRegistered)
            {
                _appBar.Remove();
            }

            // 悬浮条需要不透明底（否则会透出下面的窗口），由 ApplySettings 按模式设置背景。
            NativeMethods.SetWindowPos(
                _windowHandle,
                NativeMethods.HWND_TOPMOST,
                desired.Left,
                desired.Top,
                desired.Width,
                desired.Height,
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
        }

        SetVisible(ShouldShow());
    }

    /// <summary>
    /// 计算面板沿任务栏方向的长度（屏幕物理像素）。
    ///
    /// 规则：
    /// 1. 首选设置里的 <see cref="AppSettings.PanelWidth"/>；
    /// 2. 量出任务栏中间内容区（开始按钮/搜索框/图标）的最左边界，
    ///    面板最多长到那里再留一点空隙 —— 图标再多也挤不到面板，
    ///    面板也不会压住开始按钮；
    /// 3. 内容区离得很远（任务栏很空）时不会无限长，仍按设置宽度走；
    /// 4. 图标靠左布局（`TaskbarAl = 0`）时任务栏起端没有空位，退回最小宽度，
    ///    免得整条面板把图标区全盖住（用户可以再缩短面板或关掉首尾留白）。
    /// </summary>
    private int ComputePanelLength(double dpiScale, int gapPx)
    {
        var desired = (int)Math.Round(_settings.PanelWidth * dpiScale);
        var minimum = (int)Math.Round(MinPanelWidth * dpiScale);

        var lead = TaskbarLocator.MeasureContentLead(_taskbar.TaskbarHandle, _taskbar);
        if (lead is { } contentLead)
        {
            var origin = _taskbar.IsVertical ? _taskbar.TaskbarRect.Top : _taskbar.TaskbarRect.Left;
            var available = contentLead - origin - gapPx;
            if (available > 0)
            {
                var centerAligned = TaskbarLocator.IsCenterAligned();
                var budget = centerAligned ? available : (int)Math.Round(available * 0.35);
                if (budget < minimum)
                {
                    // 图标靠左布局时起端没有空位：宁可贴到最小宽度，也不整条盖住图标区。
                    return minimum;
                }

                return Math.Min(desired, budget);
            }
        }

        return desired;
    }

    /// <summary>任务栏很挤时面板能缩到的最小长度（逻辑像素）。</summary>
    private const double MinPanelWidth = 168;

    /// <summary>应用设置。</summary>
    public void ApplySettings(AppSettings settings, bool reposition = true)
    {
        _settings = settings;
        var light = settings.FollowSystemTheme && ThemeHelper.CurrentTheme == SystemTheme.Light;
        _palette = light ? PanelPalette.Light : PanelPalette.Dark;
        _palette = WithAccent(_palette, ResolveAccent(settings, _snapshot));

        ApplySurface();
        _title.Foreground = new SolidColorBrush(_palette.Text);
        _artist.Foreground = new SolidColorBrush(_palette.MutedText);
        _time.Foreground = new SolidColorBrush(_palette.MutedText);
        _progressFill.Fill = new SolidColorBrush(_palette.Accent);
        _progressTrack.Fill = new SolidColorBrush(WithAlpha(_palette.MutedText, 0x33));
        _likeButton.Visibility = settings.ShowLikeButton ? Visibility.Visible : Visibility.Collapsed;
        _transport.Visibility = settings.ShowControls ? Visibility.Visible : Visibility.Collapsed;
        _progressBar.Visibility = settings.ShowProgress ? Visibility.Visible : Visibility.Collapsed;
        _time.Visibility = settings.ShowTime && settings.ShowProgress ? Visibility.Visible : Visibility.Collapsed;
        _coverBorder.Visibility = settings.ShowAlbumArt ? Visibility.Visible : Visibility.Collapsed;

        var coverSize = Math.Max(16, Math.Round(Math.Min(ThicknessDip() - 6, ThicknessDip() * 0.78)));
        _coverBorder.Width = coverSize;
        _coverBorder.Height = coverSize;
        _coverBorder.CornerRadius = new CornerRadius(Math.Min(settings.CoverCornerRadius, coverSize / 2));
        _title.FontSize = Math.Max(10, Math.Round(12.5 * Math.Min(1.25, ThicknessDip() / 32)));
        _artist.FontSize = Math.Max(9, Math.Round(10.5 * Math.Min(1.25, ThicknessDip() / 32)));

        // 任务栏右半段是托盘的固定地盘，永远碰不到；所以面板的右边距不该沿用左边距
        // （右边距大 → 内容被往左压、左边多出一截空白，看起来像"左边有个缺口"）。
        // 内容层的留白统一由 _content.Padding 控制，这里把旧的内边距清掉。
        _layout.Margin = new Thickness(0);
        _transport.Margin = new Thickness(0);
        _likeButton.Margin = new Thickness(0);
        UpdateAgentBadge();

        ApplySnapshotToUi();
        StartScrollAnimation();

        if (reposition)
        {
            Reposition();
        }
    }

    /// <summary>开始轮询与动画计时器。</summary>
    public void StartTimers()
    {
        _pollCts?.Cancel();
        _pollCts = new CancellationTokenSource();
        var token = _pollCts.Token;
        _ = PollLoopAsync(token);

        _ticker = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(500),
        };
        _ticker.Tick += (_, _) => TickerOnTick();
        _ticker.Start();

        _scrollTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(40),
        };
        _scrollTimer.Tick += (_, _) => ScrollOnTick();
        _scrollTimer.Start();
    }

    public void StopTimers()
    {
        _pollCts?.Cancel();
        _pollCts = null;
        _ticker?.Stop();
        _scrollTimer?.Stop();
    }

    public void ToggleVisibility() => SetVisible(!IsVisible);

    public void ShowSettingsWindow()
    {
        var window = new SettingsWindow(_store, _media);
        window.Show();
    }

    public async Task ExecuteAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            Log.Warn($"命令执行失败：{ex.Message}");
        }

        await PollAsync();
    }

    private async Task PollAsync()
    {
        var snapshot = await _media.PollAsync().ConfigureAwait(true);
        ApplySnapshot(snapshot);
    }

    private async Task PollLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(700), token).ConfigureAwait(false);
                var snapshot = await _media.PollAsync(token).ConfigureAwait(false);
                if (token.IsCancellationRequested)
                {
                    break;
                }

                await Dispatcher.InvokeAsync(() => ApplySnapshot(snapshot));
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Log.Debug($"轮询异常：{ex.Message}");
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(2), token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private void ApplySnapshot(MediaSnapshot snapshot)
    {
        var ignored = snapshot.SourceAppId is not null &&
            _settings.IgnoredApps.Any(x => !string.IsNullOrWhiteSpace(x) &&
                snapshot.SourceAppId.Contains(x, StringComparison.OrdinalIgnoreCase));

        _snapshot = ignored ? MediaSnapshot.Empty : snapshot;
        if (_snapshot.TrackKey != _lastTrackKey)
        {
            _lastTrackKey = _snapshot.TrackKey;
            _scrollOffset = 0;
        }

        ApplySnapshotToUi();
        SetVisible(ShouldShow());
        TickerOnTick();
    }

    private void ApplySnapshotToUi()
    {
        var snapshot = _snapshot;
        var signature = snapshot.TrackKey.GetHashCode() ^ snapshot.Status.GetHashCode() ^ (snapshot.Artwork?.Length ?? 0);
        if (signature == _lastApplySignature)
        {
            return;
        }

        _lastApplySignature = signature;

        _title.Text = snapshot.HasTrack ? snapshot.Title : "未在播放";
        _artist.Text = snapshot.HasTrack
            ? (string.IsNullOrWhiteSpace(snapshot.Artist) ? snapshot.SourceFriendlyName : snapshot.Artist)
            : (string.IsNullOrWhiteSpace(snapshot.SourceAppId) ? "打开任意播放器开始播放" : snapshot.SourceAppId);

        var artwork = ArtworkCache.FromBytes(snapshot.Artwork, snapshot.ArtworkKey);
        _cover.Source = artwork;
        _coverBorder.Visibility = _settings.ShowAlbumArt && artwork is not null ? Visibility.Visible : Visibility.Collapsed;

        if (_settings.AccentFollowsArtwork)
        {
            var accent = ResolveAccent(_settings, snapshot);
            _palette = WithAccent(_palette, accent);
            _progressFill.Fill = new SolidColorBrush(accent);
        }

        ApplySurface();
        _playButton.Content = snapshot.IsPlaying ? "\u23F8" : "\u25B6";
        _playButton.IsEnabled = snapshot.CanPlayPause;
        _nextButton.IsEnabled = snapshot.CanNext;
        _prevButton.IsEnabled = snapshot.CanPrevious;
        _likeButton.Content = _liked ? "\u2665" : "\u2661";
        _likeButton.Foreground = new SolidColorBrush(_liked ? _palette.Accent : _palette.MutedText);

        UpdateTitleClip();
        TickerOnTick();
    }

    private void TickerOnTick()
    {
        var now = DateTimeOffset.Now;
        if (_snapshot.Duration > TimeSpan.Zero && _settings.ShowProgress)
        {
            var progress = _snapshot.Progress(now);
            var width = _progressBar.ActualWidth > 0 ? _progressBar.ActualWidth : Math.Max(40, Width - 16);
            _progressFill.Width = Math.Max(0, width * progress);
            if (_settings.ShowTime)
            {
                _time.Text = $"{FormatTime(_snapshot.ExtrapolatedPosition(now))}/{FormatTime(_snapshot.Duration)}";
            }
        }
        else
        {
            _progressFill.Width = 0;
            _time.Text = string.Empty;
        }
    }

    private static string FormatTime(TimeSpan value) =>
        value.TotalHours >= 1 ? $"{(int)value.TotalHours}:{value.Minutes:00}:{value.Seconds:00}" : $"{value.Minutes}:{value.Seconds:00}";

    private bool ShouldShow() => _settings.Enabled && (!_settings.HideWhenNoMedia || _snapshot.HasTrack);

    private void SetVisible(bool visible)
    {
        if (visible)
        {
            if (!IsVisible)
            {
                Show();
            }

            NativeMethods.SetWindowPos(
                _windowHandle, nint.Zero, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
        }
        else if (IsVisible)
        {
            Hide();
        }
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && _settings.DoubleClickToOpenPlayer)
        {
            ActivatePlayer();
            return;
        }

        if (_settings.DockMode == DockMode.AppBar)
        {
            return;
        }

        try
        {
            DragMove();
        }
        catch
        {
            // 拖动失败（例如鼠标未按下）时忽略。
        }
    }

    private void ActivatePlayer()
    {
        var appId = _snapshot.SourceAppId;
        if (string.IsNullOrWhiteSpace(appId))
        {
            return;
        }

        var processPath = ProcessPathForAppId(appId);
        if (processPath is null)
        {
            Log.Debug($"找不到播放器路径：{appId}");
            return;
        }

        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = processPath,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Log.Warn($"启动播放器失败：{ex.Message}");
        }
    }

    private static string? ProcessPathForAppId(string appId)
    {
        try
        {
            var relative = appId.Replace('\\', '/');
            foreach (var candidate in relative.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!candidate.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                return candidate;
            }
        }
        catch
        {
            // 忽略解析异常。
        }

        return null;
    }

    private async Task ToggleLikeAsync()
    {
        var cfg = _settings.Netease;
        if (!cfg.Enabled)
        {
            _likeButton.ToolTip = "喜欢功能需要先在设置里启用「网易云 OpenAPI」";
            return;
        }

        _likeButton.IsEnabled = false;
        try
        {
            // 先看 SMTC 里有没有现成的 ID，没有再按歌名+歌手搜。
            var songId = NeteaseClient.TryParseSongId(_snapshot.SourceAppId, _snapshot.TrackKey);
            if (songId <= 0)
            {
                songId = await _netease.ResolveSongIdAsync(cfg.ApiBaseUrl, cfg.Cookie, _snapshot.Title, _snapshot.Artist, CancellationToken.None)
                    .ConfigureAwait(true);
            }

            if (songId <= 0)
            {
                _likeButton.ToolTip = "在网易云里找不到这首歌";
                return;
            }

            var target = !_liked;
            var result = await _netease.SetLikeAsync(cfg.ApiBaseUrl, cfg.Cookie, songId, target, CancellationToken.None)
                .ConfigureAwait(true);
            if (result.Ok)
            {
                _liked = target;
                _likeButton.Content = _liked ? "\u2665" : "\u2661";
                _likeButton.Foreground = new SolidColorBrush(_liked ? _palette.Accent : _palette.MutedText);
                _likeButton.ToolTip = _liked ? $"已加入我喜欢的音乐（{songId}）" : $"已取消红心（{songId}）";
            }
            else
            {
                _likeButton.ToolTip = $"操作失败：{result.Message}";
                Log.Warn($"网易云喜欢失败：{result.Message}");
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"网易云喜欢异常：{ex.Message}");
            _likeButton.ToolTip = "操作失败，详见日志";
        }
        finally
        {
            _likeButton.IsEnabled = true;
        }
    }

    private void ShowContextMenu()
    {
        var menu = new ContextMenu();
        var toggle = new MenuItem { Header = IsVisible ? "隐藏面板" : "显示面板" };
        toggle.Click += (_, _) => ToggleVisibility();
        menu.Items.Add(toggle);

        var settings = new MenuItem { Header = "设置…" };
        settings.Click += (_, _) => ShowSettingsWindow();
        menu.Items.Add(settings);

        var exit = new MenuItem { Header = "退出 TaskbarPulse" };
        exit.Click += (_, _) => Application.Current.Shutdown();
        menu.Items.Add(exit);

        menu.IsOpen = true;
    }

    private void SetHover(bool hover)
    {
        if (_barBackground.Background is not SolidColorBrush && !hover)
        {
            return;
        }

        // 悬停不再靠描边（那是"窗口"的语汇），而是把底色整体提亮一档，
        // 像任务栏图标被鼠标扫到时那种微妙变化。
        AnimateSurfaceBrightness(hover);
    }

    private void AnimateSurfaceBrightness(bool hover)
    {
        var target = hover ? 0.10 : 0.0;
        var brush = _barBackground.Background as LinearGradientBrush;
        if (brush is null)
        {
            if (_barBackground.Background is SolidColorBrush solid)
            {
                _barBackground.Background = new SolidColorBrush(
                    Blend(solid.Color, Colors.White, target));
            }

            return;
        }

        var baseColor = TaskbarSurface.Current;
        var lit = Blend(baseColor, Colors.White, target);
        var fade = Color.FromArgb(0x00, lit.R, lit.G, lit.B);
        var stops = new (double Offset, Color Color)[]
        {
            (0.00, lit),
            (0.70, lit),
            (1.00, fade),
        };

        var animated = new LinearGradientBrush
        {
            StartPoint = new System.Windows.Point(0, 0.5),
            EndPoint = new System.Windows.Point(1, 0.5),
        };
        foreach (var (offset, color) in stops)
        {
            animated.GradientStops.Add(new GradientStop(color, offset));
        }

        var duration = TimeSpan.FromMilliseconds(120);
        animated.BeginAnimation(
            Brush.OpacityProperty,
            new DoubleAnimation(0, 1, duration) { FillBehavior = FillBehavior.Stop });

        _barBackground.Background = animated;
    }

    private static Color Blend(Color baseColor, Color over, double amount)
    {
        amount = Math.Clamp(amount, 0, 1);
        byte Mix(byte a, byte b) => (byte)Math.Round(a + (b - a) * amount);
        return Color.FromArgb(baseColor.A, Mix(baseColor.R, over.R), Mix(baseColor.G, over.G), Mix(baseColor.B, over.B));
    }

    private string _scrollText = string.Empty;
    private double _scrollOffset;
    private double _scrollPhase;

    private void UpdateTitleClip()
    {
        if (_titleCanvas.ActualWidth <= 0)
        {
            return;
        }

        _title.Width = double.NaN;
        _title.MaxWidth = _titleCanvas.ActualWidth;
        if (_title.ActualWidth > _titleCanvas.ActualWidth + 1)
        {
            _title.MaxWidth = double.PositiveInfinity;
            _title.Width = _title.ActualWidth;
            _titleCanvas.Clip = new RectangleGeometry(new Rect(0, 0, _titleCanvas.ActualWidth, _titleCanvas.ActualHeight));
        }
        else
        {
            _titleCanvas.Clip = null;
        }

        _scrollText = _title.Text;
    }

    private void StartScrollAnimation()
    {
        _scrollOffset = 0;
        _scrollPhase = 0;
        if (_titleTransform is not null)
        {
            _titleTransform.X = 0;
        }
    }

    private void ScrollOnTick()
    {
        if (!_settings.ScrollTitle || _titleCanvas.Clip is null)
        {
            _titleTransform.X = 0;
            return;
        }

        var overflow = _title.ActualWidth - _titleCanvas.ActualWidth;
        if (overflow <= 1)
        {
            _titleTransform.X = 0;
            return;
        }

        var step = _settings.ScrollSpeed;

        // 先停留 1.5 秒再开始滚动：用 phase 模拟停顿。
        _scrollPhase += 0.04;
        if (_scrollPhase < 1.5)
        {
            return;
        }

        _scrollOffset += step;
        if (_scrollOffset > overflow + 20)
        {
            _scrollOffset = 0;
            _scrollPhase = 0;
        }

        _titleTransform.X = -_scrollOffset;
    }

    /// <summary>
    /// 把当前配色与背景刷到面板底上。
    ///
    /// 反例（v0.1.0 的做法，用户评价"一眼看出是叠上去的程序"）：
    /// 圆角胶囊 + 1px 描边 + 外阴影 + 偏冷的深色底。四条都在强调"我是另一个窗口"。
    /// 现在的做法是**让面板消失进任务栏**：底色取自任务栏本身，右端渐隐到透明，
    /// 没有描边、没有阴影、没有圆角（横向任务栏时干脆铺满整条高度）。
    /// </summary>
    private void ApplySurface()
    {
        var taskbarColor = TaskbarSurface.Sample(out var age);
        if (age > TaskbarSurface.AgeMilliseconds || _surfaceColor != taskbarColor)
        {
            _surfaceColor = taskbarColor;
            TaskbarSurface.AcceptSample(taskbarColor, _palette == PanelPalette.Light);
        }

        var baseColor = TaskbarSurface.Current;
        var solid = _settings.DockMode == DockMode.AppBar;
        _barBackground.Background = TaskbarSurface.BuildBackdrop(baseColor, solid, _settings.PanelWidth);

        // 横向任务栏时面板必须**铺满整条高度、直角**：任务栏本身就是这么一条通栏，
        // 面板一旦圆角，边角就会露出下面的壁纸，立刻变成"贴上去的小卡片"。
        // 竖向任务栏从屏幕边缘往中间长，右端给个小圆角反而更自然。
        _barBackground.CornerRadius = _taskbar.IsVertical && !solid
            ? new CornerRadius(0, 8, 8, 0)
            : new CornerRadius(0);

        // 封面毛玻璃只在"有图可模糊"时轻轻垫一层，不参与不透明度计算。
        if (_settings.UseArtworkBackground && _snapshot.Artwork is { Length: > 0 })
        {
            var blurred = ArtworkCache.BlurredBackground(_snapshot.Artwork, _snapshot.ArtworkKey, 64, 64);
            if (blurred is not null)
            {
                _artworkLayer.Visibility = Visibility.Visible;
                _artworkLayer.Opacity = 0.18;
                _artworkLayer.Background = new ImageBrush(blurred)
                {
                    Stretch = Stretch.UniformToFill,
                };
            }
            else
            {
                _artworkLayer.Visibility = Visibility.Collapsed;
            }
        }
        else
        {
            _artworkLayer.Visibility = Visibility.Collapsed;
        }

        // 贴在任务栏上的窗口不需要投影：任务栏本身已经是画面最上层，
        // 加影子反而会让边缘"浮"起来。
        _panelGrid.Effect = null;
    }

    private Color ResolveAccent(AppSettings settings, MediaSnapshot snapshot)
    {
        if (settings.AccentFollowsArtwork && snapshot.Artwork is { Length: > 0 })
        {
            var dominant = ArtworkCache.DominantColor(snapshot.Artwork, snapshot.ArtworkKey);
            if (dominant is { } color)
            {
                return color;
            }
        }

        return ParseColor(settings.AccentColor, PanelPalette.Dark.Accent);
    }

    private static Color ParseColor(string? value, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        try
        {
            return (Color)ColorConverter.ConvertFromString(value);
        }
        catch
        {
            return fallback;
        }
    }

    private static Color WithAlpha(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);

    /// <summary>
    /// 换一个强调色，同时把文字色重算成"在当前任务栏底色上读得清"的那一档。
    ///
    /// 只换强调色不够：任务栏采样值在深色主题下也可能偏亮（浅色壁纸 + 透明效果），
    /// 这时还用近白文字就会糊成一片。所以文字色一律从采样亮度推出来。
    /// </summary>
    private static PanelPalette WithAccent(PanelPalette source, Color accent)
    {
        var ink = TaskbarSurface.Ink;
        var light = ink.R > 0x80;
        return new PanelPalette
        {
            Accent = accent,
            Text = light ? Color.FromRgb(0xF3, 0xF6, 0xFB) : Color.FromRgb(0x1A, 0x1D, 0x22),
            MutedText = light ? Color.FromRgb(0x9C, 0xA7, 0xB8) : Color.FromRgb(0x5F, 0x69, 0x77),
            Hover = light ? Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1F, 0x00, 0x00, 0x00),
            Pressed = light ? Color.FromArgb(0x4D, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x38, 0x00, 0x00, 0x00),
        };
    }

    private double ThicknessDip()
    {
        if (!_taskbar.IsValid)
        {
            return 36;
        }

        return Math.Max(16, _taskbar.Thickness * _settings.ThicknessRatio / WindowNative.GetDpiScale(_windowHandle));
    }

    private static double GetDpiScale(nint hwnd)
    {
        var dpi = hwnd != nint.Zero ? NativeMethods.GetDpiForWindow(hwnd) : 96;
        return dpi <= 0 ? 1.0 : dpi / 96.0;
    }

    private static Button CreateIconButton(string glyph, double size)
    {
        var button = new Button
        {
            Content = glyph,
            Width = size,
            Height = size,
            FontSize = size * 0.55,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Focusable = false,
            VerticalAlignment = VerticalAlignment.Center,
        };
        return button;
    }
}