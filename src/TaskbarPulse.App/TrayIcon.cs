using System.Diagnostics;
using System.IO;
using Forms = System.Windows.Forms;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TaskbarPulse;

/// <summary>托盘图标与右键菜单（纯 WPF 实现，支持左键切换、右键菜单）。</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly MainWindow _window;
    private TaskbarIcon? _icon;

    public TrayIcon(MainWindow window) => _window = window;

    public void Install()
    {
        try
        {
            _icon = new TaskbarIcon
            {
                ToolTip = "TaskbarPulse — 任务栏媒体面板",
            };
            _icon.LeftClick += (_, _) => _window.ToggleVisibility();
            _icon.DoubleClick += (_, _) => _window.ShowSettingsWindow();
            _icon.BuildMenu(item =>
            {
                switch (item)
                {
                    case "toggle":
                        _window.ToggleVisibility();
                        break;
                    case "redock":
                        _window.RefreshTaskbar(force: true);
                        break;
                    case "settings":
                        _window.ShowSettingsWindow();
                        break;
                    case "logs":
                        OpenFolder(Log.Directory);
                        break;
                    case "clear-notices":
                        _window.ClearAgentNotices();
                        break;
                    case "exit":
                        Application.Current.Shutdown();
                        break;
                }
            });
            _icon.Show();
        }
        catch (Exception ex)
        {
            Log.Warn($"创建托盘图标失败：{ex.Message}");
        }
    }

    public void Dispose()
    {
        _icon?.Dispose();
        _icon = null;
    }

    private static void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = path,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Log.Warn($"打开目录失败：{ex.Message}");
        }
    }
}

/// <summary>基于 Forms.NotifyIcon 的托盘图标封装（通过显式程序集引用使用）。</summary>
public sealed class TaskbarIcon : IDisposable
{
    private readonly Forms.NotifyIcon _notifyIcon = new();
    private readonly Forms.ContextMenuStrip _menu = new();
    private System.Drawing.Icon? _icon;

    public event EventHandler? LeftClick;

    public event EventHandler? DoubleClick;

    public string ToolTip
    {
        get => _notifyIcon.Text;
        set => _notifyIcon.Text = value;
    }

    public void BuildMenu(Action<string> onSelected)
    {
        AddItem("显示 / 隐藏面板", "toggle", onSelected);
        AddItem("立即重新停靠", "redock", onSelected);
        _menu.Items.Add(new Forms.ToolStripSeparator());
        AddItem("设置…", "settings", onSelected);
        AddItem("打开日志目录", "logs", onSelected);
        AddItem("清空 AI 通知", "clear-notices", onSelected);
        _menu.Items.Add(new Forms.ToolStripSeparator());
        AddItem("退出 TaskbarPulse", "exit", onSelected);
        _notifyIcon.ContextMenuStrip = _menu;
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
            {
                LeftClick?.Invoke(this, EventArgs.Empty);
            }
        };
        _notifyIcon.DoubleClick += (_, _) => DoubleClick?.Invoke(this, EventArgs.Empty);
    }

    public void Show()
    {
        _icon = LoadIcon();
        _notifyIcon.Icon = _icon;
        _notifyIcon.Visible = true;
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _icon?.Dispose();
        _icon = null;
    }

    private void AddItem(string text, string tag, Action<string> onSelected)
    {
        var item = new Forms.ToolStripMenuItem(text);
        item.Click += (_, _) => onSelected(tag);
        _menu.Items.Add(item);
    }

    private static System.Drawing.Icon? LoadIcon()
    {
        // 优先用打包进程序集的 app.ico，并按托盘实际像素尺寸取帧。
        // 走 ExtractAssociatedIcon 只能拿到 32x32，缩到 16 会糊；
        // 而且自定义 ico 里 20px 那帧是专门为 125% 缩放调的。
        try
        {
            var resource = System.Windows.Application.GetResourceStream(
                new Uri("pack://application:,,,/Assets/app.ico"));
            if (resource is not null)
            {
                using var stream = resource.Stream;
                return new System.Drawing.Icon(stream, new System.Drawing.Size(20, 20));
            }
        }
        catch
        {
            // 资源取不到就退回 exe 自带图标。
        }

        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exe))
            {
                return System.Drawing.Icon.ExtractAssociatedIcon(exe);
            }
        }
        catch
        {
            // 回落到系统图标。
        }

        return System.Drawing.SystemIcons.Application;
    }
}
