using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Navigation;
using System.Windows.Shapes;
using IOPath = System.IO.Path;
using System.Windows.Media;
using System.Windows.Media.Effects;
using TaskbarPulse.Media;
using TaskbarPulse.Agents;
using TaskbarPulse.Settings;
using TaskbarPulse.Widgets;

namespace TaskbarPulse;

/// <summary>
/// 设置窗口：整窗按 Win11「设置」应用的样子重排 —— 左侧导航 + 右侧分组卡片，
/// 每个卡片是圆角实色块（#2B2B2B），开关用 Windows 自己的 ToggleSwitch 外观。
///
/// 仍然是纯代码构建（不引 XAML），理由见 README 的「为什么不用 XAML」。
/// </summary>
public sealed class SettingsWindow : Window
{
    private readonly SettingsStore _store;
    private readonly IMediaService _media;
    private readonly AppSettings _draft;
    private readonly StackPanel _content;
    private readonly StackPanel _nav;
    private ScrollViewer? _bodyScroll;
    private readonly (string Title, Func<UIElement> Build)[] _sections;

    /// <summary>本窗口是否使用深色（构造时按设置 + 系统主题决定一次）。</summary>
    private readonly bool _dark;

    // Win11 设置应用的用色，深浅两套。
    //
    // 原先这九个颜色是 `private static readonly`，等于把窗口钉死在深色上：
    // 用户在系统里选了浅色，设置窗口仍是黑的，跟系统和面板都不搭。
    // 改成实例字段后，构造时按主题填一次，所有构建方法（都是实例方法）直接读。
    private Color WindowColor;
    private Color CardColor;
    private Color CardHoverColor;
    private Color FieldColor;
    private Color StrokeColor;
    private Color MenuBgColor;
    private Color TextColor;
    private Color SubTextColor;
    private Color AccentColor;

    private static readonly FontFamily UiFont = new("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");

    /// <summary>
    /// 导航图标字体。原来是 Segoe UI Symbol —— 它里面根本没有 Win11 那套界面图标，
    /// 码位匹配不上就全画成空心方框（用户截图里的「口 外观」「口 歌词」）。
    /// Segoe Fluent Icons 才是系统自带的图标字体。
    /// </summary>
    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets, Segoe UI");

    public SettingsWindow(SettingsStore store, IMediaService media)
    {
        _store = store;
        _media = media;
        _draft = store.Current.Clone();

        // 主题：跟随系统就用系统的「默认应用模式」；用户关掉跟随就退回深色（旧外观）。
        _dark = _draft.Agents.Theme switch
        {
            NotificationTheme.Dark => true,
            NotificationTheme.Light => false,
            _ => ThemeHelper.AppIsDark,
        };
        ApplyTheme(_dark);
        // 标题栏也要跟着一起变，否则深色窗口顶一条白条。
        SourceInitialized += (_, _) =>
            WindowTheme.Apply(new System.Windows.Interop.WindowInteropHelper(this).Handle, _dark);

        _sections =
        [
            ("外观", BuildAppearance),
            ("位置与停靠", BuildPosition),
            ("歌词", BuildLyrics),
            ("AI 助手通知", BuildAgents),
            ("启动与其它", BuildStartup),
        ];

        Title = "TaskbarPulse 设置";
        Width = 900;
        Height = 720;
        MinWidth = 760;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        // 标题栏和任务栏上用同一个图标，别一个样。
        Icon = LoadWindowIcon();
        Background = new SolidColorBrush(WindowColor);
        Foreground = new SolidColorBrush(TextColor);
        FontFamily = UiFont;
        FontSize = 13;
        // 直接铺满内容区：不靠外层 Grid 的度量子项去撑（之前窗口量到 0 尺寸）。
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;

        _content = new StackPanel { Margin = new Thickness(24, 20, 28, 28) };
        _nav = new StackPanel { Width = 188, Margin = new Thickness(12, 20, 8, 12) };

        var icons = new[] { "\uE790", "\uE8A5", "\uE8C8", "\uE8D4", "\uE8BD", "\uE7E8" };
        for (var i = 0; i < _sections.Length; i++)
        {
            _nav.Children.Add(NavButton(icons[i], _sections[i].Title, i));
        }

        var body = new ScrollViewer
        {
            Content = _content,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            // 部分机器上 ScrollViewer 默认不接管滚轮（焦点在内部按钮时会被吞掉），这里显式允许。
            PanningMode = PanningMode.VerticalOnly,
            Focusable = false,
        };
        body.PreviewMouseWheel += OnBodyPreviewMouseWheel;
        _bodyScroll = body;

        var root = new Grid();
        // 窗口里只有 Star 行，Grid 会按可用高度撑满；这里不要写 MinHeight，否则内容区高度会溢出。
        root.Background = new SolidColorBrush(WindowColor);
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.VerticalAlignment = VerticalAlignment.Stretch;
        if (root.RowDefinitions.Count == 0)
        {
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        }
        Grid.SetRow(body, 0);

        var navHost = new Border { Child = _nav };
        Grid.SetColumn(navHost, 0);
        Grid.SetColumn(body, 1);
        root.Children.Add(navHost);
        root.Children.Add(body);

        var shell = new Border
        {
            Background = new SolidColorBrush(WindowColor),
            Child = new Grid(),
        };
        var shellGrid = (Grid)shell.Child;
        shellGrid.HorizontalAlignment = HorizontalAlignment.Stretch;
        shellGrid.VerticalAlignment = VerticalAlignment.Stretch;
        shellGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        shellGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(root, 0);
        shellGrid.Children.Add(root);

        var bar = BuildFooter();
        Grid.SetRow(bar, 1);
        shellGrid.Children.Add(bar);
        Content = shell;


        // 首次显示时把第一个分区填进去。Loaded 在某些环境下不会触发，所以在构造末尾也走一次。
        ShowSection(0);
        Loaded += (_, _) => ShowSection(0);
    }



