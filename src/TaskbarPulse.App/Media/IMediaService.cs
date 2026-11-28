namespace TaskbarPulse.Media;

/// <summary>媒体数据来源的统一抽象（当前实现为系统 SMTC，后续可接网易云私有接口）。</summary>
public interface IMediaService
{
    /// <summary>数据源名称，用于设置界面展示。</summary>
    string Name { get; }

    /// <summary>最近一次快照。</summary>
    MediaSnapshot Current { get; }

    /// <summary>快照更新事件。</summary>
    event EventHandler<MediaSnapshot>? SnapshotUpdated;

    /// <summary>主动拉取一次快照。</summary>
    Task<MediaSnapshot> PollAsync(CancellationToken cancellationToken = default);

    Task<bool> TogglePlayPauseAsync();

    Task<bool> SkipNextAsync();

    Task<bool> SkipPreviousAsync();

    Task<bool> SeekAsync(TimeSpan position);
}
