using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using TaskbarPulse.Media;
using TaskbarPulse.Settings;

namespace TaskbarPulse;

/// <summary>
/// 「在这台机器上到底哪里不对」的一次性体检。
///
/// 用户在别的电脑上遇到"认不出播放器""通知不来"时，光靠文字描述没法定位 ——
/// 可能是 SMTC 会话没注册、任务栏被第三方工具改过、inbox 目录被安全软件拦、
/// 或者那台机器压根没装生产通知的程序。所以直接把环境、媒体会话、
/// 收件箱状态、配置摘要都倒进一个文本文件，让人发回来即可。
/// </summary>
internal static class Diagnostics
{
    public static string Run(SettingsStore store)
    {
        var path = Path.Combine(Log.Directory, $"diag-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
        var text = new StringBuilder();

        void Line(string value = "") => text.AppendLine(value);

        Line("TaskbarPulse 诊断报告");
        Line($"生成时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        Line();

        Line("== 程序 ==");
        var version = typeof(Diagnostics).Assembly.GetName().Version;
        Line($"版本：{version}");
        Line($"进程路径：{Environment.ProcessPath}");
        Line($"命令行：{string.Join(' ', Environment.GetCommandLineArgs())}");
        Line();

        Line("== 系统 ==");
        Line($"Windows：{Environment.OSVersion.VersionString}（build {Environment.OSVersion.Version.Build}）");
        Line($"64 位系统：{Environment.Is64BitOperatingSystem}，64 位进程：{Environment.Is64BitProcess}");
        Line($"CPU 核数：{Environment.ProcessorCount}");
        Line($"用户：{Environment.UserName}");
        Line();

        Line("== 主题 ==");
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            Line($"AppsUseLightTheme：{key?.GetValue("AppsUseLightTheme")}");
            Line($"SystemUsesLightTheme：{key?.GetValue("SystemUsesLightTheme")}");
        }
        catch (Exception ex)
        {
            Line($"读取失败：{ex.Message}");
        }

        Line();

        Line("== 任务栏 ==");
        try
        {
            var tray = NativeMethods.FindWindowW("Shell_TrayWnd", null);
            if (tray == IntPtr.Zero)
            {
                Line("找不到 Shell_TrayWnd（资源管理器没起来？）");
            }
            else
            {
                NativeMethods.GetWindowRect(tray, out var rect);
                Line($"Shell_TrayWnd：0x{tray:X} rect=({rect.Left},{rect.Top})-({rect.Right},{rect.Bottom})");
                Line($"  尺寸：{rect.Right - rect.Left}x{rect.Bottom - rect.Top}");
            }
        }
        catch (Exception ex)
        {
            Line($"读取失败：{ex.Message}");
        }

        Line();

        Line("== 显示器 ==");
        try
        {
            var monitors = Monitors.All();
            Line($"枚举到 {monitors.Count} 块（DisplayConfig 活动路径：{MonitorMethods.CountActivePaths()?.ToString() ?? "读取失败"}）");
            foreach (var monitor in monitors)
            {
                Line($"  {monitor.Label}  device={monitor.Device}  bounds=({monitor.Bounds.Left},{monitor.Bounds.Top})-({monitor.Bounds.Right},{monitor.Bounds.Bottom})  work=({monitor.WorkArea.Right - monitor.WorkArea.Left}x{monitor.WorkArea.Bottom - monitor.WorkArea.Top})");
            }

            Line();
            Line("虚拟屏 / 显示器数指标：");
            Line($"  虚拟屏幕 {NativeMethods.GetSystemMetrics(78)}×{NativeMethods.GetSystemMetrics(79)}，SM_CMONITORS={NativeMethods.GetSystemMetrics(80)}");

            Line();
            Line("显卡输出：");
            foreach (var line in MonitorQuery.DescribeAdapters())
            {
                Line($"  {line}");
            }

            Line();
            Line("显卡：");
            foreach (var line in MonitorQuery.DescribeVideoControllers())
            {
                Line($"  {line}");
            }

            Line();
            Line("DisplayConfig 路径：");
            foreach (var line in MonitorQuery.DescribeDisplayPaths())
            {
                Line($"  {line}");
            }
        }
        catch (Exception ex)
        {
            Line($"读取失败：{ex.Message}");
        }

        Line();

        Line("== 媒体会话（SMTC）==");
        // 关键信息：如果这里一个会话都没有，说明播放器根本没注册 SMTC，
        // 任何"任务栏音乐面板"都拿不到数据 —— 不是本程序的问题。
        Line(SmtcMediaService.DescribeSessions().TrimEnd());
        Line();

        Line("== 通知收件箱 ==");
        try
        {
            var inbox = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "TaskbarPulse",
                "inbox");
            Line($"目录：{inbox}");
            Line($"存在：{Directory.Exists(inbox)}");
            if (Directory.Exists(inbox))
            {
                var files = new DirectoryInfo(inbox)
                    .GetFiles("*.json")
                    .OrderByDescending(f => f.LastWriteTime)
                    .Take(5)
                    .ToList();
                Line($"待处理事件：{new DirectoryInfo(inbox).GetFiles("*.json").Length} 个");
                foreach (var file in files)
                {
                    Line($"  {file.Name}  {file.Length} 字节  {file.LastWriteTime:HH:mm:ss}");
                }
            }
        }
        catch (Exception ex)
        {
            Line($"读取失败：{ex.Message}");
        }

        Line();

        Line("== 配置 ==");
        try
        {
            var settings = store.Current;
            Line($"面板启用：{settings.Enabled}，停靠：{settings.DockMode}，宽 {settings.PanelWidth}，厚度比 {settings.ThicknessRatio}");
            Line($"跟随系统主题：{settings.FollowSystemTheme}，界面样式：{settings.Agents.Theme}");
            Line($"歌词：来源 {settings.LyricSource}，位置 {settings.LyricPlacement}");
            Line($"通知：启用 {settings.Agents.Enabled}，弹提示条 {settings.Agents.ShowPopup}，免打扰 {settings.Agents.DoNotDisturb}");
            Line($"提示条停留：{settings.Agents.PopupSeconds} 秒，样式 {settings.Agents.Theme}");
            Line($"忽略的应用：{(settings.IgnoredApps.Count == 0 ? "(无)" : string.Join(", ", settings.IgnoredApps))}");
            Line();
            Line("原始配置：");
            Line(JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            Line($"读取失败：{ex.Message}");
        }

        Directory.CreateDirectory(Log.Directory);
        File.WriteAllText(path, text.ToString(), new UTF8Encoding(false));
        Log.Info($"诊断报告已生成：{path}");
        return path;
    }
}