    /// <summary>滚轮统一交给内容区的 ScrollViewer：内部按钮/开关先吃掉滚轮时也能滚。</summary>
    private void OnBodyPreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        if (_bodyScroll is null)
        {
            return;
        }

        _bodyScroll.ScrollToVerticalOffset(_bodyScroll.VerticalOffset - e.Delta / 3.0);
        e.Handled = true;
    }

    private Button NavButton(string glyph, string title, int index)
    {
        var button = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    new TextBlock
                    {
                        Text = glyph,
                        FontFamily = IconFont,
                        FontSize = 15,
                        Width = 26,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                    new TextBlock
                    {
                        Text = title,
                        FontSize = 13,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                },
            },
            Height = 38,
            Margin = new Thickness(0, 1, 0, 1),
            Padding = new Thickness(12, 0, 10, 0),
            HorizontalContentAlignment = HorizontalAlignment.Left,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Foreground = new SolidColorBrush(TextColor),
            Cursor = System.Windows.Input.Cursors.Hand,
        };

        // 选中指示：左侧 3px 圆角竖条 + 略亮的底色，和 Win11 导航一致。
        button.Template = BuildNavTemplate(button);
        button.Click += (_, _) => ShowSection(index);
        return button;
    }

    /// <summary>
    /// 按深浅主题填好整套用色。浅色取的是 Win11 设置应用的样子：
    /// 窗口底 #F3F3F3、卡片纯白、描边极淡，强调色用深一号的 #0067C0（浅底上蓝得更实）。
    /// </summary>
    private void ApplyTheme(bool dark)
    {
        if (dark)
        {
            WindowColor = Color.FromRgb(0x20, 0x20, 0x20);
            CardColor = Color.FromRgb(0x2B, 0x2B, 0x2B);
            CardHoverColor = Color.FromRgb(0x32, 0x32, 0x32);
            FieldColor = Color.FromRgb(0x32, 0x32, 0x32);
            StrokeColor = Color.FromRgb(0x3A, 0x3A, 0x3A);
            MenuBgColor = Color.FromRgb(0x2B, 0x2B, 0x2B);
            TextColor = Color.FromRgb(0xF3, 0xF3, 0xF3);
            SubTextColor = Color.FromRgb(0x9A, 0x9A, 0x9A);
            AccentColor = Color.FromRgb(0x4C, 0xC2, 0xFF);
        }
        else
        {
            WindowColor = Color.FromRgb(0xF3, 0xF3, 0xF3);
            CardColor = Color.FromRgb(0xFF, 0xFF, 0xFF);
            CardHoverColor = Color.FromRgb(0xF7, 0xF7, 0xF7);
            FieldColor = Color.FromRgb(0xFF, 0xFF, 0xFF);
            StrokeColor = Color.FromRgb(0xDF, 0xDF, 0xDF);
            MenuBgColor = Color.FromRgb(0xFA, 0xFA, 0xFA);
            TextColor = Color.FromRgb(0x1A, 0x1A, 0x1A);
            SubTextColor = Color.FromRgb(0x5D, 0x5D, 0x5D);
            AccentColor = Color.FromRgb(0x00, 0x67, 0xC0);
        }
    }

    private ControlTemplate BuildNavTemplate(Button owner)
    {
        var template = new ControlTemplate(typeof(Button));
        var frame = new FrameworkElementFactory(typeof(Border), "Frame");
        frame.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
        frame.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));

        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(FrameworkElement.MarginProperty, new Thickness(12, 0, 0, 0));
        content.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        frame.AppendChild(content);

        template.VisualTree = frame;

        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(CardHoverColor)));
        template.Triggers.Add(hover);

        owner.SetValue(Control.TemplateProperty, template);
        return template;
    }

    private void ShowSection(int index)
    {
        // 先记日志再动手：用来区分「没调用」和「调用了但画不出来」。
        Log.Info($"切换设置分区 #{index}（{_sections[index].Title}）");
        for (var i = 0; i < _nav.Children.Count; i++)
        {
            if (_nav.Children[i] is Button button)
            {
                var selected = i == index;
                button.Background = new SolidColorBrush(selected ? CardHoverColor : Colors.Transparent);
                button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }

        _content.Children.Clear();
        try
        {
            _content.Children.Add(_sections[index].Build());
        }
        catch (Exception ex)
        {
            Log.Error($"设置分区「{_sections[index].Title}」构建失败：{ex}");
            _content.Children.Add(new TextBlock
            {
                Text = $"这个分区没能加载：{ex.Message}",
                Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B)),
                TextWrapping = TextWrapping.Wrap,
            });
        }
    }

    private UIElement BuildAppearance()
    {
        var stack = new StackPanel();
        stack.Children.Add(PageTitle("外观", "面板长什么样。"));

        var list = new StackPanel();
        list.Children.Add(Toggle("显示面板", "关掉后整个面板隐藏，可随时从托盘图标恢复", _draft.Enabled, v => _draft.Enabled = v));
        list.Children.Add(Separator());
        list.Children.Add(Toggle("没有播放内容时隐藏", "没有正在播放或暂停的歌曲时收起面板", _draft.HideWhenNoMedia, v => _draft.HideWhenNoMedia = v));
        list.Children.Add(Separator());
        list.Children.Add(Toggle("显示封面", null, _draft.ShowAlbumArt, v => _draft.ShowAlbumArt = v));
        list.Children.Add(Separator());
        list.Children.Add(Toggle("显示进度条与时间", null, _draft.ShowProgress, v =>
        {
            _draft.ShowProgress = v;
            _draft.ShowTime = v;
        }));
        list.Children.Add(Separator());
        list.Children.Add(Toggle("显示播放控制", null, _draft.ShowControls, v => _draft.ShowControls = v));
        list.Children.Add(Separator());
        list.Children.Add(Toggle("长标题自动滚动", null, _draft.ScrollTitle, v => _draft.ScrollTitle = v));
        list.Children.Add(Separator());
        list.Children.Add(Toggle("强调色跟随封面主色", null, _draft.AccentFollowsArtwork, v => _draft.AccentFollowsArtwork = v));
        list.Children.Add(Separator());

        // 之前这里有「用封面做面板底纹」开关。功能已删除：垫了封面模糊图之后，
        // 面板底色会比任务栏暗一级，接缝一眼就能看见；现在面板只平铺任务栏本色，
        // 视觉上等于透明，任何颜色的任务栏都能自动适应。

        // 主题：两件事分开管 ——
        // ① 「跟随系统主题」只影响**面板文字**（面板底色永远采任务栏，采到浅色就用深字）；
        // ② 「界面样式」管设置窗口、通知卡、助手卡片、右键菜单这些浮层。
        // 之所以拆开：有人喜欢浅色系统配深色卡片（照片壁纸上更清楚），
        // 也有人就想全部跟系统一致。
        list.Children.Add(Toggle(
            "面板跟随系统主题",
            "系统切到浅色时面板文字自动变深；关掉则固定用浅色文字",
            _draft.FollowSystemTheme,
            v => _draft.FollowSystemTheme = v));
        list.Children.Add(Separator());

        list.Children.Add(ComboRow("界面样式",
            "设置窗口、通知卡、助手卡片和右键菜单的配色。面板底色不受影响，永远跟任务栏一致。",
            ["深色", "浅色", "跟随系统"],
            _draft.Agents.Theme switch
            {
                NotificationTheme.Dark => 0,
                NotificationTheme.Light => 1,
                _ => 2,
            },
            i => _draft.Agents.Theme = i switch
            {
                0 => NotificationTheme.Dark,
                1 => NotificationTheme.Light,
                _ => NotificationTheme.System,
            }));

        stack.Children.Add(Card(list));
        return stack;
    }

    private UIElement BuildPosition()
    {
        var stack = new StackPanel();
        stack.Children.Add(PageTitle("位置与停靠", "面板自动贴着任务栏两端长短摆放，任务栏换边时会跟着走。"));

        // 显示器选项：主屏永远排第一，其余按枚举顺序。拔掉副屏后索引会回落主屏，
        // 这样用户不会因为插拔显示器把面板弄丢在看不见的地方。
        var monitors = Monitors.All();
        var monitorLabels = monitors.Count > 0
            ? monitors.Select(m => m.Label).ToArray()
            : new[] { "主显示器" };

        var list = new StackPanel();
        list.Children.Add(ComboRow("面板所在屏幕",
            monitors.Count > 1 ? "多屏时可以把面板放到副屏的任务栏上" : "当前只检测到一块屏幕",
            monitorLabels,
            Math.Clamp(_draft.PanelMonitorIndex, 0, monitorLabels.Length - 1),
            i =>
            {
                _draft.PanelMonitor = MonitorChoice.Specific;
                _draft.PanelMonitorIndex = i;
            }));
        list.Children.Add(Separator());
        list.Children.Add(SliderRow("面板宽度", "像素", 180, 640, _draft.PanelWidth, v => _draft.PanelWidth = v));
        list.Children.Add(Separator());
        list.Children.Add(SliderRow("面板厚度", "占任务栏高度的比例", 0.5, 1.0, _draft.ThicknessRatio, v => _draft.ThicknessRatio = v));
        list.Children.Add(Separator());
        list.Children.Add(ComboRow("停靠方式", "浮层叠靠不会挤动桌面窗口；AppBar 会让桌面为面板让位", new[]
        {
            "浮层叠靠（推荐）",
            "AppBar 停靠",
        }, _draft.DockMode == DockMode.Overlay ? 0 : 1, i => _draft.DockMode = i == 0 ? DockMode.Overlay : DockMode.AppBar));
        stack.Children.Add(Card(list));

        stack.Children.Add(Note("面板会卡在任务栏图标区左边界：图标变多时自动缩短，绝不压住开始按钮和任务图标。"));
        return stack;
    }

    private UIElement BuildLyrics()
    {
        var stack = new StackPanel();
        stack.Children.Add(PageTitle("歌词", "自动模式会依次尝试：本地 .lrc → 网易云 / QQ 音乐 / 酷狗 / LRCLIB。"));

        var list = new StackPanel();
        list.Children.Add(ComboRow("歌词来源", null, new[] { "自动（本地优先，再联网）", "只用本地 .lrc", "关闭" },
            _draft.LyricSource switch
            {
                LyricSource.Auto => 0,
                LyricSource.Local => 1,
                _ => 2,
            }, i => _draft.LyricSource = i switch
            {
                0 => LyricSource.Auto,
                1 => LyricSource.Local,
                _ => LyricSource.Off,
            }));
        list.Children.Add(Separator());
        list.Children.Add(ComboRow("显示位置", null, new[] { "代替面板里的歌手行", "面板下方单独弹出" },
            _draft.LyricPlacement == LyricPlacement.InPanel ? 0 : 1,
            i => _draft.LyricPlacement = i == 0 ? LyricPlacement.InPanel : LyricPlacement.Below));
        list.Children.Add(Separator());
        list.Children.Add(SliderRow("时间偏移", "毫秒，正数表示歌词提前", -3000, 3000, _draft.LyricOffsetMilliseconds, v => _draft.LyricOffsetMilliseconds = (int)Math.Round(v)));
        list.Children.Add(Separator());
        list.Children.Add(SliderRow("字号", "仅「面板下方弹出」模式生效", 9, 22, _draft.LyricFontSize, v => _draft.LyricFontSize = v));
        stack.Children.Add(Card(list));

        var local = new StackPanel();
        local.Children.Add(TextRow("本地歌词目录", "会按「歌手 - 歌名.lrc」「歌名.lrc」查找，可留空", _draft.LyricLocalDirectory, v => _draft.LyricLocalDirectory = v));
        stack.Children.Add(Card(local));
        return stack;
    }

    private UIElement BuildAgents()
    {
        var stack = new StackPanel();
        stack.Children.Add(PageTitle("AI 助手通知", "DSH / ChatGPT / 豆包等助手一轮任务结束时，面板会亮角标并弹通知，点一下回到那个对话。"));

        var monitors = Monitors.All();
        var monitorLabels = monitors.Count > 0
            ? monitors.Select(m => m.Label).ToArray()
            : new[] { "主显示器" };

        var list = new StackPanel();
        list.Children.Add(Toggle("启用完成通知", null, _draft.Agents.Enabled, v => _draft.Agents.Enabled = v));
        list.Children.Add(Separator());
        list.Children.Add(Toggle("在面板上显示通知入口", "气泡图标右上角显示未读数字", _draft.Agents.ShowInPanel, v => _draft.Agents.ShowInPanel = v));
        list.Children.Add(Separator());
        list.Children.Add(Toggle("完成时弹出提示条", "关掉后只保留角标数字，不打扰当前工作", _draft.Agents.ShowPopup, v => _draft.Agents.ShowPopup = v));
        list.Children.Add(Separator());
        list.Children.Add(SliderRow("提示条停留时长", "秒", 3, 60, _draft.Agents.PopupSeconds, v => _draft.Agents.PopupSeconds = v));
        list.Children.Add(Separator());
        list.Children.Add(ComboRow("提示条所在屏幕",
            monitors.Count > 1 ? "面板和提示条可以分别放在不同屏幕" : "当前只检测到一块屏幕",
            monitorLabels,
            Math.Clamp(_draft.Agents.PopupMonitorIndex, 0, monitorLabels.Length - 1),
            i =>
            {
                _draft.Agents.PopupMonitor = MonitorChoice.Specific;
                _draft.Agents.PopupMonitorIndex = i;
            }));
        list.Children.Add(Separator());
        list.Children.Add(Toggle(
            "免打扰",
            "开了之后照样记角标，但不弹提示条 —— 开会、录屏、全屏游戏时用",
            _draft.Agents.DoNotDisturb,
            v => _draft.Agents.DoNotDisturb = v));
        stack.Children.Add(Card(list));

        stack.Children.Add(BuildAgentVisibilityCard(monitors.Count));

        // 自助验证：通知要靠"生产者"往收件箱里写事件，装个空程序是不会有通知的。
        // 给一个按钮当场投一条，链路不通时一眼能看出来（不弹就是收件箱没被读到）。
        var testRow = new StackPanel { Margin = new Thickness(16, 4, 16, 12) };
        testRow.Children.Add(new TextBlock
        {
            Text = "通知测试",
            FontSize = 13,
        });
        testRow.Children.Add(new TextBlock
        {
            Text = "点一下会往收件箱塞一条「测试通知」。如果面板角标没变、也没弹出提示条，说明收件箱读不到。",
            FontSize = 12,
            Foreground = new SolidColorBrush(SubTextColor),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 0),
        });
        var testButton = new Button
        {
            Content = "发送测试通知",
            Height = 30,
            MinWidth = 120,
            Margin = new Thickness(0, 8, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = new SolidColorBrush(_dark ? Color.FromRgb(0x32, 0x32, 0x32) : Color.FromRgb(0xF0, 0xF0, 0xF0)),
            Foreground = new SolidColorBrush(TextColor),
        };
        testButton.Click += (_, _) =>
        {
            // 优先走进程内通道：它和真实事件完全同一条路，只是不经过收件箱文件。
            // 这样一次点击就能分清「弹窗画不出来」和「收件箱读不到」。
            if (App.TestNotificationHook is { } hook)
            {
                try
                {
                    hook();
                    testButton.Content = "已发送 ✓";
                    return;
                }
                catch (Exception ex)
                {
                    Log.Warn($"进程内测试通知失败：{ex.Message}");
                }
            }

            try
            {
                var inbox = IOPath.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "TaskbarPulse",
                    "inbox");
                Directory.CreateDirectory(inbox);
                var now = DateTimeOffset.UtcNow;
                var payload = new
                {
                    producer = "taskbarpulse",
                    events = new[]
                    {
                        new
                        {
                            source = "taskbarpulse",
                            sourceLabel = "TaskbarPulse",
                            title = "测试通知",
                            summary = "看到这条说明通知链路是通的",
                            status = "success",
                            sessionId = string.Empty,
                            link = string.Empty,
                            processName = "TaskbarPulse",
                            workingDirectory = Environment.CurrentDirectory,
                            timestamp = now.ToString("o"),
                        },
                    },
                };
                var temp = IOPath.Combine(inbox, $"test-{Guid.NewGuid():N}.json.tmp");
                File.WriteAllText(temp, System.Text.Json.JsonSerializer.Serialize(payload));
                File.Move(temp, IOPath.ChangeExtension(temp, ".json"));
                testButton.Content = "已发送 ✓";
            }
            catch (Exception ex)
            {
                testButton.Content = "发送失败";
                FluentDialog.Info("发送测试通知失败", $"{ex.Message}\n\n收件箱：%LOCALAPPDATA%\\TaskbarPulse\\inbox", this);
            }
        };
        testRow.Children.Add(testButton);
        stack.Children.Add(testRow);

        stack.Children.Add(Note(
            $"当前媒体源：{_media.Name}\n" +
            "dsh：仓库里 integrations/dsh-plugin 装上后自动接入。\n" +
            "其它程序：往 %LOCALAPPDATA%\\TaskbarPulse\\inbox 写 json 即可，见 docs/agent-events.md。"));
        return stack;
    }

    /// <summary>
    /// 逐个助手的显示开关。
    ///
    /// 默认行为是「装了才显示」——本机没有的助手不会在卡片里占一行灰字。
    /// 但用户可能想提前把它打开（订阅了准备装），或者嫌某个装了的不想看到，
    /// 所以每个都给了开关；开关状态写进 <c>AgentVisibility</c>，缺省=自动。
    /// </summary>
    private UIElement BuildAgentVisibilityCard(int monitorCount)
    {
        var stack = new StackPanel();
        stack.Children.Add(PageTitle("显示哪些助手", "关掉就不会出现在助手卡片里；没装过的默认不显示。"));

        var list = new StackPanel();
        var probed = AgentHub.ProbeAll();
        for (var i = 0; i < probed.Count; i++)
        {
            var app = probed[i];
            var current = _draft.Agents.AgentVisibility.TryGetValue(app.Id, out var forced)
                ? forced
                : app.IsInstalled;

            var state = app.IsInstalled ? (app.IsRunning ? "正在运行" : "已安装") : "本机未检测到";
            var id = app.Id;
            list.Children.Add(Toggle(
                app.Display,
                state,
                current,
                v => _draft.Agents.AgentVisibility[id] = v));

            if (i < probed.Count - 1)
            {
                list.Children.Add(Separator());
            }
        }

        stack.Children.Add(Card(list));

        stack.Children.Add(Note(
            monitorCount > 1
                ? "扫描范围：注册表 App Paths、LocalAppData\\Programs、Program Files 与 PATH。"
                : "扫描范围：注册表 App Paths、LocalAppData\\Programs、Program Files 与 PATH。装了新的助手后重新打开设置即可看到。"));
        return stack;
    }

    private UIElement BuildStartup()
    {
        var stack = new StackPanel();
        stack.Children.Add(PageTitle("启动与其它", null));

        var list = new StackPanel();
        list.Children.Add(Toggle("开机自动启动", "写入 HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Run", _draft.StartWithWindows, v => _draft.StartWithWindows = v));
        list.Children.Add(Separator());
        list.Children.Add(Toggle("双击面板打开播放器", null, _draft.DoubleClickToOpenPlayer, v => _draft.DoubleClickToOpenPlayer = v));
        stack.Children.Add(Card(list));

        // 两处都能触发：一旦通知没弹出来，用户第一反应是翻设置，
        // 从这里拉一份体检报告发过来，比问"你那边屏幕几块 / 用的什么播放器"快得多。
        var diag = new StackPanel { Margin = new Thickness(16, 4, 16, 4) };
        diag.Children.Add(new TextBlock { Text = "遇到问题？", FontSize = 13 });
        diag.Children.Add(new TextBlock
        {
            Text = "生成一份体检报告（系统、显示器、媒体会话、收件箱、配置），然后把它发给作者，基本能直接定位。",
            FontSize = 12,
            Foreground = new SolidColorBrush(SubTextColor),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 0),
        });
        var diagButton = new Button
        {
            Content = "生成诊断报告",
            Height = 30,
            MinWidth = 120,
            Margin = new Thickness(0, 8, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = new SolidColorBrush(_dark ? Color.FromRgb(0x32, 0x32, 0x32) : Color.FromRgb(0xF0, 0xF0, 0xF0)),
            Foreground = new SolidColorBrush(TextColor),
        };
        diagButton.Click += (_, _) =>
        {
            try
            {
                var path = Diagnostics.Run(_store);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe")
                {
                    Arguments = $"/select,\"{path}\"",
                    UseShellExecute = true,
                });
            }
            catch (Exception ex)
            {
                FluentDialog.Info("生成诊断报告失败", ex.Message, this);
            }
        };
        diag.Children.Add(diagButton);
        stack.Children.Add(diag);

        var about = new StackPanel { Margin = new Thickness(16, 16, 16, 18) };

        // 关于区用我们自己的图标：和任务栏上那个按钮同一个画法，
        // 用户点进来能对上是"这个东西"。
        var brand = new Grid();
        brand.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        brand.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var logo = AgentGlyph.Create(44, new SolidColorBrush(Color.FromRgb(0x4C, 0xC2, 0xFF)));
        logo.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(logo, 0);
        brand.Children.Add(logo);

        var texts = new StackPanel
        {
            Margin = new Thickness(14, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        texts.Children.Add(new TextBlock { Text = "TaskbarPulse", FontSize = 15, FontWeight = FontWeights.SemiBold });
        texts.Children.Add(new TextBlock
        {
            Text = $"版本 {typeof(SettingsWindow).Assembly.GetName().Version?.ToString(3) ?? "0.0.0"} · MIT 许可",
            Foreground = new SolidColorBrush(SubTextColor),
            FontSize = 11.5,
            Margin = new Thickness(0, 3, 0, 0),
        });
        Grid.SetColumn(texts, 1);
        brand.Children.Add(texts);

        about.Children.Add(brand);
        about.Children.Add(new TextBlock
        {
            Text = "把音乐仪表盘、歌词和 AI 助手通知放进 Windows 任务栏。",
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(SubTextColor),
            Margin = new Thickness(0, 12, 0, 0),
        });

        // 作者信息：邮箱做成可点的链接，点了直接调起默认邮件程序。
        // 用 Hyperlink 而不是纯文本，是因为反馈问题时大多数人第一反应是复制，
        // 能直接点会少一步。
        var author = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 10, 0, 0),
            FontSize = 12,
        };
        author.Inlines.Add(new Run { Text = "作者 ", Foreground = new SolidColorBrush(SubTextColor) });
        author.Inlines.Add(new Run { Text = "yangjz98", Foreground = new SolidColorBrush(TextColor) });
        author.Inlines.Add(new Run { Text = "　·　", Foreground = new SolidColorBrush(SubTextColor) });

        var mail = new Hyperlink(new Run("yangjz98@163.com"));
        mail.NavigateUri = new Uri("mailto:yangjz98@163.com?subject=TaskbarPulse%20%E5%8F%8D%E9%A6%88");
        mail.Foreground = new SolidColorBrush(AccentColor);
        mail.ToolTip = "点击发邮件";
        mail.RequestNavigate += (_, e) =>
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(e.Uri.AbsoluteUri)
                {
                    UseShellExecute = true,
                });
                e.Handled = true;
            }
            catch (Exception ex)
            {
                Log.Warn($"打开邮件客户端失败：{ex.Message}");
            }
        };
        author.Inlines.Add(mail);
        about.Children.Add(author);

        // 「请我喝杯咖啡」：本地弹收款码，不跳浏览器（理由见 SponsorWindow 注释）。
        var sponsor = new Button
        {
            Content = "☕ 请我喝杯咖啡",
            Height = 30,
            MinWidth = 130,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 12, 0, 0),
            Background = new SolidColorBrush(_dark ? Color.FromRgb(0x32, 0x32, 0x32) : Color.FromRgb(0xF0, 0xF0, 0xF0)),
            Foreground = new SolidColorBrush(TextColor),
            BorderThickness = new Thickness(0),
            Cursor = System.Windows.Input.Cursors.Hand,
        };
        sponsor.Click += (_, _) =>
        {
            try
            {
                new Widgets.SponsorWindow(_dark, this).ShowDialog();
            }
            catch (Exception ex)
            {
                Log.Warn($"打开收款码失败：{ex.Message}");
            }
        };
        about.Children.Add(sponsor);

        about.Children.Add(new TextBlock
        {
            Text = "遇到问题请附上数据目录里的 logs\\app-*.log，一般能直接看出原因。",
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(SubTextColor),
            FontSize = 11.5,
            Margin = new Thickness(0, 6, 0, 0),
        });

        stack.Children.Add(Card(about));
        return stack;
    }

    /// <summary>标题栏图标：从打包进程序集的 app.ico 取 32px 那帧。</summary>
    private static System.Windows.Media.ImageSource? LoadWindowIcon()
    {
        try
        {
            var resource = System.Windows.Application.GetResourceStream(
                new Uri("pack://application:,,,/Assets/app.ico"));
            if (resource is null)
            {
                return null;
            }

            using var stream = resource.Stream;
            var decoder = new System.Windows.Media.Imaging.IconBitmapDecoder(
                stream,
                System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat,
                System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);

            return decoder.Frames.Count > 0
                ? decoder.Frames.OrderByDescending(f => f.PixelWidth).First()
                : null;
        }
        catch (Exception ex)
        {
            Log.Debug($"设置窗口图标加载失败：{ex.Message}");
            return null;
        }
    }

    private UIElement BuildFooter()    {
        var bar = new Grid
        {
            Height = 64,
            // 底栏跟随主题：深色用比窗口略深一档的 #272727，
            // 浅色用比窗口略深的 #EAEAEA —— 原来是写死的深色，浅色下会整条变黑。
            Background = new SolidColorBrush(_dark
                ? Color.FromRgb(0x27, 0x27, 0x27)
                : Color.FromRgb(0xEA, 0xEA, 0xEA)),
        };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var hint = new TextBlock
        {
            Text = "改动在点「保存」后生效",
            Margin = new Thickness(28, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = new SolidColorBrush(SubTextColor),
            FontSize = 12,
        };
        Grid.SetColumn(hint, 0);
        bar.Children.Add(hint);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 24, 0),
        };

        var cancel = new Button
        {
            Content = "取消",
            Width = 96,
            Height = 34,
            Margin = new Thickness(0, 0, 10, 0),
            Background = new SolidColorBrush(FieldColor),
            Foreground = new SolidColorBrush(TextColor),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(StrokeColor),
            Cursor = System.Windows.Input.Cursors.Hand,
        };
        cancel.Click += (_, _) => Close();

        var save = new Button
        {
            Content = "保存",
            Width = 96,
            Height = 34,
            Background = new SolidColorBrush(AccentColor),
            // 深色主题的强调色是浅蓝 #4CC2FF，配深色字；浅色主题是深蓝 #0067C0，要配白字。
            Foreground = new SolidColorBrush(_dark
                ? Color.FromRgb(0x06, 0x23, 0x34)
                : Color.FromRgb(0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(0),
            FontWeight = FontWeights.SemiBold,
            Cursor = System.Windows.Input.Cursors.Hand,
        };
        save.Click += (_, _) =>
        {
            _store.Save(_draft);
            StartupRegistrar.Apply(_draft.StartWithWindows);
            Close();
        };

        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        Grid.SetColumn(buttons, 1);
        bar.Children.Add(buttons);
        return bar;
    }

    private Border Card(UIElement child) => new()
    {
        Background = new SolidColorBrush(CardColor),
        BorderBrush = new SolidColorBrush(Color.FromRgb(0x33, 0x33, 0x33)),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8),
        Margin = new Thickness(0, 0, 0, 12),
        Child = child,
    };

    private UIElement Note(string text)
    {
        var stack = new StackPanel { Margin = new Thickness(16, 12, 16, 14) };
        stack.Children.Add(new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(SubTextColor),
            LineHeight = 20,
        });
        return Card(stack);
    }

    private UIElement PageTitle(string title, string? subtitle)
    {
        var host = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        host.Children.Add(new TextBlock { Text = title, FontSize = 26, FontWeight = FontWeights.SemiBold });
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            host.Children.Add(new TextBlock
            {
                Text = subtitle,
                Foreground = new SolidColorBrush(SubTextColor),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 0),
            });
        }

        return host;
    }

    private Rectangle Separator() => new()
    {
        Height = 1,
        Fill = new SolidColorBrush(StrokeColor),
        Margin = new Thickness(16, 0, 16, 0),
        Opacity = 0.7,
    };

    private UIElement Toggle(string label, string? description, bool value, Action<bool> onChanged)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 12, 12, 12) };
        text.Children.Add(new TextBlock { Text = label, FontSize = 13 });
        if (!string.IsNullOrWhiteSpace(description))
        {
            text.Children.Add(new TextBlock
            {
                Text = description,
                FontSize = 12,
                Foreground = new SolidColorBrush(SubTextColor),
                Margin = new Thickness(0, 2, 0, 0),
                TextWrapping = TextWrapping.Wrap,
            });
        }

        var toggle = new ToggleButton
        {
            IsChecked = value,
            Width = 40,
            Height = 20,
            Margin = new Thickness(0, 0, 16, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = System.Windows.Input.Cursors.Hand,
        };
        toggle.Template = BuildSwitchTemplate();
        toggle.Checked += (_, _) => onChanged(true);
        toggle.Unchecked += (_, _) => onChanged(false);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(text, 0);
        Grid.SetColumn(toggle, 1);
        grid.Children.Add(text);
        grid.Children.Add(toggle);
        return grid;
    }

    /// <summary>Win11 的开关：关是描边胶囊 + 左侧小圆点，开是强调色胶囊 + 右侧白圆点。</summary>
    private ControlTemplate BuildSwitchTemplate()
    {
        var template = new ControlTemplate(typeof(ToggleButton));

        var track = new FrameworkElementFactory(typeof(Border), "Track");
        track.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
        track.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        track.SetValue(Border.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(0x8A, 0x8A, 0x8A)));

        var knob = new FrameworkElementFactory(typeof(Ellipse), "Knob");
        knob.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
        knob.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        knob.SetValue(FrameworkElement.WidthProperty, 10.0);
        knob.SetValue(FrameworkElement.HeightProperty, 10.0);
        knob.SetValue(FrameworkElement.MarginProperty, new Thickness(4, 0, 0, 0));
        knob.SetValue(Shape.FillProperty, new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0x9A)));

        var panel = new FrameworkElementFactory(typeof(Grid));
        panel.AppendChild(track);
        panel.AppendChild(knob);
        template.VisualTree = panel;

        var on = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
        on.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(AccentColor), "Track"));
        on.Setters.Add(new Setter(Border.BorderBrushProperty, new SolidColorBrush(AccentColor), "Track"));
        on.Setters.Add(new Setter(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right, "Knob"));
        on.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0, 0, 4, 0), "Knob"));
        on.Setters.Add(new Setter(Shape.FillProperty, Brushes.White, "Knob"));
        template.Triggers.Add(on);

        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(0xB4, 0xB4, 0xB4)), "Track"));
        template.Triggers.Add(hover);

        return template;
    }

    private UIElement TextRow(string label, string? description, string value, Action<string> onChanged)
    {
        var stack = new StackPanel { Margin = new Thickness(16, 10, 16, 10) };
        stack.Children.Add(new TextBlock { Text = label, FontSize = 13 });
        if (!string.IsNullOrWhiteSpace(description))
        {
            stack.Children.Add(new TextBlock
            {
                Text = description,
                FontSize = 12,
                Foreground = new SolidColorBrush(SubTextColor),
                Margin = new Thickness(0, 2, 0, 0),
                TextWrapping = TextWrapping.Wrap,
            });
        }

        var box = new TextBox
        {
            Text = value,
            Margin = new Thickness(0, 8, 0, 0),
            Padding = new Thickness(10, 6, 10, 6),
            Background = new SolidColorBrush(FieldColor),
            Foreground = new SolidColorBrush(TextColor),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(StrokeColor),
            CaretBrush = new SolidColorBrush(TextColor),
        };
        box.TextChanged += (_, _) => onChanged(box.Text);
        stack.Children.Add(box);
        return stack;
    }

    private UIElement SliderRow(string label, string? description, double min, double max, double value, Action<double> onChanged)
    {
        var stack = new StackPanel { Margin = new Thickness(16, 12, 16, 12) };
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var caption = new TextBlock
        {
            Text = $"{value:0.##}",
            FontSize = 12,
            Foreground = new SolidColorBrush(SubTextColor),
            VerticalAlignment = VerticalAlignment.Center,
        };

        var labelStack = new StackPanel();
        labelStack.Children.Add(new TextBlock { Text = label, FontSize = 13 });
        if (!string.IsNullOrWhiteSpace(description))
        {
            labelStack.Children.Add(new TextBlock
            {
                Text = description,
                FontSize = 12,
                Foreground = new SolidColorBrush(SubTextColor),
                Margin = new Thickness(0, 2, 0, 0),
                TextWrapping = TextWrapping.Wrap,
            });
        }

        Grid.SetColumn(labelStack, 0);
        Grid.SetColumn(caption, 1);
        header.Children.Add(labelStack);
        header.Children.Add(caption);

        var slider = new Slider { Minimum = min, Maximum = max, Value = value, Margin = new Thickness(0, 6, 0, 0) };
        slider.ValueChanged += (_, e) =>
        {
            caption.Text = $"{e.NewValue:0.##}";
            onChanged(e.NewValue);
        };

        stack.Children.Add(header);
        stack.Children.Add(slider);
        return stack;
    }

    private UIElement ComboRow(string label, string? description, string[] items, int index, Action<int> onChanged)
    {
        var stack = new StackPanel { Margin = new Thickness(16, 12, 16, 12) };
        stack.Children.Add(new TextBlock { Text = label, FontSize = 13 });

        var sub = new TextBlock
        {
            FontSize = 12,
            Foreground = new SolidColorBrush(SubTextColor),
            Margin = new Thickness(0, 2, 0, 0),
            TextWrapping = TextWrapping.Wrap,
            Text = description ?? items[Math.Clamp(index, 0, items.Length - 1)],
        };
        stack.Children.Add(sub);

        var combo = new ComboBox
        {
            // TextSearch.Enabled=false：默认开启的「按键入字母选中」会让快速操作
            // 顺带把选中项改掉（比如用户只是点了一下就开始滚轮），显示器选项尤其敏感。
            IsTextSearchEnabled = false,
            ItemsSource = items,
            SelectedIndex = Math.Clamp(index, 0, items.Length - 1),
            Height = 32,
            Margin = new Thickness(0, 8, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            // 屏幕列表里可能是「1 · 主显示器 2560×1440」这种长串，宽度给足，
            // 否则在第 5 页那种窄容器里会被压到看不见编号。
            MinWidth = 300,
            MaxWidth = 420,
        };

        // 下拉展开层单独压深色：App.xaml 里换掉了主框模板，
        // 但 Popup 里那个 ScrollViewer/ItemsPresenter 的底色仍走系统刷子。
        var popupStyle = BuildDarkComboPopupStyle();
        combo.ItemContainerStyle = popupStyle;
        combo.SelectionChanged += (_, _) =>
        {
            onChanged(combo.SelectedIndex);
            sub.Text = description ?? items[combo.SelectedIndex];
        };
        stack.Children.Add(combo);
        return stack;
    }

    /// <summary>
    /// 深色 ComboBoxItem：默认模板会画一块纯白底（SystemColors.WindowBrush），
    /// 在深色设置界面里一下拉就是「白底 + 极淡的字」。
    /// 这里把容器换成透明，只在悬停/选中时给底色。
    /// </summary>
    private Style BuildDarkComboPopupStyle()
    {
        var border = new FrameworkElementFactory(typeof(Border), "ItemBd");
        border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
        border.SetValue(FrameworkElement.MarginProperty, new Thickness(4, 2, 4, 2));
        border.SetValue(Border.PaddingProperty, new Thickness(8, 7, 8, 7));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);

        var template = new ControlTemplate(typeof(ComboBoxItem));
        template.VisualTree = border;

        var highlighted = new Trigger { Property = ComboBoxItem.IsHighlightedProperty, Value = true };
        highlighted.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromRgb(0x3D, 0x3D, 0x3D)), "ItemBd"));
        template.Triggers.Add(highlighted);

        var selected = new Trigger { Property = ComboBoxItem.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromRgb(0x45, 0x45, 0x45)), "ItemBd"));
        template.Triggers.Add(selected);

        var style = new Style(typeof(ComboBoxItem));
        style.Setters.Add(new Setter(Control.ForegroundProperty, new SolidColorBrush(TextColor)));
        style.Setters.Add(new Setter(Control.TemplateProperty, template));
        return style;
    }
}
