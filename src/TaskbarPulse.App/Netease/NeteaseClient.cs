using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace TaskbarPulse.Netease;

/// <summary>一次网易云接口调用的结果。</summary>
public sealed record NeteaseResult(bool Ok, int StatusCode, JsonElement? Body, string? Message)
{
    public static NeteaseResult Fail(string message) => new(false, 0, null, message);
}

/// <summary>
/// 网易云音乐 OpenAPI（NeteaseCloudMusicApi 兼容服务）的最小客户端。
/// 只做三件事：判定"这首歌是不是我红心的"、加/取消红心、点开网页版播放器。
/// </summary>
public sealed class NeteaseClient : IDisposable
{
    private readonly HttpClient _http;

    public NeteaseClient()
    {
        _http = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(3),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        })
        {
            Timeout = TimeSpan.FromSeconds(6),
        };
    }

    public static string NormalizeBaseUrl(string? raw)
    {
        var text = (raw ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return "http://127.0.0.1:3000";
        }

        if (!text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !text.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            text = "http://" + text;
        }

        return text.TrimEnd('/');
    }

    /// <summary>
    /// 网易云客户端的 SMTC 只暴露歌名/歌手（不带歌曲 ID），所以先用关键词搜索反查 ID。
    /// 返回第一个"歌名+歌手都对得上"的结果，宁可查不到也不误点别人的红心。
    /// </summary>
    public async Task<long> ResolveSongIdAsync(string baseUrl, string cookie, string title, string artist, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return 0;
        }

        var keyword = string.IsNullOrWhiteSpace(artist) ? title : $"{title} {artist}";
        var url = $"{NormalizeBaseUrl(baseUrl)}/search?keywords={Uri.EscapeDataString(keyword)}&limit=5&type=1" +
                  $"&timestamp={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";
        using var request = CreateRequest(url, cookie);
        var result = await SendAsync(request, ct).ConfigureAwait(false);
        if (!result.Ok || result.Body is not { } body)
        {
            return 0;
        }

        if (!body.TryGetProperty("result", out var search) ||
            !search.TryGetProperty("songs", out var songs) ||
            songs.ValueKind != JsonValueKind.Array)
        {
            return 0;
        }

        long fallback = 0;
        foreach (var song in songs.EnumerateArray())
        {
            if (!song.TryGetProperty("id", out var idElement) || !idElement.TryGetInt64(out var id))
            {
                continue;
            }

            var name = ReadString(song, "name");
            var nameMatches = name.Equals(title, StringComparison.OrdinalIgnoreCase);
            if (!nameMatches)
            {
                continue;
            }

            fallback = fallback == 0 ? id : fallback;
            if (string.IsNullOrWhiteSpace(artist))
            {
                return id;
            }

            if (song.TryGetProperty("artists", out var artists) && artists.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in artists.EnumerateArray())
                {
                    var artistName = ReadString(item, "name");
                    if (artistName.Contains(artist, StringComparison.OrdinalIgnoreCase) ||
                        artist.Contains(artistName, StringComparison.OrdinalIgnoreCase))
                    {
                        return id;
                    }
                }
            }
        }

        return fallback;
    }

    private static string ReadString(JsonElement element, string property)
        => element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    /// <summary>
    /// 从 SMTC 信息里解析网易云歌曲 ID。网易云客户端会把自己的歌曲 ID
    /// 塞进 Genres（形如 NCM-1234567），TrackKey 里也带着它，所以两处都试。
    /// </summary>
    public static long TryParseSongId(string? appId, string? trackKey)
    {
        foreach (var text in new[] { trackKey, appId })
        {
            if (string.IsNullOrEmpty(text))
            {
                continue;
            }

            foreach (var prefix in new[] { "NCM-", "netease-", "ncm-" })
            {
                var index = text.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
                if (index < 0)
                {
                    continue;
                }

                var start = index + prefix.Length;
                var end = start;
                while (end < text.Length && char.IsAsciiDigit(text[end]))
                {
                    end++;
                }

                if (end > start && long.TryParse(text.AsSpan(start, end - start), out var id) && id > 0)
                {
                    return id;
                }
            }
        }

        return 0;
    }

    /// <summary>查询接口是否可用（用于设置页的"测试连接"）。</summary>
    public async Task<NeteaseResult> PingAsync(string baseUrl, CancellationToken ct)
    {
        var builder = new UriBuilder(NormalizeBaseUrl(baseUrl) + "/");
        using var request = new HttpRequestMessage(HttpMethod.Get, builder.Uri);
        return await SendAsync(request, ct).ConfigureAwait(false);
    }

    /// <summary>判断该歌曲是否已在登录账号的"我喜欢的音乐"里。</summary>
    public async Task<NeteaseResult> IsLikedAsync(string baseUrl, string cookie, long songId, CancellationToken ct)
    {
        var url = $"{NormalizeBaseUrl(baseUrl)}/likelist?uid=&timestamp={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";
        using var request = CreateRequest(url, cookie);
        var result = await SendAsync(request, ct).ConfigureAwait(false);
        if (!result.Ok || result.Body is not { } body)
        {
            return result;
        }

        if (body.TryGetProperty("ids", out var ids) && ids.ValueKind == JsonValueKind.Array)
        {
            foreach (var id in ids.EnumerateArray())
            {
                if (id.ValueKind == JsonValueKind.Number && id.TryGetInt64(out var value) && value == songId)
                {
                    return result with { Message = "liked" };
                }
            }

            return result with { Message = "not-liked" };
        }

        return result with { Message = "unknown" };
    }

    /// <summary>加/取消红心，返回操作后的红心状态。</summary>
    public async Task<NeteaseResult> SetLikeAsync(string baseUrl, string cookie, long songId, bool like, CancellationToken ct)
    {
        var url = $"{NormalizeBaseUrl(baseUrl)}/like?id={songId}&like={(like ? "true" : "false")}" +
                  $"&timestamp={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";
        using var request = CreateRequest(url, cookie);
        var result = await SendAsync(request, ct).ConfigureAwait(false);
        if (result.Ok)
        {
            return result with { Message = like ? "liked" : "not-liked" };
        }

        return result;
    }

    private static HttpRequestMessage CreateRequest(string url, string cookie)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, new Uri(url));
        if (!string.IsNullOrWhiteSpace(cookie))
        {
            request.Headers.TryAddWithoutValidation("Cookie", cookie.Trim());
        }

        return request;
    }

    private async Task<NeteaseResult> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        try
        {
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            JsonElement? body = null;
            if (!string.IsNullOrWhiteSpace(text))
            {
                try
                {
                    using var document = JsonDocument.Parse(text);
                    body = document.RootElement.Clone();
                }
                catch (JsonException)
                {
                    // 非 JSON 响应（例如服务返回纯文本错误），保留状态码即可。
                }
            }

            var code = body is { } root && root.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.Number
                ? c.GetInt32()
                : (int)response.StatusCode;
            var ok = response.IsSuccessStatusCode && code is 200;
            return new NeteaseResult(ok, code, body, ok ? null : $"HTTP {(int)response.StatusCode} / code {code}");
        }
        catch (Exception ex)
        {
            return NeteaseResult.Fail(ex.GetType().Name + ": " + ex.Message);
        }
    }

    public void Dispose() => _http.Dispose();
}
