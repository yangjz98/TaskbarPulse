using System.IO;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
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
    private readonly Grid _panelGrid;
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
    private readonly TaskbarWatcher _taskbarWatcher;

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

        _transport = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _transport.Children.Add(_prevButton);
        _transport.Children.Add(_playButton);
        _transport.Children.Add(_nextButton);
        _transport.Children.Add(_likeButton);

        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        textStack.Children.Add(_title);
        textStack.Children.Add(_artist);
        _titleCanvas.Children.Add(textStack);
        _titleCanvas.SizeChanged += (_, _) => UpdateTitleClip();

        _layout = new Grid { Margin = new Thickness(8, 0, 8, 0) };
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

        _barBackground = new Border
        {
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(1),
        };

        // 叠加层：面板浮在任务栏之上，必须自带底和投影，才不会被上层窗口内容透出来。
        _panelGrid = new Grid
        {
            Children =
            {
                _barBackground,
                _layout,
                _progressBar,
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
        _ = PollAsync();
    }

    protected override void OnClosed(EventArgs e)
    {
        StopTimers();
        _taskbarWatcher.Dispose();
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
        // 面板主体永远是横向排版的；竖向任务栏时靠 LayoutTransform 旋转 90°，
        // 所以"沿任务栏方向"的长度就是面板的逻辑宽度。
        var alongPx = (int)Math.Round(_settings.PanelWidth * ratio);
        var desired = _taskbar.ToPanelDockRect(alongPx, crossAxisPx);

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
        // 悬停时把描边提亮一点，盖在任务栏上也能看出"这里可以点"。
        _barBackground.BorderBrush = new SolidColorBrush(hover ? WithAlpha(_palette.Text, 0x55) : _palette.Stroke);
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

    /// <summary>把当前配色与封面背景刷到面板底上。</summary>
    private void ApplySurface()
    {
        _barBackground.Background = CreateBackgroundBrush(_palette, _snapshot);
        _barBackground.BorderBrush = new SolidColorBrush(_palette.Stroke);
        _barBackground.BorderThickness = new Thickness(1);
        _barBackground.CornerRadius = new CornerRadius(7);

        if (_settings.DockMode == DockMode.AppBar)
        {
            // AppBar 模式下窗口独占空间，不需要投影。
            _panelGrid.Effect = null;
        }
        else
        {
            // 叠加模式：给一点外阴影，面板与任务栏内容之间才有层次。
            _panelGrid.Effect = new DropShadowEffect
            {
                BlurRadius = 10,
                ShadowDepth = 2,
                Direction = 270,
                Opacity = 0.45,
                Color = Colors.Black,
            };
        }
    }

    private Brush CreateBackgroundBrush(PanelPalette palette, MediaSnapshot snapshot)
    {
        // 叠靠/悬浮模式下面板压在别的窗口之上，必须不透明，否则文字会和窗口内容糊在一起。
        var opaque = _settings.DockMode != DockMode.AppBar;
        var top = opaque ? WithAlpha(palette.Background, 0xFF) : palette.Background;
        var bottom = opaque ? WithAlpha(palette.BackgroundEnd, 0xFF) : palette.BackgroundEnd;

        var artworkBrush = _settings.UseArtworkBackground
            ? BuildArtworkBrush(snapshot, opaque)
            : null;

        if (artworkBrush is not null)
        {
            if (!opaque)
            {
                return artworkBrush;
            }

            // 不透明模式下：毛玻璃封面垫底，再叠一层实色渐变，保持可读性。
            var overlaid = new DrawingBrush
            {
                Stretch = Stretch.None,
                AlignmentX = AlignmentX.Left,
                AlignmentY = AlignmentY.Top,
                Viewport = new Rect(0, 0, 1, 1),
                ViewportUnits = BrushMappingMode.RelativeToBoundingBox,
                TileMode = TileMode.None,
            };

            var group = new DrawingGroup();
            group.Children.Add(new GeometryDrawing(artworkBrush, null, new RectangleGeometry(new Rect(0, 0, 1, 1))));
            group.Children.Add(new GeometryDrawing(
                new LinearGradientBrush(top, bottom, 45),
                null,
                new RectangleGeometry(new Rect(0, 0, 1, 1))));
            overlaid.Drawing = group;
            return overlaid;
        }

        return new LinearGradientBrush(top, bottom, 45);
    }

    private Brush? BuildArtworkBrush(MediaSnapshot snapshot, bool opaque)
    {
        var image = ArtworkCache.BlurredBackground(snapshot.Artwork, snapshot.ArtworkKey, 64, 64);
        if (image is null)
        {
            return null;
        }

        var brush = new ImageBrush(image)
        {
            Stretch = Stretch.UniformToFill,
            Opacity = opaque ? 0.32 : 0.55,
        };
        return brush;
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

    private static PanelPalette WithAccent(PanelPalette source, Color accent) => new()
    {
        Background = source.Background,
        BackgroundEnd = source.BackgroundEnd,
        Accent = accent,
        Text = source.Text,
        MutedText = source.MutedText,
        Hover = source.Hover,
        Stroke = source.Stroke,
    };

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
