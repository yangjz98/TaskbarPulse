using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace TaskbarPulse;

/// <summary>
/// 「卸载」这个动作本身。
///
/// 为什么不随安装包再塞一个 70 MB 级的卸载器进安装目录：发行包已经是自包含单文件，
/// 复制一份只为卸载一次不划算。这里由主程序自己收尾 —— 删快捷方式、删开机自启、
/// 删「应用和功能」里的登记项，最后用 cmd 延时把整个安装目录删掉
/// （自己删不掉自己，得让一个退出后还在跑的进程来做）。
///
/// 安装包把 UninstallString 指向 `TaskbarPulse.exe --uninstall`。
/// </summary>
internal static class Uninstaller
{
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\TaskbarPulse";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "TaskbarPulse";

    public static void Run(bool silent = false)
    {
        var dir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        Log.Info($"开始卸载：目录 {dir}（{(silent ? "静默" : "交互")}）");

        if (!silent)
        {
            var confirm = System.Windows.MessageBox.Show(
                "确定要卸载 TaskbarPulse 吗？\n\n" +
                "会删除程序目录、桌面和开始菜单的快捷方式，以及开机自启项。\n" +
                "你的设置与通知记录（%APPDATA%、%LOCALAPPDATA%）会保留。",
                "卸载 TaskbarPulse",
                System.Windows.MessageBoxButton.OKCancel,
                System.Windows.MessageBoxImage.Warning,
                System.Windows.MessageBoxResult.Cancel);

            if (confirm != System.Windows.MessageBoxResult.OK)
            {
                Log.Info("用户取消了卸载");
                return;
            }
        }

        // 先把别的实例关掉，否则 exe 被占用、目录删不干净。
        foreach (var process in Process.GetProcessesByName("TaskbarPulse"))
        {
            if (process.Id == Environment.ProcessId)
            {
                continue;
            }

            try
            {
                process.Kill();
                process.WaitForExit(3000);
            }
            catch (Exception ex)
            {
                Log.Warn($"结束进程 {process.Id} 失败：{ex.Message}");
            }
        }

        RemoveShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "TaskbarPulse.lnk"));
        RemoveShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "TaskbarPulse.lnk"));

        TryDelete("卸载登记项", () => Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false));
        TryDelete("开机自启项", () =>
        {
            using var run = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            run?.DeleteValue(RunValue, false);
        });

        Log.Info("卸载收尾：安装目录将在进程退出后删除");

        // 等两秒让本进程退干净，再删目录。
        var info = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c timeout /t 2 /nobreak >nul & rmdir /s /q \"{dir}\"",
            CreateNoWindow = true,
            UseShellExecute = false,
            WindowStyle = ProcessWindowStyle.Hidden,
        };

        try
        {
            Process.Start(info);
        }
        catch (Exception ex)
        {
            Log.Error($"启动清理进程失败：{ex.Message}");
            System.Windows.MessageBox.Show(
                $"自动删除目录失败，请手动删除：\n{dir}",
                "TaskbarPulse",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Information);
        }
    }

    private static void RemoveShortcut(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
                Log.Info($"已删除快捷方式：{path}");
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"删除快捷方式失败（{path}）：{ex.Message}");
        }
    }

    private static void TryDelete(string what, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Log.Warn($"清理{what}失败：{ex.Message}");
        }
    }
}
