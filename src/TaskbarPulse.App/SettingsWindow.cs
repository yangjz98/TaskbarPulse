using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TaskbarPulse.Media;
using TaskbarPulse.Netease;
using TaskbarPulse.Settings;

namespace TaskbarPulse;

/// <summary>设置窗口（无 XAML，纯代码构建以避免 BAML 构建依赖）。</summary>
public sealed class SettingsWindow : Window
{
    private readonly SettingsStore _store;
    private readonly IMediaService _media;
    private readonly AppSettings _draft;

    public SettingsWindow(SettingsStore store, IMediaService media)
    {
        _store = store;
        _media = media;
        _draft = store.Current.Clone();

        Title = "TaskbarPulse 设置";
        Width = 560;
        Height = 720;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = new SolidColorBrush(Color.FromRgb(0x20, 0x24, 0x2A));
        Foreground = Brushes.WhiteSmoke;
        FontSize = 13;

        var panel = new StackPanel { Margin = new Thickness(20) };

        panel.Children.Add(Header("外观"));
        panel.Children.Add(BoolRow("显示面板", _draft.Enabled, v => _draft.Enabled = v));
        panel.Children.Add(BoolRow("没有播放内容时隐藏", _draft.HideWhenNoMedia, v => _draft.HideWhenNoMedia = v));
        panel.Children.Add(BoolRow("显示封面", _draft.ShowAlbumArt, v => _draft.ShowAlbumArt = v));
        panel.Children.Add(BoolRow("显示进度条与时间", _draft.ShowProgress, v =>
        {
            _draft.ShowProgress = v;
            _draft.ShowTime = v;
        }));
        panel.Children.Add(BoolRow("显示播放控制按钮", _draft.ShowControls, v => _draft.ShowControls = v));
        panel.Children.Add(BoolRow("显示「喜欢」按钮", _draft.ShowLikeButton, v => _draft.ShowLikeButton = v));
        panel.Children.Add(BoolRow("标题跑马灯", _draft.ScrollTitle, v => _draft.ScrollTitle = v));
        panel.Children.Add(BoolRow("强调色跟随封面主色", _draft.AccentFollowsArtwork, v => _draft.AccentFollowsArtwork = v));
        panel.Children.Add(BoolRow("毛玻璃背景（使用封面）", _draft.UseArtworkBackground, v => _draft.UseArtworkBackground = v));

        panel.Children.Add(Header("位置"));
        panel.Children.Add(SliderRow("面板宽度", 200, 640, _draft.PanelWidth, v => _draft.PanelWidth = v));
        panel.Children.Add(SliderRow("面板厚度（占任务栏比例）", 0.5, 1.0, _draft.ThicknessRatio, v => _draft.ThicknessRatio = v));
        panel.Children.Add(ComboRow("停靠方式", new[]
        {
            "浮层叠靠（推荐，不挤动桌面）",
            "AppBar 停靠（桌面窗口为面板让位）",
        }, _draft.DockMode switch
        {
            DockMode.Overlay => 0,
            _ => 1,
        }, i => _draft.DockMode = i == 0 ? DockMode.Overlay : DockMode.AppBar));

        panel.Children.Add(Header("数据源"));
        panel.Children.Add(new TextBlock
        {
            Text = $"当前媒体源：{_media.Name}（系统 SMTC，可识别网易云 / QQ 音乐 / Spotify 等所有支持系统媒体控制的播放器）",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.75,
            Margin = new Thickness(0, 2, 0, 10),
        });
        panel.Children.Add(BoolRow("启用网易云深度集成（喜欢 / 加歌单）", _draft.Netease.Enabled, v => _draft.Netease.Enabled = v));
        panel.Children.Add(new TextBlock
        {
            Text = "需要本地跑一份 NeteaseCloudMusicApi（或等价的 OpenAPI 服务）。" +
                   "没装的话，请到 https://github.com/Binaryify/NeteaseCloudMusicApi 按说明启动，默认地址就是 http://127.0.0.1:3000。",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.6,
            FontSize = 12,
            Margin = new Thickness(0, 0, 0, 6),
        });
        panel.Children.Add(TextRow("网易云 API 地址", _draft.Netease.ApiBaseUrl, v => _draft.Netease.ApiBaseUrl = v));
        panel.Children.Add(TextRow("网易云 Cookie（含 MUSIC_U）", _draft.Netease.Cookie, v => _draft.Netease.Cookie = v));
        panel.Children.Add(TextRow("网易云 UID", _draft.Netease.UserId, v => _draft.Netease.UserId = v));
        panel.Children.Add(TextRow("喜欢时加入的歌单 ID（可空）", _draft.Netease.LikePlaylistId, v => _draft.Netease.LikePlaylistId = v));
        panel.Children.Add(BuildTestRow());

        panel.Children.Add(Header("启动"));
        panel.Children.Add(BoolRow("开机自动启动", _draft.StartWithWindows, v => _draft.StartWithWindows = v));

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0),
        };

        var cancel = new Button { Content = "取消", Width = 88, Margin = new Thickness(0, 0, 10, 0), Padding = new Thickness(0, 6, 0, 6) };
        cancel.Click += (_, _) => Close();
        var save = new Button { Content = "保存", Width = 88, Padding = new Thickness(0, 6, 0, 6) };
        save.Click += (_, _) =>
        {
            _store.Save(_draft);
            StartupRegistrar.Apply(_draft.StartWithWindows);
            Close();
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        panel.Children.Add(buttons);

        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    /// <summary>「测试连接」按钮：直接打一次 OpenAPI 根路径，告诉用户通不通。</summary>
    private UIElement BuildTestRow()
    {
        var stack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 6, 0, 10),
        };
        var status = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
            Opacity = 0.75,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 380,
        };
        var button = new Button
        {
            Content = "测试网易云接口",
            Padding = new Thickness(12, 5, 12, 5),
        };
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            status.Text = "正在连接…";
            try
            {
                using var client = new NeteaseClient();
                var result = await client.PingAsync(_draft.Netease.ApiBaseUrl, CancellationToken.None);
                status.Text = result.Ok
                    ? "连接成功，可以点喜欢了。"
                    : $"连接失败：{result.Message}";
            }
            catch (Exception ex)
            {
                status.Text = $"连接失败：{ex.Message}";
            }
            finally
            {
                button.IsEnabled = true;
            }
        };

        stack.Children.Add(button);
        stack.Children.Add(status);
        return stack;
    }

    private static TextBlock Header(string text) => new()
    {
        Text = text,
        FontSize = 15,
        FontWeight = FontWeights.SemiBold,
        Margin = new Thickness(0, 12, 0, 8),
    };

    private static UIElement BoolRow(string label, bool value, Action<bool> onChanged)
    {
        var check = new CheckBox
        {
            Content = label,
            IsChecked = value,
            Margin = new Thickness(0, 4, 0, 4),
        };
        check.Checked += (_, _) => onChanged(true);
        check.Unchecked += (_, _) => onChanged(false);
        return check;
    }

    private static UIElement TextRow(string label, string value, Action<string> onChanged)
    {
        var stack = new StackPanel { Margin = new Thickness(0, 4, 0, 6) };
        stack.Children.Add(new TextBlock { Text = label, Opacity = 0.8, Margin = new Thickness(0, 0, 0, 4) });
        var box = new TextBox { Text = value };
        box.TextChanged += (_, _) => onChanged(box.Text);
        stack.Children.Add(box);
        return stack;
    }

    private static UIElement SliderRow(string label, double min, double max, double value, Action<double> onChanged)
    {
        var stack = new StackPanel { Margin = new Thickness(0, 4, 0, 6) };
        var caption = new TextBlock { Text = $"{label}：{value:0.##}", Opacity = 0.8, Margin = new Thickness(0, 0, 0, 4) };
        stack.Children.Add(caption);
        var slider = new Slider { Minimum = min, Maximum = max, Value = value };
        slider.ValueChanged += (_, e) =>
        {
            caption.Text = $"{label}：{e.NewValue:0.##}";
            onChanged(e.NewValue);
        };
        stack.Children.Add(slider);
        return stack;
    }

    private static UIElement ComboRow(string label, string[] items, int index, Action<int> onChanged)
    {
        var stack = new StackPanel { Margin = new Thickness(0, 4, 0, 6) };
        stack.Children.Add(new TextBlock { Text = label, Opacity = 0.8, Margin = new Thickness(0, 0, 0, 4) });
        var combo = new ComboBox { ItemsSource = items, SelectedIndex = Math.Clamp(index, 0, items.Length - 1) };
        combo.SelectionChanged += (_, _) => onChanged(combo.SelectedIndex);
        stack.Children.Add(combo);
        return stack;
    }
}
