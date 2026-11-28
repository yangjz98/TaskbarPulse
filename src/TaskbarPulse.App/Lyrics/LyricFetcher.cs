using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using TaskbarPulse.Settings;

namespace TaskbarPulse.Lyrics;

/// <summary>
/// 歌词抓取：本地文件优先，其次联网（LRCLIB 免登录、酷狗搜索接口）。
///
/// 为什么不用网易云接口：那需要本机跑 NeteaseCloudMusicApi 且要登录 cookie，
/// 而歌词这件事不该让用户先配一堆东西。LRCLIB 完全免费、无需凭据，先走它；
/// 找不到再试酷狗（中文曲库更全）。两条路都失败就安静地不显示，不影响播放面板。
/// </summary>
public sealed class LyricFetcher : IDisposable
{
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(30);

    private readonly HttpClient _http;
    private readonly Dictionary<string, (LyricDocument Document, DateTimeOffset At)> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    public LyricFetcher()
    {
        _http = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(4),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        })
        {
            Timeout = TimeSpan.FromSeconds(4),
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("TaskbarPulse/0.3 (+https://github.com/yangjz98/TaskbarPulse)");
    }

    /// <summary>
    /// 取一首歌的歌词。会先查内存缓存；同一首歌 30 分钟内只联网一次。
    /// </summary>
    public async Task<LyricDocument?> GetAsync(
        LyricRequest request,
        System.Threading.CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Title))
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(request.LocalDirectory))
        {
            var local = TryLoadLocal(request.LocalDirectory!, request);
            if (local is not null)
            {
                return local;
            }

            if (request.Source == Settings.LyricSource.Local)
            {
                return null;
            }
        }

        if (request.Source == Settings.LyricSource.Off)
        {
            return null;
        }

        var key = $"{request.Title}|{request.Artist}|{request.Album}|{request.Duration?.TotalSeconds:F0}";
        lock (_gate)
        {
            if (_cache.TryGetValue(key, out var cached) && DateTimeOffset.UtcNow - cached.At < CacheLifetime)
            {
                return cached.Document.IsEmpty ? null : cached.Document;
            }
        }

        LyricDocument? found = null;
        try
        {
            // 先用 Lyricify.Lyrics（TaskbarLyrics 同款库）：一次拿到 QQ/网易云/酷狗/LRCLIB 多源，
            // 并带艺人与时长匹配打分，比单点搜 URL 稳得多。
            found = await TryLyricifyAsync(request, cancellationToken).ConfigureAwait(false);
            found ??= await TryLrcLibAsync(request, cancellationToken).ConfigureAwait(false);
            found ??= await TryKugouAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or UriFormatException)
        {
            Log.Warn($"歌词获取失败：{ex.GetType().Name}: {ex.Message}");
        }

        var document = found ?? new LyricDocument([], "无");
        lock (_gate)
        {
            // 只有真拿到歌词才缓存；网络抖动导致的空结果不缓存，下一次轮询还能再试。
            if (!document.IsEmpty)
            {
                _cache[key] = (document, DateTimeOffset.UtcNow);
            }

            if (_cache.Count > 200)
            {
                foreach (var stale in _cache.Where(pair => DateTimeOffset.UtcNow - pair.Value.At > CacheLifetime).Select(pair => pair.Key).ToList())
                {
                    _cache.Remove(stale);
                }
            }
        }

        if (document.IsEmpty)
        {
            Log.Info($"没找到歌词：{request.Title} - {request.Artist}");
            return null;
        }

        Log.Info($"歌词已就绪（{document.Source}）：{request.Title}，{document.Lines.Count} 行");
        return document;
    }

    /// <summary>本地歌词目录里按「歌名 / 歌手 - 歌名 / 歌名 - 歌手」找 .lrc。</summary>
    private static LyricDocument? TryLoadLocal(string directory, LyricRequest request)
    {
        try
        {
            if (!Directory.Exists(directory))
            {
                return null;
            }

            var title = request.Title.Trim();
            var artist = request.Artist.Trim();
            var candidates = new List<string>
            {
                title,
                string.IsNullOrEmpty(artist) ? string.Empty : $"{artist} - {title}",
                string.IsNullOrEmpty(artist) ? string.Empty : $"{title} - {artist}",
                string.IsNullOrEmpty(artist) ? string.Empty : $"[{artist}] {title}",
            };

            foreach (var candidate in candidates.Where(c => !string.IsNullOrWhiteSpace(c)))
            {
                // 先精确匹配，再忽略前导曲目号匹配。
                foreach (var file in EnumerateLyrics(directory))
                {
                    var stem = Path.GetFileNameWithoutExtension(file);
                    if (stem.Equals(candidate, StringComparison.OrdinalIgnoreCase) ||
                        stem.EndsWith(" " + candidate, StringComparison.OrdinalIgnoreCase))
                    {
                        var raw = LrcParser.DecodeText(File.ReadAllBytes(file));
                        var document = LrcParser.Parse(raw, "本地");
                        if (!document.IsEmpty)
                        {
                            return document;
                        }
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log.Warn($"读本地歌词失败：{ex.Message}");
        }

        return null;
    }

    private static IEnumerable<string> EnumerateLyrics(string directory)
    {
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(directory, "*.lrc", SearchOption.TopDirectoryOnly);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            yield break;
        }

        foreach (var file in files)
        {
            yield return file;
        }
    }

    /// <summary>
    /// 带重试的 GET：这台机器上 TLS 会间歇性握手失败（同一 URL 前一刻失败、下一刻成功），
    /// 所以每个请求最多试 3 轮，失败之间退避一下。
    /// </summary>
    private async Task<HttpResponseMessage?> GetWithRetryAsync(string url, System.Threading.CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                var response = await _http.GetAsync(url, cancellationToken).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    return response;
                }

                response.Dispose();
                if ((int)response.StatusCode is 404 or 400)
                {
                    return null;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                Log.Debug($"[歌词] 第 {attempt + 1} 次请求失败：{ex.Message}");
            }

            await Task.Delay(150 * (attempt + 1), cancellationToken).ConfigureAwait(false);
        }

        return null;
    }

    /// <summary>
    /// 用 Lyricify.Lyrics 做多源歌词检索。它自带艺人/时长打分（MatchType）与
    /// LRC/QRC/KRC/YRC 解析，QQ 音乐的 QRC 还能给出逐字时间轴。
    /// 顺序按「中文曲库覆盖 + 免登录可用」排：网易云 → QQ → 酷狗 → LRCLIB。
    /// </summary>
    private async Task<LyricDocument?> TryLyricifyAsync(LyricRequest request, System.Threading.CancellationToken cancellationToken)
    {
        var metadata = new Lyricify.Lyrics.Models.TrackMetadata
        {
            Title = request.Title,
            Artist = request.Artist ?? string.Empty,
            Album = request.Album ?? string.Empty,
            DurationMs = request.Duration is { } duration ? (int)duration.TotalMilliseconds : null,
        };

        foreach (var searcher in new Lyricify.Lyrics.Searchers.Searcher[]
                 {
                     new Lyricify.Lyrics.Searchers.NeteaseSearcher(),
                     new Lyricify.Lyrics.Searchers.QQMusicSearcher(),
                     new Lyricify.Lyrics.Searchers.KugouSearcher(),
                     new Lyricify.Lyrics.Searchers.LRCLIBSearcher(),
                 })
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var match = await searcher.SearchForResult(metadata).ConfigureAwait(false);
                if (match is null)
                {
                    Log.Debug($"[歌词] {searcher.DisplayName} 没有匹配结果");
                    continue;
                }

                var raw = await FetchLyricTextAsync(searcher, match, cancellationToken).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }

                var document = LrcParser.Parse(raw!, searcher.DisplayName);
                if (!document.IsEmpty)
                {
                    Log.Info($"[歌词] {searcher.DisplayName} 命中：{match.Title} / {match.Artist}（{match.MatchType}）");
                    return document;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
            {
                Log.Debug($"[歌词] {searcher.DisplayName} 检索失败：{ex.GetType().Name}: {ex.Message}");
            }
        }

        return null;
    }

    private static async Task<string?> FetchLyricTextAsync(
        Lyricify.Lyrics.Searchers.Searcher searcher,
        Lyricify.Lyrics.Searchers.ISearchResult match,
        System.Threading.CancellationToken cancellationToken)
    {
        switch (searcher)
        {
            case Lyricify.Lyrics.Searchers.NeteaseSearcher when match is Lyricify.Lyrics.Searchers.NeteaseSearchResult netease:
            {
                var lyric = await Lyricify.Lyrics.Helpers.ProviderHelper.NeteaseApi.GetLyric(netease.Id).ConfigureAwait(false);
                return lyric?.Lrc?.Lyric;
            }

            case Lyricify.Lyrics.Searchers.QQMusicSearcher when match is Lyricify.Lyrics.Searchers.QQMusicSearchResult qq:
            {
                var lyric = await Lyricify.Lyrics.Helpers.ProviderHelper.QQMusicApi.GetLyric(qq.Id).ConfigureAwait(false);
                return lyric?.Lyric;
            }

            case Lyricify.Lyrics.Searchers.KugouSearcher when match is Lyricify.Lyrics.Searchers.KugouSearchResult:
            {
                // 酷狗候选访问码在 2024 年后被收紧，库里的接口拿不到可用 accessKey；
                // 直接跳到下面的自写酷狗通道。
                return null;
            }

            case Lyricify.Lyrics.Searchers.LRCLIBSearcher when match is Lyricify.Lyrics.Searchers.LRCLIBSearchResult lrcLib:
            {
                var lyric = await Lyricify.Lyrics.Helpers.ProviderHelper.LRCLIBApi.GetById(lrcLib.Id).ConfigureAwait(false);
                return lyric?.SyncedLyrics;
            }
        }

        return null;
    }

    private async Task<LyricDocument?> TryLrcLibAsync(LyricRequest request, System.Threading.CancellationToken cancellationToken)
    {
        Log.Info($"[歌词] 请求 LRCLIB：{request.Title} - {request.Artist}");
        var url = "https://lrclib.net/api/search?q=" + Uri.EscapeDataString(
            string.IsNullOrWhiteSpace(request.Artist) ? request.Title : $"{request.Title} {request.Artist}");

        using var response = await GetWithRetryAsync(url, cancellationToken).ConfigureAwait(false);
        if (response is null)
        {
            return null;
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        LyricDocument? best = null;
        foreach (var item in document.RootElement.EnumerateArray())
        {
            if (!item.TryGetProperty("syncedLyrics", out var synced) || synced.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var raw = synced.GetString();
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var title = ReadString(item, "trackName");
            var artist = ReadString(item, "artistName");

            // 标题必须对得上，否则宁可不显示（错歌词比没歌词更糟）。
            if (!Normalize(title).Contains(Normalize(request.Title), StringComparison.Ordinal) &&
                !Normalize(request.Title).Contains(Normalize(title), StringComparison.Ordinal))
            {
                continue;
            }

            var lyrics = LrcParser.Parse(raw, "LRCLIB");
            if (lyrics.IsEmpty)
            {
                continue;
            }

            var artistHit = Normalize(artist).Contains(Normalize(request.Artist), StringComparison.Ordinal);
            if (artistHit)
            {
                return lyrics;
            }

            best ??= lyrics;
        }

        return best;
    }

    private async Task<LyricDocument?> TryKugouAsync(LyricRequest request, System.Threading.CancellationToken cancellationToken)
    {
        var keyword = string.IsNullOrWhiteSpace(request.Artist)
            ? request.Title
            : $"{request.Title} - {request.Artist}";

        var searchUrl = "https://mobilecdn.kugou.com/api/v3/search/song?format=json&page=1&pagesize=5&keyword="
                        + Uri.EscapeDataString(keyword);

        using var searchResponse = await GetWithRetryAsync(searchUrl, cancellationToken).ConfigureAwait(false);
        if (searchResponse is null)
        {
            return null;
        }

        using var searchDocument = JsonDocument.Parse(await searchResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        if (!searchDocument.RootElement.TryGetProperty("data", out var data) ||
            !data.TryGetProperty("info", out var info) ||
            info.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var song in info.EnumerateArray())
        {
            var songName = ReadString(song, "songname");
            if (!Normalize(songName).Contains(Normalize(request.Title), StringComparison.Ordinal))
            {
                continue;
            }

            var hash = ReadString(song, "hash");
            if (string.IsNullOrEmpty(hash))
            {
                continue;
            }

            var lyricUrl = $"https://krcs.kugou.com/search?ver=1&man=yes&client=mobi&keyword=&duration=&hash={hash}";
            using var krcsResponse = await GetWithRetryAsync(lyricUrl, cancellationToken).ConfigureAwait(false);
            if (krcsResponse is null)
            {
                continue;
            }

            using var krcsDocument = JsonDocument.Parse(await krcsResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            if (!krcsDocument.RootElement.TryGetProperty("candidates", out var candidates) ||
                candidates.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var candidate in candidates.EnumerateArray())
            {
                var id = ReadString(candidate, "id");
                var accessKey = ReadString(candidate, "accesskey");
                if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(accessKey))
                {
                    continue;
                }

                var downloadUrl = $"https://krcs.kugou.com/download?ver=1&client=mobi&fmt=lrc&charset=utf8&id={id}&accesskey={accessKey}";
                using var downloadResponse = await GetWithRetryAsync(downloadUrl, cancellationToken).ConfigureAwait(false);
                if (downloadResponse is null)
                {
                    continue;
                }

                using var downloadDocument = JsonDocument.Parse(await downloadResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
                var base64 = ReadString(downloadDocument.RootElement, "content");
                if (string.IsNullOrWhiteSpace(base64))
                {
                    continue;
                }

                string raw;
                try
                {
                    raw = LrcParser.DecodeText(Convert.FromBase64String(base64));
                }
                catch (FormatException)
                {
                    continue;
                }

                var lyrics = LrcParser.Parse(raw, "酷狗");
                if (!lyrics.IsEmpty)
                {
                    return lyrics;
                }
            }
        }

        return null;
    }

    private static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var builder = new System.Text.StringBuilder(value.Length);
        foreach (var ch in value.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(ch))
            {
                builder.Append(ch);
            }
        }

        return builder.ToString();
    }

    private static string ReadString(JsonElement element, string property)
        => element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    public void Dispose() => _http.Dispose();
}

/// <summary>一次歌词请求需要的全部线索。</summary>
public sealed record LyricRequest(
    string Title,
    string Artist,
    string Album,
    TimeSpan? Duration,
    Settings.LyricSource Source,
    string LocalDirectory);
