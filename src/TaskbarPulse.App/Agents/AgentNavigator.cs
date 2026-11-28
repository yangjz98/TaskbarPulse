using System.Diagnostics;
using System.IO;

namespace TaskbarPulse.Agents;

/// <summary>把用户点到的那条通知「带过去」：切窗口 / 开链接 / 开文件夹。</summary>
public static class AgentNavigator
{
    /// <summary>
    /// 按优先级尝试定位：
    /// 1. 有进程名且该进程有可见主窗口 → 切到该窗口；
    /// 2. 有链接 → 用默认程序打开（dsh:// 这类深链接、https、本地文件都行）；
    /// 3. 有工作目录 → 打开资源管理器；
    /// 4. 只有进程名 → 启动它（比如 dsh CLI 的窗口已经关了）。
    /// </summary>
    public static bool Navigate(AgentEvent evt)
    {
        if (TryActivateProcess(evt.ProcessName))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(evt.Link) && TryOpen(evt.Link))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(evt.WorkingDirectory) && System.IO.Directory.Exists(evt.WorkingDirectory))
        {
            return TryOpen(evt.WorkingDirectory);
        }

        return TryActivateProcess(evt.ProcessName, allowStart: true);
    }

    private static bool TryActivateProcess(string? processName, bool allowStart = false)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return false;
        }

        var name = Path.GetFileNameWithoutExtension(processName.Trim());
        Process[] processes;
        try
        {
            processes = Process.GetProcessesByName(name);
        }
        catch (Exception ex)
        {
            Log.Debug($"查找进程 {name} 失败：{ex.Message}");
            return false;
        }

        foreach (var process in processes)
        {
            try
            {
                var handle = process.MainWindowHandle;
                if (handle == nint.Zero)
                {
                    continue;
                }

                if (NativeMethods.IsIconic(handle))
                {
                    NativeMethods.ShowWindow(handle, 9 /* SW_RESTORE */);
                }

                NativeMethods.SetForegroundWindow(handle);
                return true;
            }
            catch (Exception ex)
            {
                Log.Debug($"激活 {name} 失败：{ex.Message}");
            }
            finally
            {
                process.Dispose();
            }
        }

        if (!allowStart)
        {
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo { FileName = processName!, UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn($"启动 {processName} 失败：{ex.Message}");
            return false;
        }
    }

    private static bool TryOpen(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn($"打开 {target} 失败：{ex.Message}");
            return false;
        }
    }
}
