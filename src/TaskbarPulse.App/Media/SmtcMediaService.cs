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

            var session = PickSession(manager);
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
            return manager is null ? null : PickSession(manager);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// 挑一个"该显示"的会话。
    ///
    /// 不能只用 <c>GetCurrentSession()</c>：它给的是**最近一次操作过的**会话。
    /// 用户开着网易云听歌、又切到浏览器看视频时，当前会话会停在浏览器上，
    /// 本地播放器就永远轮不到显示 —— 表现就是"网页里的能认出来，本地的认不出来"。
    /// 所以这里优先要"正在播放"的那一个，其次才退回系统给的当前会话。
    /// </summary>
    private static GlobalSystemMediaTransportControlsSession? PickSession(
        GlobalSystemMediaTransportControlsSessionManager manager)
    {
        GlobalSystemMediaTransportControlsSession? current = null;
        GlobalSystemMediaTransportControlsSession? playing = null;

        try
        {
            current = manager.GetCurrentSession();
            foreach (var session in manager.GetSessions())
            {
                if (session is null)
                {
                    continue;
                }

                var info = session.GetPlaybackInfo();
                var status = info?.PlaybackStatus;
                if (status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                {
                    playing = session;
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"枚举媒体会话失败：{ex.Message}");
        }

        return playing ?? current;
    }

    /// <summary>诊断用：把所有媒体会话的原始信息倒出来，方便在别人的机器上排查"认不出播放器"。</summary>
    public static string DescribeSessions()
    {
        var builder = new StringBuilder();
        try
        {
            var manager = GlobalSystemMediaTransportControlsSessionManager.RequestAsync().GetAwaiter().GetResult();
            var sessions = manager.GetSessions();
            builder.AppendLine($"媒体会话数：{sessions.Count}");
            var chosen = PickSession(manager);
            builder.AppendLine($"选中会话：{(chosen is null ? "(无)" : chosen.SourceAppUserModelId)}");
            builder.AppendLine();

            foreach (var session in sessions)
            {
                var id = session.SourceAppUserModelId;
                var info = session.GetPlaybackInfo();
                var timeline = session.GetTimelineProperties();
                var title = "(读不到)";
                var artist = string.Empty;
                try
                {
                    var props = session.TryGetMediaPropertiesAsync().GetAwaiter().GetResult();
                    title = props?.Title ?? string.Empty;
                    artist = props?.Artist ?? string.Empty;
                }
                catch (Exception ex)
                {
                    title = $"(异常: {ex.Message})";
                }

                builder.AppendLine($"[{id}]");
                builder.AppendLine($"  状态：{info?.PlaybackStatus}");
                builder.AppendLine($"  标题：{title}");
                builder.AppendLine($"  艺人：{artist}");
                builder.AppendLine($"  时长：{timeline?.EndTime - timeline?.StartTime}");
                builder.AppendLine($"  位置：{timeline?.Position}");
                builder.AppendLine($"  可控制：播放/暂停={info?.Controls?.IsPlayPauseToggleEnabled} 下一个={info?.Controls?.IsNextEnabled} 上一个={info?.Controls?.IsPreviousEnabled}");
                builder.AppendLine();
            }

            if (sessions.Count == 0)
            {
                builder.AppendLine("一个会话都没有：播放器没注册 SMTC，或者当前用户会话里没有正在播放的内容。");
            }
        }
        catch (Exception ex)
        {
            builder.AppendLine($"枚举失败：{ex}");
        }

        return builder.ToString();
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
