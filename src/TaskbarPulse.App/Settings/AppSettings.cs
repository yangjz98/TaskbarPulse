using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TaskbarPulse.Settings;

/// <summary>面板横向/纵向对齐方式。</summary>
public enum PanelAlign
{
    Left = 0,
    Center = 1,
    Right = 2,
}

/// <summary>面板在任务栏上的具体停靠方式。</summary>
public enum DockMode
{
    /// <summary>作为 AppBar 停靠：注册进 shell，桌面工作区会为面板让出空间。</summary>
    AppBar = 0,

    /// <summary>叠靠在任务栏内侧的浮层：不改变工作区，也不会挤动桌面窗口（默认）。</summary>
    Overlay = 1,
}

/// <summary>
/// 面板显示在哪块屏幕上。
/// 多屏用户经常把「看视频的屏」和「工作的屏」分开，
/// 所以这里不做成「跟随鼠标」这种玄学规则，直接让用户挑一块。
/// </summary>
public enum MonitorChoice
{
    /// <summary>主显示器（默认）。</summary>
    Primary = 0,

    /// <summary>指定某一块屏幕，索引存在 <see cref="AppSettings.PanelMonitorIndex"/>。</summary>
    Specific = 1,
}

public sealed class AppSettings
{
    public const string DefaultAccent = "#31A0F0";

    public bool Enabled { get; set; } = true;

    /// <summary>没有正在播放的媒体时隐藏面板。</summary>
    public bool HideWhenNoMedia { get; set; } = true;

    /// <summary>停靠方式。</summary>
    public DockMode DockMode { get; set; } = DockMode.Overlay;

    /// <summary>面板显示在哪块屏幕。</summary>
    public MonitorChoice PanelMonitor { get; set; } = MonitorChoice.Primary;

    /// <summary>当 <see cref="PanelMonitor"/> 为 Specific 时使用的显示器索引（0 起）。</summary>
    public int PanelMonitorIndex { get; set; } = 0;

    /// <summary>贴住哪一侧；Unknown 表示跟随任务栏所在边。</summary>
    public TaskbarEdge EdgeHint { get; set; } = TaskbarEdge.Unknown;

    public PanelAlign Align { get; set; } = PanelAlign.Left;

    /// <summary>面板宽度（DIP）。</summary>
    public double PanelWidth { get; set; } = 300;

    /// <summary>面板厚度占任务栏厚度的比例。</summary>
    public double ThicknessRatio { get; set; } = 0.86;

    public bool ShowAlbumArt { get; set; } = true;

    public bool ShowProgress { get; set; } = true;

    public bool ShowTime { get; set; } = true;

    public bool ShowControls { get; set; } = true;

    public bool ScrollTitle { get; set; } = true;

    public double ScrollSpeed { get; set; } = 0.6;

    public string AccentColor { get; set; } = DefaultAccent;

    /// <summary>强调色跟随封面主色。</summary>
    public bool AccentFollowsArtwork { get; set; } = true;

    public string TextColor { get; set; } = "#F2F5FA";

    public string MutedTextColor { get; set; } = "#9AA6B8";

    public bool FollowSystemTheme { get; set; } = true;

    // UseArtworkBackground 已废弃并删除：面板只平铺任务栏本色，不再垫封面图。

    public bool DoubleClickToOpenPlayer { get; set; } = true;

    public bool StartWithWindows { get; set; } = true;

    /// <summary>忽略的媒体源 AppUserModelId 片段（不区分大小写）。</summary>
    public List<string> IgnoredApps { get; set; } = [];

    /// <summary>歌词来源：自动（联网找）/ 本地文件 / 关闭。</summary>
    public LyricSource LyricSource { get; set; } = LyricSource.Auto;

    /// <summary>歌词在面板里的位置：代替歌手行，或在面板下方单独弹出。</summary>
    public LyricPlacement LyricPlacement { get; set; } = LyricPlacement.InPanel;

    /// <summary>歌词行偏移（毫秒），正数表示歌词提前显示。</summary>
    public int LyricOffsetMilliseconds { get; set; }

    /// <summary>歌词字号（相对面板高度缩放后仍受此上限约束）。</summary>
    public double LyricFontSize { get; set; } = 11;

    /// <summary>本地歌词目录（LyricSource.Local 时使用，按「歌名 - 歌手.lrc」查找）。</summary>
    public string LyricLocalDirectory { get; set; } = string.Empty;

    /// <summary>AI 助手（dsh / ChatGPT / 豆包…）完成对话时的提醒设置。</summary>
    public AgentSettings Agents { get; set; } = new();

    /// <summary>被点开过的最近事件块数上限（内存里，不落盘）。</summary>
    public int RecentEvents { get; set; } = 20;

    /// <summary>写详细日志（歌词取词、媒体轮询等高频信息）。排查问题时打开。</summary>
    public bool Verbose { get; set; }

