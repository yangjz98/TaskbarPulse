using System.Net;
using System.Net.Sockets;
using System.Text;

namespace TaskbarPulse.Agents;

/// <summary>
/// 「点通知 → 跳到具体会话」的跨进程接力。
///
/// 为什么需要它：跳会话这件事只有 DSH 的**渲染层**做得到（`uiWorkspace.openSession(id)`），
/// 而 TaskbarPulse 是独立进程。深链接 `dsh://session/&lt;id&gt;` 实测无效
/// （协议注册了，但桌面端不激活窗口、也不路由）。
///
/// 所以：TaskbarPulse 在这里挂一个极小的本机 HTTP 端点，DSH 的 client 侧插件轮询它，
/// 拿到 sessionId 后自己调 `openSession`。
///
/// 为什么手写 TCP 而不用 <see cref="HttpListener"/>：HttpListener 绑定
/// `http://127.0.0.1:&lt;port&gt;/` 在 Windows 上通常要 URLACL（管理员或 netsh http add urlacl），
/// 普通用户跑起来会 AccessDenied。裸 TcpListener 没有这个限制。
/// </summary>
public sealed class NavigateBridge : IDisposable
{
    public const int DefaultPort = 17891;

    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly object _gate = new();
    private readonly int _port;

    private string? _pendingSessionId;

    private Task? _loop;
    private bool _disposed;

    public NavigateBridge(int port = DefaultPort)
    {
        _port = port;
        _listener = new TcpListener(IPAddress.Loopback, port);
    }

    public bool IsRunning { get; private set; }

    public string Endpoint => $"http://127.0.0.1:{_port}/navigate/pending";

    /// <summary>开始监听。失败只记日志，不影响主程序。</summary>
    public bool Start()
    {
        if (IsRunning)
        {
            return true;
        }

        try
        {
            // 必须先开 SO_REUSEADDR 再 Start。
            // 否则「关掉 TaskbarPulse 再立刻启动」会 bind 失败：上一轮服务端关掉的连接
            // 还挂在 17891 上等 TIME_WAIT（Windows 默认约 2 分钟），
            // 表现是日志里一句「只允许使用一次」然后跳转功能静默失效。
            _listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _listener.Start();
            _loop = Task.Run(() => AcceptLoopAsync(_cts.Token));
            IsRunning = true;
            Log.Info($"导航桥已启动：{Endpoint}");
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn($"导航桥启动失败（端口 {_port}）：{ex.Message}");
            return false;
        }
    }

    /// <summary>排队一个待跳转的会话。DSH 的 client 侧下一次轮询会取走它。</summary>
    public void Request(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return;
        }

        lock (_gate)
        {
            _pendingSessionId = sessionId.Trim();
        }

