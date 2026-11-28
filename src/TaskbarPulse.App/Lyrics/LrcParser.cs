using Microsoft.International.Converters.TraditionalChineseToSimplifiedConverter;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace TaskbarPulse.Lyrics;

/// <summary>一行歌词（已带翻译时 Translation 非空）。</summary>
public sealed record LyricLine(TimeSpan Timestamp, string Text, string? Translation = null);

/// <summary>一整首歌的歌词。</summary>
public sealed class LyricDocument
{
    public LyricDocument(IReadOnlyList<LyricLine> lines, string source)
    {
        Lines = lines;
        Source = source;
    }

    public IReadOnlyList<LyricLine> Lines { get; }

    /// <summary>来源标签（本地 / 网易云 / 酷狗 / LRCLIB…），显示在悬停提示里。</summary>
    public string Source { get; }

    public bool IsEmpty => Lines.Count == 0;

    /// <summary>找当前时间应该显示的那一行；返回 -1 表示还没开始。</summary>
    public int IndexAt(TimeSpan position)
    {
        var low = 0;
        var high = Lines.Count - 1;
        var found = -1;
        while (low <= high)
        {
            var mid = (low + high) / 2;
            if (Lines[mid].Timestamp <= position)
            {
                found = mid;
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        return found;
    }

    /// <summary>当前行文本，没有就返回空串。</summary>
    public string TextAt(TimeSpan position)
    {
        var index = IndexAt(position);
        return index < 0 ? string.Empty : Lines[index].Text;
    }
}

/// <summary>
/// LRC 解析器。
///
/// 兼容的写法（都是现实中真会遇到的）：
/// - 标准 `[mm:ss.xx]词`
/// - 一行多个时间戳 `[00:12.00][01:30.00]词`
/// - 开场 `[ti:] [ar:] [offset:]` 头信息，offset 会整体平移
/// - 同一时间点重复两行 = 原词 + 翻译
/// - 增强型逐字时间 `<00:12.34>`（解析时剥掉，只保留整行）
/// - UTF-8 / UTF-8 BOM / GBK 三种编码
/// </summary>
public static class LrcParser
{
    private static readonly Regex TimestampRegex = new(
        @"\[(\d+):(\d+)(?:[\.:](\d{1,3}))?\]",
        RegexOptions.Compiled);

    private static readonly Regex OffsetRegex = new(
        @"\[offset\s*:\s*(?<value>[+-]?\d+)\]",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex InlineTagRegex = new(@"<[^>]+>", RegexOptions.Compiled);

    /// <summary>开头的「作词 / 作曲」这类制作名单，通常不是歌词。</summary>
    private static readonly Regex CreditRegex = new(
        @"^\s*(作词|作曲|编曲|词|曲|混音|制作人|吉他|贝斯|鼓|和声|录音|母带|监制|"
        + @"Composer|Lyricist|Lyrics?|Music|Arranger|Producer|Written\s+by|Composed\s+by)\s*[:：]",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    static LrcParser()
    {
        // GBK 需要注册代码页（.NET Core 起默认不带）。
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static LyricDocument Parse(string raw, string source)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return new LyricDocument([], source);
        }

        var offsetMs = 0;
        var offsetMatch = OffsetRegex.Match(raw);
        if (offsetMatch.Success &&
            int.TryParse(offsetMatch.Groups["value"].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed))
        {
            offsetMs = parsed;
        }

        var raw2 = new List<(TimeSpan Timestamp, string Text)>();
        foreach (var line in raw.Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries))
        {
            var matches = TimestampRegex.Matches(line);
            if (matches.Count == 0)
            {
                continue;
            }

            var textStart = matches[^1].Index + matches[^1].Length;
            var text = CleanText(textStart < line.Length ? line[textStart..] : string.Empty);
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            foreach (Match match in matches)
            {
                var timestamp = ParseTimestamp(match);
                if (offsetMs != 0)
                {
                    timestamp += TimeSpan.FromMilliseconds(offsetMs);
                }

                if (timestamp < TimeSpan.Zero)
                {
                    timestamp = TimeSpan.Zero;
                }

                // 前 5 秒的制作名单不要（「作词 : 某某」之类）。
                if (timestamp <= TimeSpan.FromSeconds(5) && CreditRegex.IsMatch(text))
                {
                    continue;
                }

                raw2.Add((timestamp, text));
            }
        }

        // 同一时间点出现两行 → 第一行原词、第二行翻译。
        var lines = raw2
            .Select((line, index) => (line, index))
            .GroupBy(x => x.line.Timestamp)
            .OrderBy(group => group.Key)
            .Select(group =>
            {
                var ordered = group.OrderBy(x => x.index).Select(x => x.line).ToList();
                var primary = ordered[0];
                return ordered.Count > 1
                    ? new LyricLine(primary.Timestamp, primary.Text, ordered[1].Text)
                    : new LyricLine(primary.Timestamp, primary.Text);
            })
            .Where(line => !string.IsNullOrWhiteSpace(line.Text))
            .ToList();

        return new LyricDocument(lines.Select(ToSimplified).ToList(), source);
    }

    /// <summary>
    /// 把一条歌词从繁体转成简体。
    ///
    /// 为什么放在解析层而不是显示层：网易云和 QQ 音乐的歌词库大量是港台版的繁体，
    /// 同一首歌（比如《等待》）在它们的库里就是繁体。用户界面全是简体，
    /// 歌词却跳成「等待」→「等待」这种字形不一致，很割裂。
    /// 在这里统一转一次，后面所有消费方（面板、气泡、以后的悬浮歌词）拿到的都是简体。
    ///
    /// 转换失败（比如整行是日文/韩文/纯符号）时原样返回，绝不因为转换把歌词弄丢。
    /// </summary>
    private static LyricLine ToSimplified(LyricLine line)
    {
        var text = Simplify(line.Text);
        var translation = string.IsNullOrEmpty(line.Translation) ? line.Translation : Simplify(line.Translation);

        return ReferenceEquals(text, line.Text) && ReferenceEquals(translation, line.Translation)
            ? line
            : new LyricLine(line.Timestamp, text, translation);
    }

    private static string Simplify(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || !ContainsTraditional(text))
        {
            return text;
        }

        try
        {
            return ChineseConverter.Convert(text, ChineseConversionDirection.TraditionalToSimplified);
        }
        catch (Exception ex)
        {
            Log.Debug($"繁体转简体失败：{ex.Message}");
            return text;
        }
    }

    /// <summary>
    /// 快速判定：这一行里有没有「常见且只存在于繁体」的字。
    /// 全量扫描整张对照表对歌词这种高频调用太重，先用高频字做预筛，
    /// 命中才走完整转换。这里挑的是歌词里出现率最高的那批。
    /// </summary>
    private static bool ContainsTraditional(string text)
    {
        foreach (var ch in text)
        {
            if (TraditionalMarkers.Contains(ch))
            {
                return true;
            }
        }

        return false;
    }

    private const string TraditionalMarkers =
        "這們個來時說會對開關現實體點麼為與過還發經應該無處覺讓從裡邊遠樣條價問麼題" +
        "區門間東車馬鳥魚雲電長門飛龍見貝頁風華萬書寫畫語讀認識請謝誰歡樂愛戀記憶" +
        "變化狀態標準確當經過歷願頭頂蓋臉頰頸項腦鬢髮須鬍髭貌顏題願顫顧顫髒髒體";

    /// <summary>按 UTF-8(BOM) → GBK → UTF-8 的降级顺序解码。</summary>
    public static string DecodeText(byte[] bytes)
    {
        var span = bytes.AsSpan();
        if (span.Length >= 3 && span[0] == 0xEF && span[1] == 0xBB && span[2] == 0xBF)
        {
            span = span[3..];
        }

        try
        {
            return new UTF8Encoding(false, true).GetString(span);
        }
        catch (DecoderFallbackException)
        {
            try
            {
                return Encoding.GetEncoding(936).GetString(span);
            }
            catch
            {
                return Encoding.UTF8.GetString(span);
            }
        }
    }

    private static TimeSpan ParseTimestamp(Match match)
    {
        var minutes = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        var seconds = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        var fraction = match.Groups[3].Value;
        var milliseconds = fraction.Length switch
        {
            0 => 0,
            1 => int.Parse(fraction, CultureInfo.InvariantCulture) * 100,
            2 => int.Parse(fraction, CultureInfo.InvariantCulture) * 10,
            _ => int.Parse(fraction[..3], CultureInfo.InvariantCulture),
        };

        return new TimeSpan(0, 0, minutes, seconds, milliseconds);
    }

    private static string CleanText(string text) => InlineTagRegex.Replace(text, string.Empty).Trim();
}
