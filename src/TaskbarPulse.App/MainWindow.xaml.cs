using System.IO;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using TaskbarPulse.Agents;
using TaskbarPulse.Lyrics;
using TaskbarPulse.Media;
using TaskbarPulse.Settings;
using TaskbarPulse.Widgets;

namespace TaskbarPulse;

/// <summary>
/// 主面板窗口：无边框、不抢焦点的 AppBar/浮层窗口，停靠在任务栏左端（或上端）。
/// </summary>
public class MainWindow : Window
{
    private readonly Border _root;
    private readonly Border _barBackground;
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

    /// <summary>进度条上的拖拽把手：一个 8px 的小圆点，指示当前位置，也方便按住拖。</summary>
    private readonly Ellipse _progressThumb;

    /// <summary>进度条左端要空出来的距离 = 内容留白 + 封面宽度 + 封面右侧间距。</summary>
    private double _progressInset = 4;
    private readonly StackPanel _transport;
    private readonly Button _playButton;
    private readonly Button _prevButton;
    private readonly Button _nextButton;
    private readonly Grid _layout;
    private readonly Canvas _titleCanvas;
    private readonly TranslateTransform _titleTransform;

    private readonly SettingsStore _store;
    private readonly IMediaService _media;
    private readonly AppBarDock _appBar;
    private readonly WindowCallbacks _callbacks;

    private TaskbarSnapshot _taskbar = TaskbarSnapshot.Empty;
    private AppSettings _settings;
    private MediaSnapshot _snapshot = MediaSnapshot.Empty;
    private PanelPalette _palette = PanelPalette.Dark;
    private string _lastTrackKey = string.Empty;
    private MenuFlyout? _menuFlyout;
    private AgentCardWindow? _agentCard;
    private bool _hoverActive;

    /// <summary>最近一次把窗口提到 z 序最前的时间戳（Environment.TickCount64）。</summary>
    private long _zTopAt;
    private readonly LyricFetcher _lyrics = new();
    private LyricDocument? _currentLyrics;
    private string? _lyricTrackKey;
    private string? _lastLyricText;
    private int _pausedLyricIndex = -1;

    // ---- 本地播放时钟 ----------------------------------------------------
    // 有些播放器（网易云最典型）通过 SMTC 给的 position / duration 一直是 0，
    // 只有 status 是 Playing。直接信它会有两个后果：
    //   1. 进度条算不出比例，整条被藏起来 —— 用户看到的就是"进度条不见了"；
    //   2. 歌词永远取到第一行，或者随着 0 点反复重置而乱跳。
    // 所以这里自己走一条时间线：拿到可信位置就校准，拿不到就按墙上时间往前推。
    private DateTimeOffset _clockStamp = DateTimeOffset.Now;
    private TimeSpan _clockPosition;
    private TimeSpan _clockDuration;
    private string _clockKey = string.Empty;
    private bool _clockRunning;
    private string? _lyricFlyoutText;
    private FlyoutWindow? _lyricFlyout;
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

    /// <summary>_dedupe 是 HashSet，没有稳定的弹出顺序；另开一条插入队列好按最旧淘汰。</summary>
    private readonly Queue<string> _dedupeOrder = new();
    private readonly Button _agentButton;
    /// <summary>助手入口的自绘图标（中心节点 + 三个卫星），换主题时要重画。</summary>
    private FrameworkElement _agentIcon;

    /// <summary>角标底板：带强调色底的小胶囊，白字在它里面。显示/隐藏控制的是它。</summary>
    private readonly Border _agentBadgeHost;

    /// <summary>角标里的数字。</summary>
    private readonly TextBlock _agentBadge;
    private int _unseenAgentEvents;

    /// <summary>每秒确认一次自己的窗口还活着（任务栏重建会把子窗口一起带走）。</summary>
    private readonly DispatcherTimer _healthTimer;

    /// <summary>防止「采样→重算配色→再采样」递归。</summary>
    private bool _paletteSyncing;

    /// <summary>助手图标当前是按浅色还是深色画的（换深浅时才重画）。</summary>
    private bool _iconLight;

    public MainWindow(SettingsStore store, IMediaService media)
    {
        _store = store;
        _media = media;
        _settings = store.Current;
        _taskbarWatcher = new TaskbarWatcher(this);

        // 系统主题（深/浅）一变就重算配色：否则面板会一直停在启动时的那套颜色上。
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

        // 换主题时 explorer 会重建任务栏，我们的子窗口被连带销毁却收不到 Closed，
        // 只能自己定期确认窗口还活着。
        _healthTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(1),
        };
        _healthTimer.Tick += OnHealthTick;
        _healthTimer.Start();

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

        // 字体的用色和 Win11 任务栏保持一致：系统用 Segoe UI Variable Text，
        // 行高更紧、字重更细，看起来才像任务栏自己的一部分而不是贴上去的标签。
        _title = new TextBlock
        {
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransform = _titleTransform,
        };

        _artist = new TextBlock
        {
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 11,
            FontWeight = FontWeights.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };

        // 面板是钉在任务栏上的小条，字很小（11~12.5px）。
        // - UseLayoutRounding + SnapsToDevicePixels 会把每个字形强行对到整数像素，笔画发硬；
        // - ClearType 的次像素着色在这种字号下会产生彩色毛边，比周围系统菜单更「锐」。
        // 所以这里改成灰度抗锯齿 + Ideal 排版：笔画边缘是均匀的灰阶过渡，
        // 与 Win11 自身的小字号渲染风格一致，看起来才不像后贴上去的。
        // 封面图仍保留高质量缩放（位图需要它）。
        foreach (var block in new[] { _title, _artist })
        {
            TextOptions.SetTextFormattingMode(block, TextFormattingMode.Ideal);
            TextOptions.SetTextRenderingMode(block, TextRenderingMode.Grayscale);
            TextOptions.SetTextHintingMode(block, TextHintingMode.Auto);
        }

        _titleCanvas = new Canvas { ClipToBounds = true };

        _cover = new Image
        {
            Stretch = Stretch.UniformToFill,
            SnapsToDevicePixels = false,
        };
        RenderOptions.SetBitmapScalingMode(_cover, BitmapScalingMode.HighQuality);

        // 圆形封面靠 Border.CornerRadius + 裁剪实现（见 ApplySettings 里的 ClipCoverToCircle）。

        _coverBorder = new Border
        {
            // 圆形封面：圆角取边长一半（26/2），在 ApplySettings 里会随实际尺寸重算。
            CornerRadius = new CornerRadius(13),
            ClipToBounds = true,
            Child = _cover,
            VerticalAlignment = VerticalAlignment.Center,
            Width = 26,
            Height = 26,
        };

        // 进度线：只在真的有播放进度时才画，而且只是一条 2px 的细线。
        // 空轨道（还没播放/没有时长时）一律不显示 —— 它会横着贯穿整个面板，
        // 看起来就像面板底下压了一条多余的灰线。
        _progressTrack = new Rectangle { RadiusX = 1, RadiusY = 1 };
        _progressFill = new Rectangle
        {
            RadiusX = 1,
            RadiusY = 1,
            HorizontalAlignment = HorizontalAlignment.Left,
        };

        // 可拖拽：2px 的线自己太细，点不中。外面套一层 12px 高的透明感应区，
        // 只要有播放进度就常驻可点（鼠标移上去光标变手、线也变粗一点）。
        _progressBar = new Grid
        {
            Height = 12,
            VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            // 底部留 3px：把手是 8px 的圆点、要比 2px 的线上下都鼓出来一点，
            // 贴着面板下沿会被窗口裁掉下半边（那样看起来像"点飘在线上方"）。
            Margin = new Thickness(4, 0, 3, 3),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
        };

        var trackHost = new Grid { Height = 2, VerticalAlignment = VerticalAlignment.Bottom };
        trackHost.Children.Add(_progressTrack);
        trackHost.Children.Add(_progressFill);