        Log.Info($"已排队跳转请求：session={sessionId}");
    }

    private string? TakePending()
    {
        lock (_gate)
        {
            var id = _pendingSessionId;
            _pendingSessionId = null;
            return id;
        }
    }

    private async Task AcceptLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                Log.Debug($"导航桥 accept 失败：{ex.Message}");
                continue;
            }

            _ = Task.Run(() => HandleAsync(client, token), CancellationToken.None);
        }
    }

    private async Task HandleAsync(TcpClient client, CancellationToken token)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = 3000;
                using var stream = client.GetStream();

                var request = await ReadRequestLineAsync(stream, token).ConfigureAwait(false);
                if (request is null)
                {
                    return;
                }

                // 只需要处理两个端点；其它路径一律 404，避免被当成通用服务。
                //   GET  /navigate/pending            取走待跳转的会话（DSH 渲染层轮询）
                //   POST /navigate?sessionId=<id>     入队一个跳转（调试 / 其它生产者）
                //   GET  /navigate/hello              DSH 渲染层自报家门（诊断用心跳）
                var isPending = request.Contains("/navigate/pending", StringComparison.OrdinalIgnoreCase);
                var isHello = request.Contains("/navigate/hello", StringComparison.OrdinalIgnoreCase);
                var isQueue = request.Contains("/navigate?", StringComparison.OrdinalIgnoreCase) ||
                              request.Contains("/navigate ", StringComparison.OrdinalIgnoreCase);

                string body;
                string status;

                if (isPending)
                {
                    var session = TakePending();
                    if (session is not null)
                    {
                        Log.Info($"DSH 取走了跳转请求：session={session}");
                    }

                    body = $"{{\"sessionId\":{(session is null ? "null" : $"\"{session}\"")},\"source\":\"TaskbarPulse\"}}";
                    status = "200 OK";
                }
                else if (isHello)
                {
                    // 两级心跳，只在页面加载/插件 apply 时各来一次，不是每次轮询，
                    // 所以不去重 —— 去重会让「DSH 重启后有没有重新连上」看不出来。
                    var stage = request.Contains("stage=apply", StringComparison.OrdinalIgnoreCase) ? "apply" : "module";
                    Log.Info(stage == "apply"
                        ? "DSH 渲染层已连上导航桥（client 半 apply 已执行）"
                        : "DSH 渲染层已加载 client bundle（模块已求值，等待 apply）");

                    body = "{\"ok\":true}";
                    status = "200 OK";
                }
                else if (isQueue)
                {
                    var queued = ExtractSessionId(request);
                    if (string.IsNullOrWhiteSpace(queued))
                    {
                        body = "{\"error\":\"missing sessionId\"}";
                        status = "400 Bad Request";
                    }
                    else
                    {
                        Request(queued);
                        body = "{\"ok\":true}";
                        status = "200 OK";
                    }
                }
                else
                {
                    body = "{\"error\":\"not found\"}";
                    status = "404 Not Found";
                }

                await WriteResponseAsync(stream, status, body, token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Debug($"导航桥处理请求失败：{ex.Message}");
            }
        }
    }

    /// <summary>从请求行（或紧随其后的头）里取出 sessionId 查询参数。</summary>
    private static string? ExtractSessionId(string requestLine)
    {
        const string marker = "sessionId=";
        var at = requestLine.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (at < 0)
        {
            return null;
        }

        var rest = requestLine[(at + marker.Length)..];
        var end = rest.IndexOfAny(['&', ' ', '\r', '\n']);
        if (end >= 0)
        {
            rest = rest[..end];
        }

        return Uri.UnescapeDataString(rest.Trim());
    }

    /// <summary>读到第一行就够（只看方法+路径），HTTP 头其余部分丢弃。</summary>
    private static async Task<string?> ReadRequestLineAsync(NetworkStream stream, CancellationToken token)
    {
        var buffer = new byte[1024];
        var read = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
        if (read <= 0)
        {
            return null;
        }

        var text = Encoding.ASCII.GetString(buffer, 0, read);
        var newline = text.IndexOf('\r');
        return newline > 0 ? text[..newline] : text;
    }

    private static async Task WriteResponseAsync(
        NetworkStream stream,
        string status,
        string body,
        CancellationToken token)
    {
        var payload = Encoding.UTF8.GetBytes(body);
        var header =
            $"HTTP/1.1 {status}\r\n" +
            "Content-Type: application/json; charset=utf-8\r\n" +
            // DSH 渲染层是跨源访问（页面不在这个端口），必须放行。
            "Access-Control-Allow-Origin: *\r\n" +
            "Access-Control-Allow-Methods: GET, OPTIONS\r\n" +
            "Cache-Control: no-store\r\n" +
            $"Content-Length: {payload.Length}\r\n" +
            "Connection: close\r\n\r\n";

        await stream.WriteAsync(Encoding.ASCII.GetBytes(header), token).ConfigureAwait(false);
        await stream.WriteAsync(payload, token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        IsRunning = false;

        try
        {
            _cts.Cancel();
        }
        catch
        {
            // 取消本身失败无所谓，下面还要停监听。
        }

        try
        {
            _listener.Stop();
        }
        catch
        {
            // 已经停了。
        }

        _cts.Dispose();
    }
}
