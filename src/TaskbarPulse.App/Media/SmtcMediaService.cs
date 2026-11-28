using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace TaskbarPulse.Media;

/// <summary>系统媒体传输控件（SMTC）的封装：枚举会话、读取元数据与封面、发送控制命令。</summary>
public sealed class SmtcMediaService : IMediaService
{
    private const int MaxArtworkBytes = 4 * 1024 * 1024;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private string _currentSessionId = string.Empty;

    public event EventHandler<MediaSnapshot>? SnapshotUpdated;

    public string Name => "系统媒体 (SMTC)";

    public MediaSnapshot Current { get; private set; } = MediaSnapshot.Empty;

    public async Task<MediaSnapshot> PollAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var manager = await GetManagerAsync().ConfigureAwait(false);
            if (manager is null)
            {
                return Publish(MediaSnapshot.Empty);
            }

            var session = manager.GetCurrentSession();
            if (session is null)
            {
                _currentSessionId = string.Empty;
                return Publish(MediaSnapshot.Empty);
            }

            _currentSessionId = session.SourceAppUserModelId ?? string.Empty;

            var snapshot = new MediaSnapshot { SourceAppId = _currentSessionId };

            try
            {
                var props = await session.TryGetMediaPropertiesAsync().AsTask(cancellationToken).ConfigureAwait(false);
                if (props is not null)
                {
                    snapshot = snapshot with
                    {
                        Title = props.Title ?? string.Empty,
                        Artist = props.Artist ?? string.Empty,
                        Album = props.AlbumTitle ?? string.Empty,
                        AlbumArtist = props.AlbumArtist ?? string.Empty,
                        SourceFriendlyName = string.IsNullOrWhiteSpace(snapshot.SourceFriendlyName)
                            ? (props.PlaybackType is null ? string.Empty : snapshot.SourceFriendlyName)
                            : snapshot.SourceFriendlyName,
                    };
                }
            }
            catch (Exception ex)
            {
                Log.Debug($"读取媒体属性失败：{ex.Message}");
            }

            var info = session.GetPlaybackInfo();
            if (info is not null)
            {
                var controls = info.Controls;
                snapshot = snapshot with
                {
                    Status = MapStatus(info.PlaybackStatus),
                    CanPlayPause = controls?.IsPlayPauseToggleEnabled ?? false,
                    CanNext = controls?.IsNextEnabled ?? false,
                    CanPrevious = controls?.IsPreviousEnabled ?? false,
                };
            }

            var timeline = session.GetTimelineProperties();
            if (timeline is not null)
            {
                var duration = timeline.EndTime - timeline.StartTime;
                snapshot = snapshot with
                {
                    Duration = duration > TimeSpan.Zero ? duration : TimeSpan.Zero,
                    Position = timeline.Position,
                    PositionStamp = DateTimeOffset.Now,
                };
            }

            try
            {
                var artwork = await ReadArtworkAsync(session, cancellationToken).ConfigureAwait(false);
                snapshot = snapshot with
                {
                    Artwork = artwork.Bytes,
                    ArtworkKey = artwork.Key,
                };
            }
            catch (Exception ex)
            {
                Log.Debug($"读取封面失败：{ex.Message}");
            }

            return Publish(snapshot);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> TogglePlayPauseAsync()
    {
        var session = await GetCurrentSessionAsync().ConfigureAwait(false);
        if (session is null)
        {
            return false;
        }

        return await session.TryTogglePlayPauseAsync().AsTask().ConfigureAwait(false);
    }

    public async Task<bool> SkipNextAsync()
    {
        var session = await GetCurrentSessionAsync().ConfigureAwait(false);
        if (session is null)
        {
            return false;
        }

        return await session.TrySkipNextAsync().AsTask().ConfigureAwait(false);
    }

    public async Task<bool> SkipPreviousAsync()
    {
        var session = await GetCurrentSessionAsync().ConfigureAwait(false);
        if (session is null)
        {
            return false;
        }

        return await session.TrySkipPreviousAsync().AsTask().ConfigureAwait(false);
    }

