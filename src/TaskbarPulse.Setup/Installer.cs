using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;

namespace TaskbarPulse.Setup;

/// <summary>
/// 安装动作的实体：把内嵌的发行包解到目标目录，然后建快捷方式、写自启与卸载登记。
///
/// 为什么是自制的安装器而不是 Inno Setup / MSIS：一是这台机器上两者都没有，
/// 装它们又要 UAC 提权；二是本项目要做的只有四件事（解压、快捷方式、自启、
/// 一条卸载登记），不需要完整的安装框架。
/// </summary>
internal static class Installer
{
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\TaskbarPulse";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "TaskbarPulse";
    private const string AppExe = "TaskbarPulse.exe";

    /// <summary>默认装到当前用户的 Programs 下，不需要管理员。</summary>
    public static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Programs",
        "TaskbarPulse");

    /// <summary>安装进度：百分比 + 一句话说明。解压占大头（0~85），收尾各步占剩下的。</summary>
    public readonly record struct Progress(int Percent, string Message);

    public static void Install(
        string targetDirectory,
        bool desktopShortcut,
        bool startMenuShortcut,
        bool autoStart,
        IProgress<Progress> progress)
    {
        progress.Report(new Progress(2, "准备安装目录…"));
        Directory.CreateDirectory(targetDirectory);

        // 覆盖安装：先把在跑的实例关掉，否则 TaskbarPulse.exe 被占用、解压会失败。
        foreach (var process in Process.GetProcessesByName("TaskbarPulse"))
        {
            try
            {
                progress.Report(new Progress(4, "关闭正在运行的 TaskbarPulse…"));
                process.Kill();
                process.WaitForExit(4000);
            }
            catch (Exception ex)
            {
                progress.Report(new Progress(4, $"警告：结束进程失败（{ex.Message}）"));
            }
        }

        progress.Report(new Progress(6, "正在解出程序文件…"));
        using var payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip")
            ?? throw new InvalidOperationException("安装包损坏：找不到内嵌的发行包。");
        using var archive = new ZipArchive(payload, ZipArchiveMode.Read);

        var total = Math.Max(1, archive.Entries.Count);
        var index = 0;
        foreach (var entry in archive.Entries)
        {
            index++;

            // 解压本身占 6%~85%，按条目数线性推进；文件大小差异大，但步进够密就不会卡住不动。
            var percent = 6 + (int)(index * 79.0 / total);
            progress.Report(new Progress(percent, $"正在解出程序文件… {index}/{total}"));

            var destination = Path.GetFullPath(Path.Combine(targetDirectory, entry.FullName));
            if (!destination.StartsWith(Path.GetFullPath(targetDirectory), StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException($"安装包里有非法路径：{entry.FullName}");
            }

            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(destination);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            entry.ExtractToFile(destination, overwrite: true);
        }

        var exe = Path.Combine(targetDirectory, AppExe);
        if (!File.Exists(exe))
        {
            throw new IOException($"解压后没有找到 {AppExe}，安装包可能不完整。");
        }

        var version = FileVersionInfo.GetVersionInfo(exe).FileVersion ?? "0.0.0";

        if (desktopShortcut)
        {
            progress.Report(new Progress(88, "创建桌面快捷方式…"));
            CreateShortcut(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "TaskbarPulse.lnk"),
                exe,
                targetDirectory);
        }

        if (startMenuShortcut)
        {
            progress.Report(new Progress(91, "创建开始菜单快捷方式…"));
            CreateShortcut(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "TaskbarPulse.lnk"),
                exe,
                targetDirectory);
        }

        progress.Report(new Progress(94, "写入开机自启…"));
        using (var run = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey))
        {
            if (autoStart)
            {
                run?.SetValue(RunValue, $"\"{exe}\"");
            }
            else
            {
                run?.DeleteValue(RunValue, false);
            }
        }

        progress.Report(new Progress(97, "登记卸载信息…"));
        using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            if (key is not null)
            {
                key.SetValue("DisplayName", "TaskbarPulse");
                key.SetValue("DisplayVersion", version);
                key.SetValue("Publisher", "yangjz98");
                key.SetValue("DisplayIcon", $"{exe},0");
                key.SetValue("InstallLocation", targetDirectory);
                key.SetValue("UninstallString", $"\"{exe}\" --uninstall");
                key.SetValue("QuietUninstallString", $"\"{exe}\" --uninstall");
                key.SetValue("NoModify", 1);
                key.SetValue("NoRepair", 1);
                key.SetValue("EstimatedSize", (int)(new FileInfo(exe).Length / 1024));
            }
        }

        progress.Report(new Progress(100, "完成。"));
    }

    /// <summary>用 WScript.Shell 写 .lnk：不引 COM 引用，靠 ProgID 后置绑定。</summary>
    private static void CreateShortcut(string shortcutPath, string target, string workingDirectory)
    {
        var type = Type.GetTypeFromProgID("WScript.Shell")
            ?? throw new InvalidOperationException("无法创建快捷方式：系统缺少 WScript.Shell。");

        var shell = Activator.CreateInstance(type)
            ?? throw new InvalidOperationException("无法创建快捷方式：WScript.Shell 初始化失败。");

        try
        {
            var link = type.InvokeMember(
                "CreateShortcut",
                BindingFlags.InvokeMethod,
                null,
                shell,
                new object[] { shortcutPath })
                ?? throw new InvalidOperationException("无法创建快捷方式对象。");

            var linkType = link.GetType();
            linkType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, new object[] { target });
            linkType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, link, new object[] { workingDirectory });
            linkType.InvokeMember("IconLocation", BindingFlags.SetProperty, null, link, new object[] { $"{target},0" });
            linkType.InvokeMember("Description", BindingFlags.SetProperty, null, link, new object[] { "TaskbarPulse" });
            linkType.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
        }
        finally
        {
            Marshal.ReleaseComObject(shell);
        }
    }

    /// <summary>已经装过就把旧的安装目录读出来，让「覆盖安装」默认落到同一个地方。</summary>
    public static string? ExistingDirectory()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(UninstallKey);
            return key?.GetValue("InstallLocation") as string;
        }
        catch
        {
            return null;
        }
    }
}
