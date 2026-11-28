namespace TaskbarPulse.Media;

/// <summary>播放状态（与 Windows SMTC 的状态一一对应）。</summary>
public enum PlaybackStatus
{
    Closed = 0,
    Opened = 1,
    Changing = 2,
    Stopped = 3,
    Playing = 4,
    Paused = 5,
}

/// <summary>一次快照的媒体信息，UI 只依赖这个不可变对象。</summary>
public sealed record MediaSnapshot
{
    public string SourceAppId { get; init; } = string.Empty;

    public string SourceFriendlyName { get; init; } = string.Empty;

    public string Title { get; init; } = string.Empty;

    public string Artist { get; init; } = string.Empty;

    public string Album { get; init; } = string.Empty;

    public string AlbumArtist { get; init; } = string.Empty;

    public PlaybackStatus Status { get; init; } = PlaybackStatus.Closed;

    public bool CanPlayPause { get; init; }

    public bool CanNext { get; init; }

    public bool CanPrevious { get; init; }

    /// <summary>元数据里的乐曲时长。</summary>
    public TimeSpan Duration { get; init; }

    /// <summary>时间轴给出的播放位置（未外推）。</summary>
    public TimeSpan Position { get; init; }

    /// <summary>读取 Position 的本地时刻（用于外推）。</summary>
    public DateTimeOffset PositionStamp { get; init; }

    /// <summary>封面 PNG/JPEG 字节；没有封面时为 null。</summary>
    public byte[]? Artwork { get; init; }

    /// <summary>封面缓存键（避免重复重建封面时抖动）。</summary>
    public string ArtworkKey { get; init; } = string.Empty;

    public string TrackKey => $"{SourceAppId}|{Title}|{Artist}|{Album}";

    public bool IsPlaying => Status == PlaybackStatus.Playing;

    public bool HasTrack => !string.IsNullOrWhiteSpace(Title);

    /// <summary>按当前时刻外推播放进度（播放中才前进）。</summary>
    public TimeSpan ExtrapolatedPosition(DateTimeOffset now)
    {
        var basePosition = Position;
        if (!IsPlaying)
        {
            return Clamp(basePosition);
        }

        var elapsed = now - PositionStamp;
        if (elapsed < TimeSpan.Zero)
        {
            elapsed = TimeSpan.Zero;
        }

        if (elapsed > TimeSpan.FromSeconds(30))
        {
            elapsed = TimeSpan.FromSeconds(30);
        }

        return Clamp(basePosition + elapsed);
    }

    public double Progress(DateTimeOffset now)
    {
        if (Duration <= TimeSpan.Zero)
        {
            return 0;
        }

        var ratio = ExtrapolatedPosition(now).TotalMilliseconds / Duration.TotalMilliseconds;
        return double.IsFinite(ratio) ? Math.Clamp(ratio, 0, 1) : 0;
    }

    private TimeSpan Clamp(TimeSpan value)
    {
        if (value < TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        return Duration > TimeSpan.Zero && value > Duration ? Duration : value;
    }

    public static MediaSnapshot Empty { get; } = new();
}