    public async Task<bool> SeekAsync(TimeSpan position)
    {
        var session = await GetCurrentSessionAsync().ConfigureAwait(false);
        if (session is null)
        {
            return false;
        }

        return await session.TryChangePlaybackPositionAsync(position.Ticks).AsTask().ConfigureAwait(false);
    }

    private MediaSnapshot Publish(MediaSnapshot snapshot)
    {
        Current = snapshot;
        SnapshotUpdated?.Invoke(this, snapshot);
        return snapshot;
    }

    private async Task<GlobalSystemMediaTransportControlsSessionManager?> GetManagerAsync()
    {
        if (_manager is { } cached)
        {
            return cached;
        }

        _manager = await InitializeManagerAsync().ConfigureAwait(false);
        return _manager;
    }

    private async Task<GlobalSystemMediaTransportControlsSessionManager?> InitializeManagerAsync()
    {
        try
        {
            var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().ConfigureAwait(false);
            if (manager is not null)
            {
                manager.SessionsChanged += (_, _) => Log.Debug("SMTC 会话列表变化");
            }

            return manager;
        }
        catch (Exception ex)
        {
            Log.Warn($"初始化 SMTC 失败：{ex.Message}");
            return null;
        }
    }

    private async Task<GlobalSystemMediaTransportControlsSession?> GetCurrentSessionAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var manager = await GetManagerAsync().ConfigureAwait(false);
            return manager?.GetCurrentSession();
        }
        finally
        {
            _gate.Release();
        }
    }

    private static PlaybackStatus MapStatus(GlobalSystemMediaTransportControlsSessionPlaybackStatus status) => status switch
    {
        GlobalSystemMediaTransportControlsSessionPlaybackStatus.Closed => PlaybackStatus.Closed,
        GlobalSystemMediaTransportControlsSessionPlaybackStatus.Opened => PlaybackStatus.Opened,
        GlobalSystemMediaTransportControlsSessionPlaybackStatus.Changing => PlaybackStatus.Changing,
        GlobalSystemMediaTransportControlsSessionPlaybackStatus.Stopped => PlaybackStatus.Stopped,
        GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing => PlaybackStatus.Playing,
        GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused => PlaybackStatus.Paused,
        _ => PlaybackStatus.Closed,
    };

    private static async Task<(byte[]? Bytes, string Key)> ReadArtworkAsync(
        GlobalSystemMediaTransportControlsSession session,
        CancellationToken cancellationToken)
    {
        var props = await session.TryGetMediaPropertiesAsync().AsTask(cancellationToken).ConfigureAwait(false);
        var reference = props?.Thumbnail;
        if (reference is null)
        {
            return (null, string.Empty);
        }

        var key = $"{session.SourceAppUserModelId}|{props!.Title}|{props.Artist}";

        using var stream = await reference.OpenReadAsync().AsTask(cancellationToken).ConfigureAwait(false);
        if (stream is null || stream.Size == 0 || stream.Size > MaxArtworkBytes)
        {
            return (null, key);
        }

        using var reader = new DataReader(stream.GetInputStreamAt(0));
        await reader.LoadAsync((uint)stream.Size).AsTask(cancellationToken).ConfigureAwait(false);
        var bytes = new byte[stream.Size];
        reader.ReadBytes(bytes);

        if (bytes.Length > 24 && bytes[0] == 0x89 && bytes[1] == (byte)'P' && bytes[2] == (byte)'N' && bytes[3] == (byte)'G')
        {
            return (bytes, key);
        }

        // 部分播放器返回 BMP/图标格式；尝试转成 PNG 再交给 WPF。
        var converted = TryConvertToPng(bytes);
        return (converted ?? bytes, key);
    }

    private static byte[]? TryConvertToPng(byte[] raw)
    {
        if (raw.Length < 14 || raw[0] != (byte)'B' || raw[1] != (byte)'M')
        {
            return null;
        }

        try
        {
            using var ms = new MemoryStream(raw);
            using var bitmap = new System.Drawing.Bitmap(ms);
            using var output = new MemoryStream();
            bitmap.Save(output, System.Drawing.Imaging.ImageFormat.Png);
            return output.ToArray();
        }
        catch
        {
            return null;
        }
    }
}
