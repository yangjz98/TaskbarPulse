using System.IO;
using System.Text.Json;

namespace TaskbarPulse.Settings;

/// <summary>负责 settings.json 的读写、备份与变更通知。</summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    public SettingsStore(string? directory = null)
    {
        Directory = directory ?? DefaultDirectory;
        FilePath = Path.Combine(Directory, "settings.json");
    }

    public static string DefaultDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "TaskbarPulse");

    public string Directory { get; }

    public string FilePath { get; }

    public AppSettings Current { get; private set; } = new();

    public event EventHandler<AppSettings>? Changed;

    /// <summary>从磁盘读取设置，文件不存在或损坏时回落到默认值。</summary>
    public AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var json = File.ReadAllText(FilePath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, Options);
                if (loaded is not null)
                {
                    Current = Normalize(loaded);
                    return Current;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            Log.Warn($"读取设置失败，使用默认值：{ex.Message}");
            TryBackupBrokenFile();
        }

        // 首次运行（或设置文件损坏）时立刻落盘一份默认设置，
        // 这样用户能在 %APPDATA%\TaskbarPulse\settings.json 里直接看到并手改。
        Current = Normalize(new AppSettings());
        if (!File.Exists(FilePath))
        {
            Save(Current);
        }

        return Current;
    }

    /// <summary>把设置写回磁盘（原子写入）。</summary>
    public void Save(AppSettings settings)
    {
        Current = Normalize(settings);
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            var json = JsonSerializer.Serialize(Current, Options);
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"保存设置失败：{ex.Message}");
        }

        Changed?.Invoke(this, Current);
    }

    /// <summary>把外部修改合并进来并保存。</summary>
    public void Update(Action<AppSettings> mutate)
    {
        var next = Current.Clone();
        mutate(next);
        Save(next);
    }

    private static AppSettings Normalize(AppSettings settings)
    {
        settings.PanelWidth = Math.Clamp(settings.PanelWidth, 160, 900);
        settings.ThicknessRatio = Math.Clamp(settings.ThicknessRatio, 0.5, 1.0);
        settings.CoverCornerRadius = Math.Clamp(settings.CoverCornerRadius, 0, 24);
        settings.ScrollSpeed = Math.Clamp(settings.ScrollSpeed, 0.1, 4);
        settings.IgnoredApps ??= [];
        settings.Netease ??= new NeteaseSettings();
        settings.Netease.ApiBaseUrl = (settings.Netease.ApiBaseUrl ?? string.Empty).TrimEnd('/');
        settings.AccentColor = string.IsNullOrWhiteSpace(settings.AccentColor) ? AppSettings.DefaultAccent : settings.AccentColor;
        return settings;
    }

    private void TryBackupBrokenFile()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var backup = Path.Combine(Directory, $"settings.broken-{DateTime.Now:yyyyMMddHHmmss}.json");
                File.Copy(FilePath, backup, overwrite: true);
            }
        }
        catch
        {
            // 备份失败不影响主流程。
        }
    }
}
