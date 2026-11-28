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

public sealed class AppSettings
{
    public const string DefaultAccent = "#31A0F0";

    public bool Enabled { get; set; } = true;

    /// <summary>没有正在播放的媒体时隐藏面板。</summary>
    public bool HideWhenNoMedia { get; set; } = true;

    /// <summary>停靠方式。</summary>
    public DockMode DockMode { get; set; } = DockMode.Overlay;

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

    public bool ShowLikeButton { get; set; } = true;

    public bool ScrollTitle { get; set; } = true;

    public double ScrollSpeed { get; set; } = 0.6;

    public string AccentColor { get; set; } = DefaultAccent;

    /// <summary>强调色跟随封面主色。</summary>
    public bool AccentFollowsArtwork { get; set; } = true;

    public string TextColor { get; set; } = "#F2F5FA";

    public string MutedTextColor { get; set; } = "#9AA6B8";

    public bool FollowSystemTheme { get; set; } = true;

    public bool UseArtworkBackground { get; set; } = true;

    public double CoverCornerRadius { get; set; } = 6;

    public bool DoubleClickToOpenPlayer { get; set; } = true;

    public bool StartWithWindows { get; set; } = true;

    /// <summary>忽略的媒体源 AppUserModelId 片段（不区分大小写）。</summary>
    public List<string> IgnoredApps { get; set; } = [];

    /// <summary>网易云音乐 OpenAPI 相关设置。</summary>
    public NeteaseSettings Netease { get; set; } = new();

    /// <summary>AI 助手（dsh / ChatGPT / 豆包…）完成对话时的提醒设置。</summary>
    public AgentSettings Agents { get; set; } = new();

    /// <summary>被点开过的最近事件块数上限（内存里，不落盘）。</summary>
    public int RecentEvents { get; set; } = 20;

    public AppSettings Clone()
    {
        var json = JsonSerializer.Serialize(this, SettingsJsonContext.Default.AppSettings);
        return JsonSerializer.Deserialize(json, SettingsJsonContext.Default.AppSettings)!;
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

    /// <summary>要把哪些来源的通知显示出来（小写匹配；空表示全部）。</summary>
    public List<string> Sources { get; set; } = ["dsh", "chatgpt", "doubao"];

    /// <summary>点击通知时的默认动作。</summary>
    public AgentClickAction ClickAction { get; set; } = AgentClickAction.ActivateWindow;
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

/// <summary>网易云音乐 OpenAPI 设置。</summary>
public sealed class NeteaseSettings
{
    /// <summary>是否启用「喜欢/红心」等网易云深度集成。</summary>
    public bool Enabled { get; set; }

    /// <summary>NetEaseCloudMusicApi（或自建/第三方托管）的基地址。</summary>
    public string ApiBaseUrl { get; set; } = "http://127.0.0.1:3000";

    /// <summary>网易云音乐 Cookie（含 MUSIC_U）。</summary>
    public string Cookie { get; set; } = string.Empty;

    /// <summary>用户在网易云里的 UID。</summary>
    public string UserId { get; set; } = string.Empty;

    /// <summary>点「喜欢」时顺便加到的歌单 ID（可选）。</summary>
    public string LikePlaylistId { get; set; } = string.Empty;

    /// <summary>优先从网易云接口取歌词。</summary>
    public bool PreferLyrics { get; set; } = true;
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(NeteaseSettings))]
[JsonSerializable(typeof(AgentSettings))]
internal partial class SettingsJsonContext : JsonSerializerContext
{
}