        // 把手：8px 圆点，圆心压在细线上 —— 位置=当前进度。
        // 它比 2px 的线粗得多，一是能一眼看出"放到哪了"，二是拿它当抓取目标更稳。
        // 垂直方向用 Bottom 对齐并把下边距设成 -3，圆点中心正好落在 2px 轨道的中线上。
        _progressThumb = new Ellipse
        {
            Width = 8,
            Height = 8,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, -3),
            IsHitTestVisible = false,
        };

        _progressBar.Children.Add(trackHost);
        _progressBar.Children.Add(_progressThumb);
        _progressBar.Visibility = Visibility.Collapsed;

        _progressBar.MouseLeftButtonDown += OnProgressMouseDown;
        _progressBar.MouseMove += OnProgressMouseMove;
        _progressBar.MouseLeftButtonUp += OnProgressMouseUp;

        _time = new TextBlock
        {
            FontSize = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0),
        };

        _prevButton = CreateIconButton(Glyphs.Previous, 20);
        _playButton = CreateIconButton(Glyphs.Play, 21);
        _nextButton = CreateIconButton(Glyphs.Next, 20);
        _prevButton.Click += (_, _) => _ = ExecuteAsync(() => _media.SkipPreviousAsync());
        _playButton.Click += (_, _) => _ = ExecuteAsync(() => _media.TogglePlayPauseAsync());
        _nextButton.Click += (_, _) => _ = ExecuteAsync(() => _media.SkipNextAsync());

        // 「喜欢/红心」按钮已移除：它依赖本地 NeteaseCloudMusicApi + 登录 cookie，
        // 对绝大多数用户来说永远是灰的（点下去只会提示「先去配置」），
        // 占着按钮组最右侧的位置却帮不上忙。相关设置项与客户端已一并删除。

        // 未读数角标：做成一小块带底色的圆角胶囊，白字压在强调色上。
        //
        // 原来是一个纯白 9px 字、没有底色，只有当图标本身是深色时才勉强看见；
        // 面板底色来自任务栏采样，浅色主题下白字直接消失（用户反馈「数字看不清」）。
        // 现在无论底层是什么颜色，胶囊都自带对比。
        _agentBadge = new TextBlock
        {
            Text = string.Empty,
            FontSize = 7,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            // 行高压到字高附近，否则胶囊会被 WPF 的行距撑高、看起来是竖长条。
            LineHeight = 7,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
        };

        // 角标只有 7px 字，必须用 Display 排版 + 像素对齐：Ideal 在半像素上
        // 会被灰度抗锯齿抹成一团灰，数字就彻底读不出来（用户原话「数字看不清」）。
        TextOptions.SetTextFormattingMode(_agentBadge, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(_agentBadge, TextRenderingMode.Grayscale);
        TextOptions.SetTextHintingMode(_agentBadge, TextHintingMode.Fixed);

        _agentBadgeHost = new Border
        {
            Background = new SolidColorBrush(_palette.Accent),
            CornerRadius = new CornerRadius(5.5),
            // 11 而不是 14：14 会盖住图标正中，只剩半圈露在外面，
            // 本来是「角上有个数字」，看着像「数字贴在图标上」。
            MinWidth = 11,
            Height = 11,
            Padding = new Thickness(2, 0, 2, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            // 角标放在按钮范围的角上（不再用负边距往外顶）：
            // 面板内容层是 ClipToBounds，负边距会把角标直接裁掉 —— 之前根本没显示出来。
            Margin = new Thickness(0, 0.5, 0.5, 0),
            Visibility = Visibility.Collapsed,
            Child = _agentBadge,
        };

        // 「AI」入口：平时是一盏很淡的聊天图标，有未读完成通知时点亮并带数字角标，
        // 点一下展开最近完成的对话列表（点条目直接跳回那个会话）。
        //
        // 这里不能复用 CreateIconButton：那个按钮的内容是一个 TextBlock，
        // 换成 Grid（图标 + 角标）之后 TextBlock 的隐藏样式就失效了，
        // WPF 会把默认按钮外观（浅色底方块）画出来。
        _agentButton = new Button
        {
            Width = 26,
            Height = 26,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Focusable = false,
            Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center,
            // 和左边三个运输键之间留一道缝：它们是「控制播放」，它是「看通知」，
            // 挤在一起时手指很容易点错（尤其面板只有 26px 高）。
            Margin = new Thickness(4, 0, 0, 0),
            Template = BuildCircularButtonTemplate(),
            ToolTip = "AI 助手完成通知",
        };
        _agentButton.Click += (_, _) => ShowAgentMenu();
        // 图标是自己画的矢量图（中心节点 + 三个卫星），不是字体字形：
        // 对话气泡太像「聊天」，读不出「多个 AI 助手汇聚」的意思。
        // 17 → 21：任务栏图标普遍在 20~24，17 显得拘谨，也点不准。
        _agentIcon = AgentGlyph.CreateBrand(21);
        _agentButton.Content = new Grid
        {
            Width = 26,
            Height = 26,
            Children =
            {
                _agentIcon,
                _agentBadgeHost,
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
        _transport.Children.Add(_agentButton);

        // 按钮宽高必须显式定死：Button 模板换成圆角 Border 后 Measure 不再
        // 自动取 Content 直径，StackPanel 里会被压扁/裁掉。
        // 面板固定宽度下按钮组要吃 5×22px，所以面板最短宽度（168）也得留够，
        // 否则文本列会被挤成 0 宽（见 ComputePanelLength 的 MinPanelWidth）。
        foreach (var child in _transport.Children)
        {
            // agent 按钮自己决定尺寸（26，比运输键大一档），别在这里被压回 20。
            if (child is FrameworkElement element && !ReferenceEquals(element, _agentButton))
            {
                element.Width = 20;
                element.MinWidth = 20;
            }
        }

        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        textStack.Children.Add(_title);
        textStack.Children.Add(_artist);
        _titleCanvas.Children.Add(textStack);
        _titleCanvas.SizeChanged += (_, _) => UpdateTitleClip();

        // 布局用「封面 | 文本（占满剩余） | 按钮组」三列。
        // 之前多一个 Auto 列放时间轴，300px 宽时两列 Auto 抢空间，
        // 按钮组被挤出可视区只剩半截 —— 时间轴留空且只有 10px 字，
        // 直接并进文本列，让按钮组永远贴住右边界。
        _layout = new Grid { Margin = new Thickness(0), ClipToBounds = true };
        _layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _layout.Children.Add(_coverBorder);
        Grid.SetColumn(_titleCanvas, 1);
        _layout.Children.Add(_titleCanvas);
        Grid.SetColumn(_transport, 2);
        _layout.Children.Add(_transport);

        // 内容层单独加边距。水平内边距是逻辑像素，会跟着 DPI 一起放大：
        // 左 7（≈Win11 任务栏图标留白）/ 右 6（托盘侧永远碰不到，留一点呼吸感）。
        // 另外必须整体缩到面板高度以内 —— 面板只占任务栏 86% 高，
        // 垂直内边距会给封面和两行文字留出上下各 2px 的余量，避免贴边被裁。
        _content = new Border
        {
            Child = _layout,
            Padding = new Thickness(7, 2, 6, 2),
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

        // 层级：任务栏本色底 → 内容 → 进度条 → 顶部分隔线
        // （曾经在底色和内容之间还有一层「封面毛玻璃」，因为会把整块面板压暗、
        //   和任务栏对不上色，已经彻底移除。）
        _panelGrid = new Grid
        {
            Children =
            {
                _barBackground,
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

    /// <summary>
    /// 面板窗口被任务栏连带销毁时触发（换深浅主题、换壁纸、explorer 重启）。
    ///
    /// 面板是 `Shell_TrayWnd` 的子窗口，父窗口一销毁子窗口就跟着没了 ——
    /// 但 WPF 的 Window 对象并不知情（不会走 Closing/Closed），于是出现
    /// 「进程还在、日志正常、屏幕上什么都没有」这种最难查的状态。
    /// 由 App 收这个事件重建窗口。
    /// </summary>
    public event EventHandler? Destroyed;

    /// <summary>每秒问一次自己的窗口还在不在。</summary>
    private void OnHealthTick(object? sender, EventArgs e)
    {
        if (_windowHandle == nint.Zero || NativeMethods.IsWindow(_windowHandle))
        {
            return;
        }

        _healthTimer.Stop();
        Log.Warn("面板窗口已不存在（大概率是任务栏被重建），请求重建");
        Destroyed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>重建前先把旧实例的定时器/监听全部停掉，避免两份在跑。</summary>
    public void PrepareForRebuild()
    {
        try
        {
            StopTimers();
            _healthTimer.Stop();
            Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            _taskbarWatcher.Dispose();
            _inbox.EventReceived -= OnAgentEvent;
            _inbox.Dispose();
            _lyrics.Dispose();
        }
        catch (Exception ex)
        {
            Log.Warn($"清理旧面板时出错（可忽略）：{ex.Message}");
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        StopTimers();
        Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        _healthTimer.Stop();
        _taskbarWatcher.Dispose();
        _inbox.EventReceived -= OnAgentEvent;
        _inbox.Dispose();
        _popup?.Close();
        _lyricFlyout?.Close();
        _lyrics.Dispose();
        _appBar.Dispose();
        base.OnClosed(e);
    }

    /// <summary>重新读取任务栏几何，必要时重新停靠。</summary>
    public bool RefreshTaskbar(bool force = false)
    {
        var handle = ResolveTaskbarHandle();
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
    /// 面板应该贴哪块屏幕的任务栏。
    /// 用户没指定屏幕（Primary）时直接用主任务栏，避免多一次枚举；
    /// 指定了屏幕才去按显示器筛 `Shell_SecondaryTrayWnd`。
    /// </summary>
    private nint ResolveTaskbarHandle()
    {
        if (_settings.PanelMonitor == MonitorChoice.Specific)
        {
            var monitor = Monitors.Resolve(_settings.PanelMonitorIndex);
            var handle = TaskbarLocator.FindTaskbarForMonitor(monitor);
            if (handle != nint.Zero)
            {
                return handle;
            }

            Log.Warn($"显示器 {monitor.Index + 1} 上没找到任务栏，退回主任务栏");
        }

        return NativeMethods.FindWindowW("Shell_TrayWnd", null);
    }

    /// <summary>
    /// 收到一条「AI 助手完成」事件。
    ///
    /// 会在后台线程上被调用，所以一切都丢回 UI 线程。
    /// 依次：按来源过滤 → 去重 → 记进最近列表 → 更新角标 → 弹气泡。
    /// </summary>
    /// <summary>
    /// 进程内自测：完全走真实事件那条路，只是不经过收件箱文件。
    ///
    /// 设置里的「发送测试通知」优先调这个 —— 它是判断"到底是收件箱读不到，
    /// 还是弹窗画不出来"的唯一可靠办法：如果这里能弹出，说明展示链路是好的，
    /// 问题就在文件那一侧（目录权限、杀软拦截、生产者没写）。
    /// </summary>
    public void ShowTestNotification()
    {
        var evt = new AgentEvent
        {
            Source = "taskbarpulse",
            SourceLabel = "TaskbarPulse",
            Title = "测试通知",
            Summary = "看到这条说明通知链路是通的",
            Status = "success",
            ProcessName = "TaskbarPulse",
            WorkingDirectory = Environment.CurrentDirectory,
            Timestamp = DateTimeOffset.Now,
        };

        Log.Info("进程内测试通知：开始走真实事件通道");
        OnAgentEvent(null, evt);
    }

    private void OnAgentEvent(object? sender, AgentEvent evt)
    {
        Dispatcher.BeginInvoke(() =>
        {
            var cfg = _settings.Agents;
            if (!cfg.Enabled)
            {
                return;
            }

            // 测试事件永远放行：它 source 是 taskbarpulse，而用户的 Sources 白名单里
            // 只会有 dsh/chatgpt/doubao —— 之前「发送测试通知」点了没反应，
            // 就是被这一层过滤挡掉了（连日志都没有，看起来像按钮坏了）。
            var isTest = string.Equals(evt.Source, "taskbarpulse", StringComparison.OrdinalIgnoreCase);

            if (!isTest &&
                cfg.Sources is { Count: > 0 } &&
                !cfg.Sources.Any(s => string.Equals(s, evt.Source, StringComparison.OrdinalIgnoreCase)))
            {
                Log.Debug($"忽略不在白名单里的来源：{evt.Source}（当前允许 {string.Join("/", cfg.Sources)}）");
                return;
            }

            if (!_dedupe.Add(evt.DedupeKey))
            {
                return;
            }
            _dedupeOrder.Enqueue(evt.DedupeKey);

            // 去重集合只留最近 200 条，避免长期运行越攒越多。
            while (_dedupeOrder.Count > 200)
            {
                _dedupe.Remove(_dedupeOrder.Dequeue());
            }

            Log.Info($"AI 完成事件：source={evt.Source} title={evt.Title} status={evt.Status}");

            _notices.Insert(0, new AgentNotice { Event = evt });
            while (_notices.Count > Math.Max(5, _settings.RecentEvents))
            {
                _notices.RemoveAt(_notices.Count - 1);
            }

            _unseenAgentEvents++;
            UpdateAgentBadge();

            // 免打扰：事件照样记进角标，只是不把卡片糊到用户眼前。
            if (_settings.Agents.DoNotDisturb)
            {
                Log.Debug($"免打扰：只记角标，不弹提示条（{evt.Title}）");
            }
            else if (cfg.ShowPopup)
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
            _agentBadgeHost.Visibility = Visibility.Collapsed;
            return;
        }

        // 空状态不显示「0」：没消息时就是一盏暗灯，有未读才亮起数字。
        _agentBadge.Text = _unseenAgentEvents > 9 ? "9+" : _unseenAgentEvents.ToString();
        _agentBadgeHost.Visibility = _unseenAgentEvents <= 0 ? Visibility.Collapsed : Visibility.Visible;
        _agentButton.ToolTip = _unseenAgentEvents <= 0
            ? "AI 助手完成通知（暂无新消息，点开可看历史）"
            : $"AI 助手完成通知：{_unseenAgentEvents} 条未读";
    }

    private void ShowAgentPopup(AgentEvent evt)
    {
        _popup ??= new AgentPopup(
            SurfacesDark,
            TimeSpan.FromSeconds(Math.Clamp(_settings.Agents.PopupSeconds, 3, 120)));
        _popup.Push(evt);

        // Push 之后窗口已经有实际尺寸，这时再按任务栏所在边把气泡摆到面板旁边。
        _popup.PlaceNear(PopupAnchorRect(), _taskbar.Edge);

        // 落位结果补记一笔：别人机器上"通知不出现"有一半是摆到了屏幕外，
        // 光看"有没有触发"分不出来。放到 Background 优先级再读，拿到的才是最终值。
        Dispatcher.BeginInvoke(
            new Action(() =>
            {
                try
                {
                    Log.Debug($"气泡位置：左={_popup.Left:F0} 上={_popup.Top:F0} 宽={_popup.ActualWidth:F0} 高={_popup.ActualHeight:F0} 可见={_popup.IsVisible} 边={_taskbar.Edge}");
                }
                catch (Exception ex)
                {
                    Log.Debug($"读取气泡位置失败：{ex.Message}");
                }
            }),
            System.Windows.Threading.DispatcherPriority.Background);
    }

    /// <summary>
    /// 气泡的锚点矩形。用户可以把气泡单独指到另一块屏幕（比如面板在主屏、
    /// 通知丢到副屏），所以这里不直接复用面板矩形，而是按气泡自己的屏幕设置
    /// 算出一块「同尺寸、同贴边」的虚拟锚点，交给 <see cref="AgentPopup.PlaceNear"/> 继续摆。
    /// </summary>
    private NativeMethods.RECT PopupAnchorRect()
    {
        var cfg = _settings.Agents;
        var dpiScale = WindowNative.GetDpiScale(_windowHandle);
        var alongPx = (int)Math.Round(_settings.PanelWidth * dpiScale);
        var crossAxisPx = (int)Math.Max(12, Math.Round(_taskbar.Thickness * _settings.ThicknessRatio));

        if (cfg.PopupMonitor == MonitorChoice.Specific)
        {
            var monitor = Monitors.Resolve(cfg.PopupMonitorIndex);
            if (!monitor.IsPrimary)
            {
                // 副屏：沿用面板的宽度/厚度，贴在该屏任务栏起端。
                // 副任务栏一般没有开始按钮占据左侧，所以直接从屏幕左边缘开始。
                var bounds = monitor.Bounds;
                var edgeY = bounds.Bottom - crossAxisPx;
                return new NativeMethods.RECT
                {
                    Left = bounds.Left,
                    Top = edgeY,
                    Right = bounds.Left + alongPx,
                    Bottom = bounds.Bottom,
                };
            }
        }

        return _taskbar.ToPanelDockRect(alongPx, crossAxisPx, 0, 0);
    }

    /// <summary>
    /// 点面板上的气泡图标：弹一张卡片，上半部分是助手入口（dsh / ChatGPT / 豆包），
    /// 下半部分是最近完成的对话通知。点条目就切回去。
    /// </summary>
    private void ShowAgentMenu()
    {
        _unseenAgentEvents = 0;
        UpdateAgentBadge();

        // 每次弹出都重新探测进程状态：用户可能刚关掉 dsh，也可能刚打开 GPT。
        // 传进显示开关：没装的助手默认不出来，用户也可以在设置里强行关掉某个。
        var apps = AgentHub.RefreshStatus(_settings.Agents.AgentVisibility);

        // 复用同一张卡，避免连点时开出好几个窗口。
        if (_agentCard is { IsShown: true })
        {
            _agentCard.Build(apps, _notices, ClearAgentNotices);
            _agentCard.PlaceNear(PanelScreenRect(), _taskbar.Edge);
            return;
        }

        _agentCard = new AgentCardWindow(SurfacesDark, () => _agentCard = null);
        _agentCard.Build(apps, _notices, ClearAgentNotices);
        _agentCard.ShowAtCard(PanelScreenRect(), _taskbar.Edge);
    }

    /// <summary>
    /// 清空「最近完成」列表：只清内存里的通知与角标，不动设置、不动 inbox 里
    /// 还没消费的事件文件（那些是即将展示的新消息，清掉反而丢通知）。
    /// </summary>
    public void ClearAgentNotices()
    {
        _notices.Clear();

        // 只把「已清空」这件事记一次：清掉去重表后，同一批旧事件若被重复投递
        // （生产者重启回放），会立刻把列表又填满。所以保留 dedupe，只清展示列表。
        _unseenAgentEvents = 0;
        UpdateAgentBadge();
        Log.Info("已清空 AI 通知列表（来源白名单与设置保持不变）");
        _popup?.FadeOut();

        // 卡片如果开着，立刻重画成空状态，别等下次打开还挂着旧行。
        if (_agentCard is { IsShown: true })
        {
            var apps = AgentHub.RefreshStatus(_settings.Agents.AgentVisibility);
            _agentCard.Build(apps, _notices, ClearAgentNotices);
        }
    }

    /// <summary>面板在屏幕上的矩形（物理像素），给各种浮层当锚点用。</summary>
    private NativeMethods.RECT PanelScreenRect()
    {
        var ratio = WindowNative.GetDpiScale(_windowHandle);
        var crossAxisPx = (int)Math.Max(12, Math.Round(_taskbar.Thickness * _settings.ThicknessRatio));
        var alongPx = ComputePanelLength(ratio, (int)Math.Round(6 * ratio));
        return _taskbar.ToPanelDockRect(alongPx, crossAxisPx, 0, 0);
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

    /// <summary>
    /// 把封面裁成正圆。
    ///
    /// 为什么不能只设 <c>Border.CornerRadius</c>：那只是把**边框自己**画圆，
    /// 里面的 <c>Image</c> 依然是矩形，四个角会从圆弧外面露出来 ——
    /// 看上去仍是「一张方图配一个圆角框」。<c>ClipToBounds</c> 也只按矩形范围裁，
    /// 对圆角同样无效。所以必须给 Image 一个真正的圆形裁剪几何。
    /// </summary>
    private void ClipCoverToCircle(double radius)
    {
        if (radius <= 0)
        {
            _cover.Clip = null;
            return;
        }

        // 尺寸变化时重建几何：EllipseGeometry 不跟随控件尺寸自动缩放。
        _cover.Clip = new EllipseGeometry(new Point(radius, radius), radius, radius);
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
            // Docker 式叠靠：贴在任务栏上，但不向 shell 申请独占空间，
            // 因此不会把桌面窗口挤走（AppBar 模式会）。
            if (_appBar.IsRegistered)
            {
                _appBar.Remove();
            }

            // 关键：必须挂成任务栏的**子窗口**。
            //
            // 独立的 TOPMOST 浮层在 Win11 上根本压不住任务栏（实测：窗口存在、
            // UIA 能枚举到每个按钮，但像素被任务栏整块盖住，屏幕上什么都看不到）。
            // 挂成子窗口后由 explorer 的窗口管理器一起画，层次天然正确，
            // 任务栏换边时只要改子窗口在客户区坐标里的位置即可。
            TaskbarChildHost.Attach(_windowHandle, _taskbar.TaskbarHandle);

            var client = _taskbar.ToPanelClientRect(alongPx, crossAxisPx, 0, gapPx, gapPx);
            NativeMethods.SetWindowPos(
                _windowHandle,
                nint.Zero,
                client.Left,
                client.Top,
                client.Width,
                client.Height,
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW |
                NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOOWNERZORDER);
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
        // 紧凑形态只剩一个图标，长度固定，不参与下面的避让计算。
        if (_compact)
        {
            return (int)Math.Round(CompactPanelWidth * dpiScale);
        }

        var desired = (int)Math.Round(_settings.PanelWidth * dpiScale);
        var minimum = (int)Math.Round(MinPanelWidth * dpiScale);

        var lead = TaskbarLocator.MeasureContentLead(_taskbar.TaskbarHandle, _taskbar, _windowHandle);
        if (lead is { } contentLead)
        {
            var origin = _taskbar.IsVertical ? _taskbar.TaskbarRect.Top : _taskbar.TaskbarRect.Left;
            var available = contentLead - origin - gapPx;
            if (available > 0)
            {
                var centerAligned = TaskbarLocator.IsCenterAligned();
                var budget = centerAligned ? available : (int)Math.Round(available * 0.35);

                // 空间够就让到设置宽度；不够时**连最小宽度也让位** ——
                // 「宁可窄一点」比「压住开始按钮」好：压住按钮是全损，面板变窄只是难看。
                var result = budget >= minimum ? Math.Min(desired, budget) : Math.Max(budget, 0);
                Log.Debug($"面板长度：desired={desired} lead={contentLead} origin={origin} gap={gapPx} "
                    + $"available={available} center={centerAligned} budget={budget} min={minimum} → {result}");
                return result;
            }
        }

        Log.Debug($"面板长度：desired={desired} lead={(lead?.ToString() ?? "null")}（量不到内容区，按设置宽度走）");
        return desired;
    }

    /// <summary>任务栏很挤时面板能缩到的最小长度（逻辑像素）。</summary>
    private const double MinPanelWidth = 210;

    /// <summary>紧凑形态（只有助手按钮）标记，由 <see cref="ApplyCompactMode"/> 维护。</summary>
    private bool _compact;

    /// <summary>
    /// 浮层（通知卡 / 助手卡片 / 右键菜单）该用深色还是浅色。
    ///
    /// 由设置里的「通知卡样式」决定：固定深色（默认）/ 固定浅色 / 跟随系统。
    /// 默认不走"跟随系统"是因为浅色主题下的白卡片压在照片壁纸上很刺眼，
    /// 而深色卡在任何底色上都读得清 —— 想要 Win11 那种浅色通知就切成浅色。
    /// </summary>
    private bool SurfacesDark => _settings.Agents.Theme switch
    {
        NotificationTheme.Dark => true,
        NotificationTheme.Light => false,
        _ => _settings.FollowSystemTheme ? ThemeHelper.AppIsDark : !_palette.IsLight,
    };

    /// <summary>按亮度判断这个颜色算浅色还是深色（阈值取中段，避免灰底来回跳）。</summary>
    private static bool IsLightColor(System.Windows.Media.Color color)
        => (0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B) / 255.0 > 0.55;

    /// <summary>
    /// 系统主题变了（用户在设置里切深色/浅色、或换主题包）时重算整套配色。
    ///
    /// 之前只在启动和改设置时算一次，所以用户切到浅色后：面板仍铺深色、
    /// 文字仍是白字、助手图标那块白色方片在浅色任务栏上几乎看不见。
    /// </summary>
    private void OnUserPreferenceChanged(object sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
    {
        if (e.Category is not (Microsoft.Win32.UserPreferenceCategory.General
            or Microsoft.Win32.UserPreferenceCategory.Color))
        {
            return;
        }

        Dispatcher.BeginInvoke(new Action(() =>
        {
            Log.Info($"系统主题变化（{e.Category}）：重新应用配色");
            ApplySettings(_settings, reposition: false);
            RebuildAgentIcon();
        }));
    }

    /// <summary>按钮里的助手图标颜色取自调色板，换主题要重画一遍。</summary>
    private void RebuildAgentIcon()
    {
        if (_agentButton.Content is not Grid grid)
        {
            return;
        }

        var index = grid.Children.IndexOf(_agentIcon);
        if (index < 0)
        {
            return;
        }

        // 图标固定白方片 + 蓝环，不随主题换色（换了反而不像同一个应用了）。
        var replacement = AgentGlyph.CreateBrand(21);
        grid.Children.RemoveAt(index);
        grid.Children.Insert(index, replacement);
        _agentIcon = replacement;
    }

    /// <summary>应用设置。</summary>
    public void ApplySettings(AppSettings settings, bool reposition = true)
    {
        _settings = settings;

        // 面板配色跟「任务栏实际长什么样」走，而不是只信注册表：
        // 任务栏是用户面前真正的地面，注册表只是启动前还没采样时的提示。
        // 采样够新就用亮度判断，太旧（或没采过）才退回系统主题。
        var light = settings.FollowSystemTheme
            && (TaskbarSurface.AgeMilliseconds < 60_000
                ? IsLightColor(TaskbarSurface.Current)
                : ThemeHelper.CurrentTheme == SystemTheme.Light);
        _palette = light ? PanelPalette.Light : PanelPalette.Dark;
        _palette = WithAccent(_palette, ResolveAccent(settings, _snapshot));

        ApplySurface();
        _title.Foreground = new SolidColorBrush(_palette.Text);
        _artist.Foreground = new SolidColorBrush(_palette.MutedText);
        _time.Foreground = new SolidColorBrush(_palette.MutedText);
        _progressFill.Fill = new SolidColorBrush(_palette.Accent);
        _progressThumb.Fill = new SolidColorBrush(_palette.Accent);
        _progressThumb.Stroke = new SolidColorBrush(_palette.IsLight ? Colors.White : Color.FromRgb(0x14, 0x18, 0x20));
        _progressThumb.StrokeThickness = 1;
        _progressTrack.Fill = new SolidColorBrush(WithAlpha(_palette.MutedText, 0x22));

        // 播放键/上一首/下一首的图标是 TextBlock，颜色在创建时就定死了，
        // 换主题必须重画一遍，否则浅色任务栏上会剩三个白字按钮。
        _prevButton.Content = MakeIcon(Glyphs.Previous, 20);
        _playButton.Content = MakeIcon(_snapshot.IsPlaying ? Glyphs.Pause : Glyphs.Play, 21);
        _nextButton.Content = MakeIcon(Glyphs.Next, 20);
        if (_iconLight != _palette.IsLight)
        {
            _iconLight = _palette.IsLight;
            RebuildAgentIcon();
        }
        _transport.Visibility = settings.ShowControls ? Visibility.Visible : Visibility.Collapsed;
        // 可见性交给 TickerOnTick 按「有没有播放进度」决定，这里不直接设 Visible，
        // 否则会跟 ticker 里的折叠逻辑打架，出现一条没有播放也在的灰线。
        _progressBar.Visibility = settings.ShowProgress && EffectiveDuration() > TimeSpan.Zero
            ? Visibility.Visible
            : Visibility.Collapsed;
        _time.Visibility = settings.ShowTime && settings.ShowProgress ? Visibility.Visible : Visibility.Collapsed;
        _coverBorder.Visibility = settings.ShowAlbumArt ? Visibility.Visible : Visibility.Collapsed;

        // 面板只占任务栏 86% 高度，内容必须整体缩进这个框里，否则封面/文字会被裁掉。
        var inner = Math.Max(12, ThicknessDip() - 4);
        var coverSize = Math.Max(14, Math.Round(Math.Min(inner, inner * 0.96)));
        _coverBorder.Width = coverSize;
        _coverBorder.Height = coverSize;

        // 封面与文字之间留一点呼吸：圆形封面的视觉边界比矩形内切得更靠里，
        // 原来右边距 0 时文字会像贴着圆边走。间距随面板厚度缩放。
        var coverGap = Math.Round(Math.Max(6, inner * 0.22));
        _coverBorder.Margin = new Thickness(0, 0, coverGap, 0);

        // 封面固定画成正圆：圆角取边长一半。
        // 圆形比圆角矩形在任务栏这种窄条里更「轻」，不会像贴着一个小方块，
        // 也和 Win11 任务栏上应用图标那种柔和轮廓更搭。
        _coverBorder.CornerRadius = new CornerRadius(coverSize / 2);
        ClipCoverToCircle(coverSize / 2);

        // 进度条要从封面右边缘开始，而不是横贯整个面板：
        // 横穿封面下方会让封面像是"浮在一条线上"，视觉上很乱。
        _progressInset = _content.Padding.Left + coverSize + coverGap;
        UpdateProgressInsets();

        // 两行文字（标题 + 歌手/歌词）合计要能塞进 inner 高度。
        var lineBudget = inner - 2;
        var titleSize = Math.Max(9, Math.Min(13, lineBudget * 0.44));
        var artistSize = Math.Max(8, Math.Min(11, lineBudget * 0.38));
        _title.FontSize = Math.Round(titleSize);
        _artist.FontSize = Math.Round(artistSize);

        // 任务栏右半段是托盘的固定地盘，永远碰不到；所以面板的右边距不该沿用左边距
        // （右边距大 → 内容被往左压、左边多出一截空白，看起来像"左边有个缺口"）。
        // 内容层的留白统一由 _content.Padding 控制，这里把旧的内边距清掉。
        _layout.Margin = new Thickness(0);
        _transport.Margin = new Thickness(0);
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

    private SettingsWindow? _settingsWindow;

    public void ShowSettingsWindow()
    {
        try
        {
            if (_settingsWindow is { IsVisible: true })
            {
                BringSettingsToFront();
                return;
            }

            _settingsWindow = new SettingsWindow(_store, _media);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            _settingsWindow.Show();
            BringSettingsToFront();
        }
        catch (Exception ex)
        {
            Log.Error($"打开设置窗口失败：{ex}");
            FluentDialog.Info("打开设置失败", ex.Message, this);
        }
    }

    /// <summary>
    /// 把设置窗口带到前台。
    ///
    /// 注意这里**只做一次普通激活**，不碰 z 序、不设 Topmost：
    /// 之前用 SetForegroundWindow + SetWindowPos(HWND_TOP) 强行提最前，
    /// 结果窗口会一直压在所有其它窗口上面，用户点别的窗口都点不动。
    /// 窗口该不该在前面，交给系统按正常规则处理。
    /// </summary>
    public void BringSettingsToFront()
    {
        if (_settingsWindow is not { IsVisible: true } window)
        {
            return;
        }

        window.Activate();
    }

    private bool _seeking;
    private double _seekRatio;

    /// <summary>
    /// 进度条按下：进入拖拽态。拖拽期间 ticker 不再覆盖填充宽度，
    /// 否则每 100ms 就会被真实播放位置刷回去，手指一动进度条就"抢"。
    /// </summary>
    private void OnProgressMouseDown(object sender, MouseButtonEventArgs e)
    {
        var duration = EffectiveDuration();
        if (duration <= TimeSpan.Zero)
        {
            return;
        }

        // 面板挂成任务栏子窗口 + NOACTIVATE，默认拿不到键盘/鼠标捕获后的激活态，
        // 这里必须显式 CaptureMouse，否则鼠标一移出 2px 高的进度条就丢了拖动。
        if (!_progressBar.CaptureMouse())
        {
            return;
        }

        _seeking = true;
        _seekRatio = RatioFromPoint(e.GetPosition(_progressBar).X);
        SetProgressVisual(_seekRatio);
        _time.Text = $"{FormatTime(TimeSpan.FromTicks((long)(duration.Ticks * _seekRatio)))}/{FormatTime(duration)}";
        e.Handled = true;
    }

    private void OnProgressMouseMove(object sender, MouseEventArgs e)
    {
        if (!_seeking)
        {
            return;
        }

        _seekRatio = RatioFromPoint(e.GetPosition(_progressBar).X);
        SetProgressVisual(_seekRatio);
        var duration = EffectiveDuration();
        _time.Text = $"{FormatTime(TimeSpan.FromTicks((long)(duration.Ticks * _seekRatio)))}/{FormatTime(duration)}";
        e.Handled = true;
    }

    private void OnProgressMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_seeking)
        {
            return;
        }

        _seeking = false;
        _progressBar.ReleaseMouseCapture();
        e.Handled = true;

        var duration = EffectiveDuration();
        var target = TimeSpan.FromTicks((long)(duration.Ticks * _seekRatio));

        // 拖完立刻把本地时钟挪到目标位置，否则下一拍会从旧位置继续算，
        // 把手会先弹回去再跳过来。
        _clockPosition = target;
        _clockStamp = DateTimeOffset.Now;
        if (_clockDuration <= TimeSpan.Zero)
        {
            _clockDuration = duration;
        }

        Log.Info($"拖动进度条 → {FormatTime(target)}");
        _ = ExecuteAsync(() => _media.SeekAsync(target));
    }

    private double RatioFromPoint(double x)
    {
        var width = _progressBar.ActualWidth;
        if (width <= 0)
        {
            return 0;
        }

        return Math.Clamp(x / width, 0, 1);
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
            _currentLyrics = null;
            _lyricTrackKey = null;
            RequestLyrics();
        }

        // 先对齐本地时钟，再刷新界面 —— 进度条和歌词都读这条时间线。
        SyncClock();
        ApplySnapshotToUi();
        ApplyCompactMode(ShouldCompact());
        SetVisible(ShouldShow());
        TickerOnTick();
    }

    /// <summary>
    /// 去要一份歌词：换歌时才发起，抓取在后台线程，回来后在 UI 线程挂上。
    /// 「面板里显示歌词」的场合不弹短信封；「面板下方显示」才让歌词短信封出现。
    /// </summary>
    private void RequestLyrics()
    {
        if (_settings.LyricSource == LyricSource.Off || !_snapshot.HasTrack)
        {
            return;
        }

        var request = new LyricRequest(
            _snapshot.Title,
            _snapshot.Artist,
            _snapshot.Album,
            _snapshot.Duration,
            _settings.LyricSource,
            _settings.LyricLocalDirectory);

        var trackKey = _snapshot.TrackKey;
        _ = Task.Run(async () =>
        {
            var document = await _lyrics.GetAsync(request, CancellationToken.None).ConfigureAwait(false);
            await Dispatcher.BeginInvoke(() =>
            {
                // 期间可能又换歌了，迟到的那份直接丢掉。
                if (!string.Equals(trackKey, _snapshot.TrackKey, StringComparison.Ordinal))
                {
                    return;
                }

                _currentLyrics = document;
                _lyricTrackKey = trackKey;
                _lastLyricText = null;
                UpdateLyricNow();
            });
        });
    }

    /// <summary>定位当前该显示的那一行歌词。</summary>
    /// <summary>
    /// 把本地时钟对齐到 SMTC 的快照。
    ///
    /// 只在「位置可信」时校准：换了歌、拿到非零时长、或者拿到一个没有往回跳的位置。
    /// 网易云那种一直报 0 的播放器，就靠墙上时间自己往前走 —— 宁可略有漂移，
    /// 也好过每 200ms 被重置回 0:00（那就是歌词乱跳、进度条干脆消失的原因）。
    /// </summary>
    private void SyncClock()
    {
        var now = DateTimeOffset.Now;
        var snapshot = _snapshot;

        if (!string.Equals(snapshot.TrackKey, _clockKey, StringComparison.Ordinal))
        {
            _clockKey = snapshot.TrackKey;
            _clockPosition = TimeSpan.Zero;
            _clockDuration = TimeSpan.Zero;
            _clockStamp = now;
            _clockRunning = snapshot.IsPlaying;
            return;
        }

        if (snapshot.Duration > TimeSpan.Zero)
        {
            _clockDuration = snapshot.Duration;
        }

        var position = snapshot.Position;
        var trustworthy = position > TimeSpan.Zero
                          || (!snapshot.IsPlaying && snapshot.Duration > TimeSpan.Zero);

        if (trustworthy)
        {
            // 允许一点点回退（播放器 seek），但别被 0 点反复拽回去。
            var estimated = EffectivePosition(now);
            if (position >= estimated - TimeSpan.FromSeconds(3) || Math.Abs((position - estimated).TotalSeconds) < 3)
            {
                _clockPosition = position;
                _clockStamp = now;
            }
        }
        else if (snapshot.IsPlaying && !_clockRunning)
        {
            // 从暂停恢复播放：从当前位置继续走，不要从 0 重来。
            _clockStamp = now;
        }

        _clockRunning = snapshot.IsPlaying;
    }

    private TimeSpan EffectivePosition(DateTimeOffset now)
    {
        var position = _clockPosition;
        if (_clockRunning)
        {
            var elapsed = now - _clockStamp;
            if (elapsed > TimeSpan.Zero && elapsed < TimeSpan.FromHours(3))
            {
                position += elapsed;
            }
        }

        var duration = EffectiveDuration();
        if (duration > TimeSpan.Zero && position > duration)
        {
            position = duration;
        }

        return position < TimeSpan.Zero ? TimeSpan.Zero : position;
    }

    /// <summary>
    /// 时长：优先用播放器给的；它不给（网易云常见）就拿歌词最后一行往后推 12 秒兜底。
    /// 有个近似时长，进度条才画得出来。
    /// </summary>
    private TimeSpan EffectiveDuration()
    {
        if (_clockDuration > TimeSpan.Zero)
        {
            return _clockDuration;
        }

        var lines = _currentLyrics?.Lines;
        if (lines is { Count: > 0 })
        {
            return lines[^1].Timestamp + TimeSpan.FromSeconds(12);
        }

        return TimeSpan.Zero;
    }

    /// <summary>
    /// 进度条的左右边距：左端让出封面，右端让出一点边。
    /// 封面尺寸会随面板厚度变，所以这里不能写死。
    /// </summary>
    private void UpdateProgressInsets()
    {
        _progressBar.Margin = new Thickness(_progressInset, 0, 3, 3);
    }

    /// <summary>把进度条画到某个比例：填充宽度 + 把手位置，两者一起动。</summary>
    private void SetProgressVisual(double ratio)    {
        ratio = double.IsFinite(ratio) ? Math.Clamp(ratio, 0, 1) : 0;
        var width = _progressBar.ActualWidth > 0 ? _progressBar.ActualWidth : Math.Max(40, Width - 16);
        _progressFill.Width = Math.Max(0, width * ratio);

        // 把手中心对齐填充末端，两端各留半个圆的位置，免得被面板边缘切掉。
        // -3 是把圆点往下压到轨道中线上（圆点 8px、轨道 2px，两者中心差 3px）。
        var travel = Math.Max(0, width - _progressThumb.Width);
        _progressThumb.Margin = new Thickness(travel * ratio, 0, 0, -3);
    }

    private string CurrentLyricText()
    {
        if (_settings.LyricSource == LyricSource.Off || _currentLyrics is null || _currentLyrics.IsEmpty)
        {
            return string.Empty;
        }

        // 播放器暂停时 SMTC 的 position 会停在 0（网易云就是这样），
        // 这时若直接用 position 取词，歌词永远停在第一行之前 —— 所以暂停时锚到当前行的起点，
        // 让面板照样显示「此刻这首歌该唱到哪一句」。
        // 第一行之前（开场前的空档）也别让面板空着：直接给第一行。
        // position 走本地时钟：播放器不给位置时它也一直往前走，歌词才会一行行走。
        var position = EffectivePosition(DateTimeOffset.Now)
                       + TimeSpan.FromMilliseconds(_settings.LyricOffsetMilliseconds);
        if (!_snapshot.IsPlaying)
        {
            if (_pausedLyricIndex < 0)
            {
                _pausedLyricIndex = Math.Max(0, _currentLyrics.IndexAt(position));
            }

            position = _currentLyrics.Lines[_pausedLyricIndex].Timestamp;
        }
        else
        {
            _pausedLyricIndex = -1;
            if (_currentLyrics.IndexAt(position) < 0)
            {
                position = _currentLyrics.Lines[0].Timestamp;
            }
        }

        var text = _currentLyrics.TextAt(position);
        return string.IsNullOrWhiteSpace(text) ? _currentLyrics.Lines[0].Text : text;
    }

    /// <summary>每 200ms 跟着播放进度刷新歌词。</summary>
    private void UpdateLyricNow()
    {
        var text = CurrentLyricText();

        if (string.Equals(text, _lastLyricText, StringComparison.Ordinal))
        {
            return;
        }

        // 日志里打印的是本地时钟的位置，不是 SMTC 的原始值 ——
        // 播放器常年报 0 的时候，只有这个数字能看出"歌词到底跟到哪了"。
        Log.Debug($"歌词行：pos={EffectivePosition(DateTimeOffset.Now)} text='{text}' hasDoc={_currentLyrics is not null} lines={_currentLyrics?.Lines.Count} dur={EffectiveDuration()} playing={_snapshot.IsPlaying}");

        if (_settings.LyricPlacement == LyricPlacement.InPanel)
        {
            // 面板里空间只够两行：有歌词时顶掉「歌手」，没歌词就还原歌手。
            _lastLyricText = text;
            _artist.Text = string.IsNullOrWhiteSpace(text)
                ? (_snapshot.HasTrack
                    ? (string.IsNullOrWhiteSpace(_snapshot.Artist) ? _snapshot.SourceFriendlyName : _snapshot.Artist)
                    : (string.IsNullOrWhiteSpace(_snapshot.SourceAppId) ? "打开任意播放器开始播放" : _snapshot.SourceAppId))
                : text;
            _artist.Foreground = new SolidColorBrush(string.IsNullOrWhiteSpace(text) ? _palette.MutedText : _palette.Text);
            return;
        }

        // 面板下方单独弹一条歌词短信封：只在行号变化时才刷新，避免每 200ms 重画。
        if (string.IsNullOrWhiteSpace(text) || !ShouldShow())
        {
            if (_lyricFlyout is { IsVisible: true })
            {
                _lyricFlyout.Dismiss();
            }

            _lastLyricText = text;
            return;
        }

        if (string.Equals(text, _lastLyricText, StringComparison.Ordinal))
        {
            return;
        }

        _lastLyricText = text;
        ShowLyricFlyout(text);
    }

    private void ShowLyricFlyout(string text)
    {
        var dark = SurfacesDark;
        _lyricFlyout ??= new FlyoutWindow(dark);

        // 播放没动时一直有歌词，但窗口不能每 200ms 重建；
        // 同一句话就只更新正文，换了行才重画。
        if (string.Equals(text, _lyricFlyoutText, StringComparison.Ordinal) && _lyricFlyout.IsVisible)
        {
            return;
        }

        _lyricFlyoutText = text;

        var card = new NotificationSurface();
        card.ApplyWindowsStyle(dark);
        card.Child = new StackPanel
        {
            Children =
            {
                NotificationSurface.BuildHeader(
                    string.IsNullOrWhiteSpace(_snapshot.SourceFriendlyName) ? "TaskbarPulse" : _snapshot.SourceFriendlyName,
                    null,
                    dark,
                    "\u266A"),
                new TextBlock
                {
                    Text = text,
                    FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
                    FontSize = Math.Max(13, _settings.LyricFontSize + 2),
                    FontWeight = FontWeights.SemiBold,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = new SolidColorBrush(NotificationSurface.TextColor(dark)),
                },
            },
        };

        Log.Info($"歌词短信封：{text}");
        _lyricFlyout.ShowCard(card);
        _lyricFlyout.PlaceNear(
            _taskbar.ToPanelDockRect(
                (int)Math.Round(_settings.PanelWidth * WindowNative.GetDpiScale(_windowHandle)),
                (int)Math.Max(12, Math.Round(_taskbar.Thickness * _settings.ThicknessRatio)),
                0,
                0),
            _taskbar.Edge);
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
            var accentBrush = new SolidColorBrush(accent);
            _progressFill.Fill = accentBrush;
            // 把手必须和填充同色，否则进度条是一截红一截蓝，看着像两个控件。
            _progressThumb.Fill = accentBrush;
        }

        ApplySurface();
        _playButton.Content = MakeIcon(snapshot.IsPlaying ? Glyphs.Pause : Glyphs.Play, 21);
        _playButton.IsEnabled = snapshot.CanPlayPause;
        _nextButton.IsEnabled = snapshot.CanNext;
        _prevButton.IsEnabled = snapshot.CanPrevious;

        UpdateTitleClip();
        TickerOnTick();
    }

    /// <summary>
    /// 把面板提到 z 序最前（仅 AppBar 模式）。
    ///
    /// Overlay 模式下面板已经挂成任务栏的**子窗口**（见 TaskbarChildHost），
    /// 层次由 explorer 的窗口管理器负责；再调 TOPMOST 反而会把窗口从任务栏里摘出来，
    /// 所以这里只对 AppBar 模式生效。
    /// </summary>
    private void EnsureOnTop()
    {
        if (_windowHandle == nint.Zero || !IsVisible || !ShouldShow())
        {
            return;
        }

        if (_settings.DockMode != DockMode.AppBar)
        {
            return;
        }

        var now = Environment.TickCount64;
        if (now - _zTopAt < 400)
        {
            return;
        }

        _zTopAt = now;
        NativeMethods.SetWindowPos(
            _windowHandle,
            NativeMethods.HWND_TOPMOST,
            0,
            0,
            0,
            0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE |
            NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);
    }

    private void TickerOnTick()
    {
        // 拖拽中不要覆盖用户手里的进度：松手后 PollAsync 会用真实位置校正回来。
        if (_seeking)
        {
            return;
        }

        var now = DateTimeOffset.Now;
        var duration = EffectiveDuration();
        var hasProgress = duration > TimeSpan.Zero;
        if (hasProgress && _settings.ShowProgress)
        {
            var position = EffectivePosition(now);
            var progress = duration > TimeSpan.Zero
                ? Math.Clamp(position.TotalMilliseconds / duration.TotalMilliseconds, 0, 1)
                : 0;
            SetProgressVisual(progress);
            if (_settings.ShowTime)
            {
                _time.Text = $"{FormatTime(position)}/{FormatTime(duration)}";
            }

            if (_progressBar.Visibility != Visibility.Visible)
            {
                _progressBar.Visibility = Visibility.Visible;
            }
        }
        else
        {
            SetProgressVisual(0);
            _time.Text = string.Empty;

            // 没有进度就把整条进度线藏起来：留着空轨道会变成一条横贯面板的灰线。
            if (_progressBar.Visibility != Visibility.Collapsed)
            {
                _progressBar.Visibility = Visibility.Collapsed;
            }
        }

        // 歌词跟着播放进度走。没有歌词 / 关掉歌词时这里什么也不做。
        UpdateLyricNow();

        // 任务栏底色会自己变：切深浅主题、换壁纸（半透明任务栏）、开颜色滤镜。
        // 光在启动/改设置时采一次不够 —— 那样切完主题面板会一直停在旧色上，
        // 变成任务栏上的一块"补丁"。这里最多每 3 秒重采一次（一次截屏，代价很小）。
        if (TaskbarSurface.AgeMilliseconds > 3000)
        {
            ApplySurface();
            // 顺手把面板顶回兄弟窗口的最上层：explorer 换主题/换壁纸时会重建
            // `Windows.UI.Composition.DesktopWindowContentBridge` 这个子窗口，
            // 新建出来的那一层会盖在我们头上 —— 面板还在、可见、颜色也对，
            // 但屏幕上什么都没有，和"根本没挂上去"一模一样。
            EnsurePanelTop();
        }
    }

    /// <summary>在任务栏客户区里把自己提到同层最上面（只对 WS_CHILD 有效）。</summary>
    private void EnsurePanelTop()
    {
        if (_windowHandle == nint.Zero || !NativeMethods.IsWindow(_windowHandle))
        {
            return;
        }

        NativeMethods.SetWindowPos(
            _windowHandle,
            nint.Zero, // HWND_TOP
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);

        // 任务栏重绘时会把我们这块像素直接抹掉，而 WPF 并不知道自己的画面被清了
        // （它只在属性变化时重绘）。不主动作废一次视觉，面板就会一直是一块空白，
        // 元素其实都在、日志也一切正常 —— 这是最难查的那类"看起来没在运行"。
        InvalidateVisual();
        _barBackground.InvalidateVisual();
    }

    private static string FormatTime(TimeSpan value) =>
        value.TotalHours >= 1 ? $"{(int)value.TotalHours}:{value.Minutes:00}:{value.Seconds:00}" : $"{value.Minutes}:{value.Seconds:00}";

    private bool ShouldShow() => _settings.Enabled && (!_settings.HideWhenNoMedia || _snapshot.HasTrack || _settings.Agents.Enabled);

    /// <summary>
    /// 没有音乐时要收成「只剩助手按钮」的紧凑形态。
    ///
    /// 为什么不再整个藏起来：面板是用户点开完成通知、回到对话的唯一入口，
    /// 藏掉它等于把通知入口一起关掉 —— 而通知恰恰是在「没在听歌」的时候最需要。
    /// 所以「没播放内容时隐藏」的语义收窄为「只保留助手按钮」。
    /// </summary>
    private bool ShouldCompact()
    {
        if (!_settings.Enabled)
        {
            return false;
        }

        if (_snapshot.HasTrack)
        {
            return false;
        }

        // 用户关掉了「没有播放内容时隐藏」，就保持完整面板（空状态也照着显示）。
        return _settings.HideWhenNoMedia;
    }

    /// <summary>切换紧凑形态：只留助手按钮，其余零件全部折叠，面板长度跟着缩到最小。</summary>
    private void ApplyCompactMode(bool compact)
    {
        if (_compact == compact)
        {
            return;
        }

        _compact = compact;

        var mediaVisibility = compact ? Visibility.Collapsed : Visibility.Visible;
        _coverBorder.Visibility = mediaVisibility;
        _titleCanvas.Visibility = mediaVisibility;

        // 播放三键也必须一起收掉 —— 只藏封面和文字的话，
        // 面板会缩到 34px 却把"上一首"露在外面，看起来像坏掉的按钮。
        _prevButton.Visibility = mediaVisibility;
        _playButton.Visibility = mediaVisibility;
        _nextButton.Visibility = mediaVisibility;

        if (compact)
        {
            _progressBar.Visibility = Visibility.Collapsed;
        }

        // 紧凑时左边距可以更小：只剩一个图标，多余的留白会让它看起来浮在中间。
        _content.Padding = compact ? new Thickness(6, 2, 6, 2) : new Thickness(7, 2, 6, 2);
        _progressInset = compact ? 6 : _content.Padding.Left + _coverBorder.Width + _coverBorder.Margin.Right;
        UpdateProgressInsets();

        Log.Info(compact ? "没有播放内容，面板收成仅助手按钮" : "有播放内容，面板展开为完整形态");
        Reposition();
    }

    /// <summary>紧凑形态下面板的长度（逻辑像素）：一个助手按钮 + 两侧内边距。</summary>
    /// <summary>
    /// 紧凑形态（只剩助手按钮）时面板的长度。
    /// 34 → 40：按钮从 20 放大到 26，左右各 6 的留白 + 一圈余量，
    /// 否则按钮右半边会被面板自身裁掉（截图里像半个图标）。
    /// </summary>
    private const double CompactPanelWidth = 40;

    private void SetVisible(bool visible)
    {
        if (visible)
        {
            if (!IsVisible)
            {
                Show();
            }

            // 子窗口模式下 window.Hide() 会把窗口从任务栏的合成里摘掉，
            // 再 Show() 时不重新挂回父窗口就会跑到屏幕左上角去。
            if (_settings.DockMode == DockMode.Overlay)
            {
                TaskbarChildHost.Attach(_windowHandle, _taskbar.TaskbarHandle);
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

        // 面板是钉在任务栏上的，不支持拖动；之前这里调了 DragMove()，
        // 一旦鼠标松开前被打断（点了按钮、切了前台）就抛 InvalidOperationException，
        // 走 UI 线程兜底后整个窗口停止渲染 —— 表现为「面板变成一块空白条」。
        e.Handled = false;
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

    private void ShowContextMenu()
    {
        // Win11 风格浮层菜单：自绘圆角卡片，避免 WPF 默认 ContextMenu 的 Win10 老外观。
        var dark = SurfacesDark;
        var flyout = new MenuFlyout(dark, onClosed: () => _menuFlyout = null);
        var rect = _taskbar.ToPanelDockRect(
            (int)Math.Round(_settings.PanelWidth * WindowNative.GetDpiScale(_windowHandle)),
            Math.Max(12, (int)Math.Round(_taskbar.Thickness * _settings.ThicknessRatio)),
            0, 0);

        flyout
            .Item("\uE8A7", IsVisible ? "隐藏面板" : "显示面板", ToggleVisibility)
            .Item("\uE713", "设置…", ShowSettingsWindow)
            .Separator()
            .Item("\uE72C", "立即重新停靠", () => RefreshTaskbar())
            .Item("\uE8B7", "打开数据目录", OpenDataDirectory)
            .Item("\uE74D", "清空 AI 通知", ClearAgentNotices)
            .Separator()
            .Item("\uE7E8", "退出 TaskbarPulse", () => Application.Current.Shutdown());

        // 贴着面板下沿弹出；任务栏在底部时往上翻。
        var anchorBottom = rect.Bottom / WindowNative.GetDpiScale(_windowHandle);
        var anchorTop = rect.Top / WindowNative.GetDpiScale(_windowHandle);
        var anchorRight = rect.Right / WindowNative.GetDpiScale(_windowHandle);
        var screen = SystemParameters.WorkArea;
        flyout.ShowAt(
            Math.Min(anchorRight + 6, screen.Right - 240),
            _taskbar.Edge == TaskbarEdge.Bottom ? Math.Max(screen.Top + 6, anchorTop - 240) : anchorBottom + 6);
        _menuFlyout = flyout;
    }

    private void OpenDataDirectory()
    {
        try
        {
            var dir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "TaskbarPulse");
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn($"打开数据目录失败：{ex.Message}");
        }
    }

    private void SetHover(bool hover)
    {
        if (_hoverActive == hover)
        {
            return;
        }

        _hoverActive = hover;

        // 悬停不再靠描边（那是"窗口"的语汇），而是把底色整体提亮一档，
        // 像任务栏图标被鼠标扫到时那种微妙变化。
        AnimateSurfaceBrightness(hover);
    }

    private void AnimateSurfaceBrightness(bool hover)
    {
        // 底色现在是纯平铺实色，悬停时整条提亮一档即可（不再做渐变动画，
        // 渐变在 DWM 合成下会被叠成一坨雾）。
        var baseColor = TaskbarSurface.Current;
        _barBackground.Background = new SolidColorBrush(
            Blend(baseColor, Colors.White, hover ? 0.06 : 0.0));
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
        var taskbarColor = TaskbarSurface.Sample(out var age, _windowHandle);
        // 采样是每次调用都真截屏，所以只要颜色变了就接受；另外超过 2 秒也强制刷一遍，
        // 否则「任务栏从深色切成浅色、但恰好落在同一个色值上」这种边缘情况会卡住。
        if (age > 2000 || _surfaceColor != taskbarColor)
        {
            _surfaceColor = taskbarColor;
            TaskbarSurface.AcceptSample(taskbarColor, IsLightColor(taskbarColor));
        }

        var baseColor = TaskbarSurface.Current;
        var solid = _settings.DockMode == DockMode.AppBar;

        // 采样出来的深浅和当前调色板不一致时重算整套配色。
        // 典型场景：用户切主题 —— 系统主题变化事件比任务栏真正重绘早一步，
        // 那一刻读到的还是旧底色，于是面板换了浅色底却仍是白字（浅底白字等于看不见）。
        // 等下一轮采样看到真正的浅色底，再回头把调色板补齐。
        if (_settings.FollowSystemTheme && !_paletteSyncing
            && IsLightColor(baseColor) != _palette.IsLight)
        {
            _paletteSyncing = true;
            try
            {
                Log.Debug($"面板底色与调色板不一致，重算配色（底色={baseColor}）");
                ApplySettings(_settings, reposition: false);
            }
            finally
            {
                _paletteSyncing = false;
            }

            return;
        }

        var backdrop = TaskbarSurface.BuildBackdrop(baseColor, solid, _settings.PanelWidth);
        Log.Debug($"面板底色：采样={baseColor} 实测={taskbarColor} 调色板={(IsLightColor(baseColor) ? "浅" : "深")}");

        // 悬停时整块提亮 6%：这个值必须很小，否则面板会从任务栏里"浮"出来。
        if (_hoverActive)
        {
            backdrop = new SolidColorBrush(Blend(baseColor, Colors.White, 0.06));
        }

        if (backdrop is not null)
        {
            _barBackground.Background = backdrop;
        }

        // 横向任务栏时面板必须**铺满整条高度、直角**：任务栏本身就是这么一条通栏，
        // 面板一旦圆角，边角就会露出下面的壁纸，立刻变成"贴上去的小卡片"。
        // 竖向任务栏从屏幕边缘往中间长，右端给个小圆角反而更自然。
        _barBackground.CornerRadius = _taskbar.IsVertical && !solid
            ? new CornerRadius(0, 8, 8, 0)
            : new CornerRadius(0);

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
        // 只换强调色，其余（深浅、文字、悬停）沿用调用方已经定好的那套。
        // 以前这里又用 `TaskbarSurface.Ink` 重新判一次深浅，而 Ink 在启动初期还是
        // 默认的浅色值 —— 结果浅色任务栏上拿到「浅色面板 + 白色文字」，
        // 歌名直接看不见。深浅判定只该有一个入口。
        return new PanelPalette
        {
            IsLight = source.IsLight,
            Accent = accent,
            Text = source.Text,
            MutedText = source.MutedText,
            Hover = source.Hover,
            Pressed = source.Pressed,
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

    /// <summary>
    /// Win11 媒体控件样式的图标按钮：Fluent Icons 字形 + 圆形悬停底。
    /// 原来是「⏮ ▶ ⏭ ♡」这些 Unicode 符号，在 1.25 缩放下边缘发毛、粗细也不一致。
    /// </summary>
    private Button CreateIconButton(string glyph, double size)
    {
        var button = new Button
        {
            Width = size,
            Height = size,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Focusable = false,
            Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center,
            Template = BuildCircularButtonTemplate(),
            Content = MakeIcon(glyph, size),
        };
        return button;
    }

    /// <summary>
    /// 生成一个图标 TextBlock。尺寸不变时直接复用，避免每帧换 Content 引发重新布局。
    ///
    /// 颜色取自当前调色板（不再是写死的深色主题白字）：浅色任务栏上必须换深色字，
    /// 否则播放键是白底白字，等于没有按钮。
    /// </summary>
    private TextBlock MakeIcon(string glyph, double size) => new()
    {
        Text = glyph,
        FontFamily = Fluent.IconFont,
        FontSize = Math.Round(size * 0.58),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Foreground = new SolidColorBrush(_palette.Text),
    };

    /// <summary>圆形悬停底（Win11 播放器、音量滑块的按钮都是这个手感）。</summary>
    private static ControlTemplate BuildCircularButtonTemplate()
    {
        var border = new FrameworkElementFactory(typeof(Border), "Background");
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(100));
        border.SetValue(Border.BackgroundProperty, Brushes.Transparent);

        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);

        var template = new ControlTemplate(typeof(Button)) { VisualTree = border };

        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty,
            Fluent.Brush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF)), "Background"));
        template.Triggers.Add(hover);

        var pressed = new Trigger { Property = ButtonBase.IsPressedProperty, Value = true };
        pressed.Setters.Add(new Setter(Border.BackgroundProperty,
            Fluent.Brush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)), "Background"));
        template.Triggers.Add(pressed);

        var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.4));
        template.Triggers.Add(disabled);

        return template;
    }
}

