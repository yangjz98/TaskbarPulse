using System.Diagnostics;
using System.IO;

namespace TaskbarPulse;

/// <summary>极简日志：写日志文件 + OutputDebugString。</summary>
public static class Log
{
    private static readonly object Gate = new();
    private static string? _filePath;

    public static string Directory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "TaskbarPulse",
        "logs");

    public static bool Verbose { get; set; }

    public static void Initialize()
    {
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            _filePath = Path.Combine(Directory, $"app-{DateTime.Now:yyyyMMdd}.log");
        }
        catch
        {
            _filePath = null;
        }
    }

    public static void Info(string message) => Write("INFO", message);

    public static void Warn(string message) => Write("WARN", message);

    public static void Error(string message) => Write("ERR ", message);

    public static void Debug(string message)
    {
        if (Verbose)
        {
            Write("DBG ", message);
        }
    }

    private static void Write(string level, string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss.fff}] {level} {message}";
        System.Diagnostics.Debug.WriteLine(line);
        if (_filePath is null)
        {
            return;
        }

        try
        {
            lock (Gate)
            {
                File.AppendAllText(_filePath, line + Environment.NewLine);
            }
        }
        catch
        {
            // 日志失败不应影响主流程。
        }
    }
}
