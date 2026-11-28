using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace TaskbarPulse.Agents;

/// <summary>
/// 监听「AI 助手完成对话」事件的收件箱。
///
/// 约定（详见仓库 docs/agent-events.md）：
/// 任何程序把 <see cref="AgentEventFile"/> 形状的 json 写进
/// `%LOCALAPPDATA%\TaskbarPulse\inbox\*.json`，
/// TaskbarPulse 在 1 秒内读到、推给 UI、然后把文件删掉。
///
/// 为什么要「收件箱目录 + 轮询」而不是命名管道 / 共享内存 / WinRT 事件：
/// 1. 谁都能写：PowerShell、Python、Node、Go、C# 都是写个文件；
/// 2. 不依赖 TaskbarPulse 常驻：助手写完文件就退出也不会丢；
/// 3. 不会卡住生产者：文件系统写入没有「对方没启动」的错误；
/// 4. 可调试：出事时目录里还留着文件，能直接看内容。
/// 轮询 1 秒对一个「任务完成才触发一次」的事件流来说成本可以忽略。
/// </summary>
public sealed class AgentInbox : IDisposable
{
    private readonly FileSystemWatcher? _watcher;
    private readonly Timer _timer;
    private readonly HashSet<string> _seen = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _gate = new();
    private bool _disposed;

    public AgentInbox(string? directory = null)
    {
        Directory = directory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "TaskbarPulse",
            "inbox");

        try
        {
            System.IO.Directory.CreateDirectory(Directory);
        }
        catch (Exception ex)
        {
            Log.Warn($"创建事件收件箱失败：{ex.Message}");
        }

        // 定时器是主力：FileSystemWatcher 在有些环境（网络盘、被安全软件拦）会丢事件。
        _timer = new Timer(_ => Pump(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));

        try
        {
            _watcher = new FileSystemWatcher(Directory, "*.json")
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite,
                EnableRaisingEvents = true,
            };
            _watcher.Created += (_, _) => Pump();
            _watcher.Changed += (_, _) => Pump();
            _watcher.Renamed += (_, _) => Pump();
        }
        catch (Exception ex)
        {
            Log.Warn($"监听事件目录失败（退回轮询）：{ex.Message}");
        }
    }

    /// <summary>收件箱所在目录。</summary>
    public string Directory { get; }

    /// <summary>读到一条事件时触发（在后台线程上）。</summary>
    public event EventHandler<AgentEvent>? EventReceived;

    /// <summary>供外部手动投递一条事件（例如测试）。</summary>
    public void Raise(AgentEvent evt) => EventReceived?.Invoke(this, evt);

    private void Pump()
    {
        if (_disposed)
        {
            return;
        }

        IEnumerable<string> files;
        try
        {
            files = System.IO.Directory.EnumerateFiles(Directory, "*.json").ToList();
        }
        catch (Exception ex)
        {
            Log.Debug($"枚举事件目录失败：{ex.Message}");
            return;
        }

        foreach (var file in files)
        {
            lock (_gate)
            {
                if (!_seen.Add(file))
                {
                    continue;
                }
            }

            if (TryRead(file, out var events))
            {
                foreach (var evt in events)
                {
                    // 完成通知是「一次性」的：读到就删，避免重复提醒。
                    try
                    {
                        File.Delete(file);
                    }
                    catch (Exception ex)
                    {
                        Log.Debug($"删除事件文件失败：{ex.Message}");
                    }

                    EventReceived?.Invoke(this, evt);
                }
            }
            else
            {
                _seen.Remove(file);
            }
        }
    }

    private static bool TryRead(string path, out List<AgentEvent> events)
    {
        events = [];
        try
        {
            // 生产者可能正写到一半，用 FileShare.ReadWrite 打开，读失败就等下一轮。
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            var text = reader.ReadToEnd();
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            var root = JsonDocument.Parse(text).RootElement;
            var parsed = root.ValueKind switch
            {
                JsonValueKind.Array => JsonSerializer.Deserialize(root.GetRawText(), AgentEventJsonContext.Default.ListAgentEvent),
                JsonValueKind.Object when root.TryGetProperty("events", out _) =>
                    JsonSerializer.Deserialize(root.GetRawText(), AgentEventJsonContext.Default.AgentEventFile)?.Events,
                _ => [JsonSerializer.Deserialize(root.GetRawText(), AgentEventJsonContext.Default.AgentEvent)!],
            };

            if (parsed is null)
            {
                return false;
            }

            foreach (var evt in parsed)
            {
                if (evt is not null)
                {
                    events.Add(evt);
                }
            }

            return events.Count > 0;
        }
        catch (JsonException ex)
        {
            Log.Warn($"事件文件格式不对（{Path.GetFileName(path)}）：{ex.Message}");
            return false;
        }
        catch (Exception ex)
        {
            Log.Debug($"读事件文件失败：{ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// 把一条事件「怼」到收件箱里。给本机其它程序（尤其是 dsh 插件）用：
    /// 直接调这个静态方法就不需要自己管文件格式。
    /// </summary>
    public static string Enqueue(string directory, params AgentEvent[] events)
    {
        System.IO.Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"evt-{DateTime.Now:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}.json");
        var payload = new AgentEventFile { Events = [.. events], Producer = Environment.ProcessPath };
        var json = JsonSerializer.Serialize(payload, AgentEventJsonContext.Default.AgentEventFile);
        File.WriteAllText(path, json);
        return path;
    }

    /// <summary>打开收件箱目录（右键菜单里用）。</summary>
    public void OpenInExplorer()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{Directory}\"",
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Log.Warn($"打开事件目录失败：{ex.Message}");
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _timer.Dispose();
        if (_watcher is not null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Dispose();
        }
    }
}
