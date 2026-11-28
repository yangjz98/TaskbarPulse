using System.Text.Json;
using System.Text.Json.Serialization;

namespace TaskbarPulse.Agents;

/// <summary>一条「某个 AI 助手把活干完了」的事件。</summary>
public sealed record AgentEvent
{
    /// <summary>事件来源（dsh / chatgpt / doubao …）。</summary>
    public string Source { get; init; } = "dsh";

    /// <summary>展示用的来源名称（DeepSeek Harness、ChatGPT…）。</summary>
    public string SourceLabel { get; init; } = "AI 助手";

    /// <summary>会话标题或任务名。</summary>
    public string Title { get; init; } = string.Empty;

    /// <summary>一句话摘要。</summary>
    public string Summary { get; init; } = string.Empty;

    /// <summary>完成时的结果：success / error / cancelled。</summary>
    public string Status { get; init; } = "success";

    /// <summary>会话 ID（点开时要定位到它）。</summary>
    public string? SessionId { get; init; }

    /// <summary>可点击打开的链接（深链接、网页、文件路径都行）。</summary>
    public string? Link { get; init; }

    /// <summary>来源进程名，用于「点一下就把那个窗口切到前面」。</summary>
    public string? ProcessName { get; init; }

    public string? WorkingDirectory { get; init; }

    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.Now;

    /// <summary>去重用的键：同一会话的同一件事只提醒一次。</summary>
    public string DedupeKey => $"{Source}|{SessionId}|{Title}|{Timestamp:yyyyMMddHHmmss}";

    /// <summary>状态对应的图标字符。</summary>
    public string Glyph => Status switch
    {
        "error" => "\u2715",
        "cancelled" => "\u2013",
        _ => "\u2713",
    };

    public bool IsError => string.Equals(Status, "error", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 气泡副标题：把状态和摘要拼成一句人话。
    ///
    /// 摘要全部由生产者写（"本轮已完成"/"已中止"/"被中断"…），
    /// 所以这里只在状态是 error / cancelled 且摘要没有自带前缀时补一个词，
    /// 避免出现「已中止 · 已中止」这种重影。
    /// </summary>
    public string Subtitle
    {
        get
        {
            var source = string.IsNullOrWhiteSpace(SourceLabel) ? Source : SourceLabel;
            string label = Status.ToLowerInvariant() switch
            {
                "error" => "出错了",
                "cancelled" => "已取消",
                _ => "已完成",
            };

            if (string.IsNullOrWhiteSpace(Summary))
            {
                return $"{source} · {label} · 点击查看";
            }

            // 摘要本身就是状态词时不重复。
            if (Summary.Contains(label, StringComparison.Ordinal))
            {
                return $"{source} · {Summary}";
            }

            return $"{source} · {label} · {Summary}";
        }
    }
}

/// <summary>
/// 落盘到磁盘的事件文件格式。
///
/// 用「文件」而不是「插件/管道」作为跨进程通道，是因为：
/// 任何语言、任何权限级别都能写一个 json 文件；
/// 写文件不需要被通知方常驻，也不会因为对方没启动就报错；
/// 装了客户端的人加一个脚本就能接入，不用改 TaskbarPulse 的代码。
/// </summary>
public sealed class AgentEventFile
{
    /// <summary>事件列表（允许一次写多条，方便批量补发）。</summary>
    public List<AgentEvent> Events { get; set; } = [];

    /// <summary>写文件的程序名，日志里用。</summary>
    public string? Producer { get; set; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AgentEventFile))]
[JsonSerializable(typeof(AgentEvent))]
internal partial class AgentEventJsonContext : JsonSerializerContext
{
}