    /// <summary>
    /// 深拷贝。走反射序列化而不是源生成上下文：
    /// Options 里加了 JsonStringEnumConverter，会连带把（不想暴露的）元数据也拉进来，
    /// 所以这里用独立的一份选项，跟 SettingsStore 保持一致。
    /// </summary>
    public AppSettings Clone()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            Converters = { new JsonStringEnumConverter() },
        };
        var json = JsonSerializer.Serialize(this, options);
        return JsonSerializer.Deserialize<AppSettings>(json, options) ?? new AppSettings();
    }
}

/// <summary>
/// AI 助手完成通知的设置。
///
/// 数据来源是「收件箱目录」：任何程序往
/// `%LOCALAPPDATA%\TaskbarPulse\inbox\*.json` 写一条事件，面板就会弹出来。
/// dsh 优先支持——仓库里带插件，装好后 dsh 每结束一轮对话就自动投递。
/// </summary>
public sealed class AgentSettings
{
    /// <summary>总开关。</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>面板上显示「AI」入口与最近完成的数量角标。</summary>
    public bool ShowInPanel { get; set; } = true;

    /// <summary>完成时在面板下方弹气泡。</summary>
    public bool ShowPopup { get; set; } = true;

    /// <summary>气泡停留秒数。</summary>
    public double PopupSeconds { get; set; } = 10;

    /// <summary>气泡在哪块屏幕上弹出（与面板屏幕相互独立）。</summary>
    public MonitorChoice PopupMonitor { get; set; } = MonitorChoice.Primary;

    /// <summary>当 <see cref="PopupMonitor"/> 为 Specific 时使用的显示器索引（0 起）。</summary>
    public int PopupMonitorIndex { get; set; } = 0;

    /// <summary>要把哪些来源的通知显示出来（小写匹配；空表示全部）。</summary>
    public List<string> Sources { get; set; } = ["dsh", "chatgpt", "doubao"];

    /// <summary>
    /// 每个助手的显示开关（键是 <c>AgentApp.Id</c>）。
    ///
    /// **键不存在 = 自动**：装了（找得到 exe 或进程在跑）就显示，没装就不显示。
    /// 这样默认行为是"只列出本机真有的助手"，用户也可以手动把某个强行打开或关掉，
    /// 比如没装豆包的人不想在卡片里看到一行灰着的「豆包 未启动」。
    /// </summary>
    public Dictionary<string, bool> AgentVisibility { get; set; } = [];

    /// <summary>点击通知时的默认动作。</summary>
    public AgentClickAction ClickAction { get; set; } = AgentClickAction.ActivateWindow;

    /// <summary>
    /// 免打扰：来了完成事件只记角标，不弹提示条。
    ///
    /// 开会、录屏、打游戏时用得上 —— 通知本身不丢，角标数字照样累加，
    /// 只是不把卡片糊到你正在看的画面上。
    /// </summary>
    public bool DoNotDisturb { get; set; }

    /// <summary>
    /// 界面样式（设置窗口、通知卡、助手卡片、右键菜单）。
    ///
    /// 面板本身不在这里控制 —— 它的底色是从任务栏采样的，永远跟任务栏一致。
    /// </summary>
    public NotificationTheme Theme { get; set; } = NotificationTheme.System;
}

/// <summary>浮层（通知卡 / 助手卡片 / 菜单）的外观。</summary>
public enum NotificationTheme
{
    /// <summary>跟着 Windows 的「默认应用模式」走。</summary>
    System = 0,

    /// <summary>始终深色（默认）。</summary>
    Dark = 1,

    /// <summary>始终浅色。</summary>
    Light = 2,
}

/// <summary>歌词在面板里的显示位置。</summary>
public enum LyricPlacement
{
    /// <summary>直接顶掉面板里的「歌手」那一行：任务栏高度有限，这样不额外占空间（默认）。</summary>
    InPanel = 0,

    /// <summary>面板下方单独弹一条歌词浮层，可以同时看到歌名和歌词。</summary>
    Below = 1,
}

/// <summary>歌词从哪来。</summary>
public enum LyricSource
{
    /// <summary>先找本地 .lrc，再用网易云 / 酷狗 / LRCLIB 联网找（默认）。</summary>
    Auto = 0,

    /// <summary>只用本地歌词目录里的 .lrc。</summary>
    Local = 1,

    /// <summary>关掉歌词，面板保持原样。</summary>
    Off = 2,
}

/// <summary>点通知时做什么。</summary>
public enum AgentClickAction
{
    /// <summary>把来源程序切到前台（最通用，优先）。</summary>
    ActivateWindow = 0,

    /// <summary>打开事件里带的链接（深链接可精确定位到某条对话）。</summary>
    OpenLink = 1,

    /// <summary>只关掉气泡，什么都不做。</summary>
    Dismiss = 2,
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(AgentSettings))]
internal partial class SettingsJsonContext : JsonSerializerContext
{
}
