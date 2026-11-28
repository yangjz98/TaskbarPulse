using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TaskbarPulse.Setup;

/// <summary>
/// 安装向导：单窗口三步（选项 → 关小组件提示 → 安装中/完成）。
/// 刻意做得很朴素：安装器一共只被打开一次，花哨的动画不如把话说清楚。
/// </summary>
internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new SetupForm());
    }
}

internal sealed class SetupForm : Form
{
    // 注意：不能 Dock=Fill —— 那会让内容铺满整窗，把标题和副标题压住；
    // 这里用固定位置，三步各自清空重建。
    private readonly Panel _content = new() { Padding = new Padding(28, 8, 28, 8) };
    private readonly Label _title = new();
    private readonly Label _subtitle = new();
    private readonly Button _back = new();
    private readonly Button _next = new();
    private readonly ProgressStrip _progress = new();
    private readonly Label _status = new();

    private readonly TextBox _path = new();
    private readonly CheckBox _desktop = new();
    private readonly CheckBox _startMenu = new();
    private readonly CheckBox _autoStart = new();
    private readonly CheckBox _runNow = new();

    private int _step;

    public SetupForm()
    {
        Text = "TaskbarPulse 安装程序";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(640, 438);
        BackColor = Color.FromArgb(0x1F, 0x1F, 0x1F);
        ForeColor = Color.FromArgb(0xF3, 0xF3, 0xF3);
        Font = new Font("Microsoft YaHei UI", 9F);

        // 窗口图标直接用主程序那份 app.ico（内嵌，不依赖旁边的文件）。
        try
        {
            using var stream = typeof(SetupForm).Assembly.GetManifestResourceStream("app.ico");
            if (stream is not null)
            {
                Icon = new Icon(stream);
            }
        }
        catch
        {
            // 图标只是装饰，取不到就算了。
        }

        _title.Font = new Font("Microsoft YaHei UI", 15F, FontStyle.Bold);
        _title.ForeColor = Color.FromArgb(0xF3, 0xF3, 0xF3);
        _title.AutoSize = true;
        _title.Location = new Point(28, 20);

        _subtitle.Font = new Font("Microsoft YaHei UI", 9F);
        _subtitle.ForeColor = Color.FromArgb(0xA8, 0xA8, 0xA8);
        _subtitle.AutoSize = false;
        _subtitle.Location = new Point(30, 56);
        _subtitle.Size = new Size(580, 40);
        _subtitle.UseCompatibleTextRendering = false;

        _content.Location = new Point(0, 104);
        _content.Size = new Size(640, 186);

        _progress.Location = new Point(28, 296);
        _progress.Size = new Size(584, 26);
        _progress.Visible = false;

        _status.Location = new Point(28, 324);
        _status.Size = new Size(584, 24);
        _status.ForeColor = Color.FromArgb(0xBB, 0xBB, 0xBB);
        _status.Text = string.Empty;
        _status.AutoEllipsis = true;

        _back.Text = "上一步";
        _back.Size = new Size(96, 32);
        _back.Location = new Point(400, 374);
        _back.FlatStyle = FlatStyle.Flat;
        _back.FlatAppearance.BorderColor = Color.FromArgb(0x50, 0x50, 0x50);
        _back.BackColor = Color.FromArgb(0x2B, 0x2B, 0x2B);
        _back.ForeColor = Color.FromArgb(0xF3, 0xF3, 0xF3);
        _back.Visible = false;
        _back.Click += (_, _) => GoToStep(_step - 1);

        _next.Text = "下一步";
        _next.Size = new Size(120, 32);
        _next.Location = new Point(508, 374);
        _next.FlatStyle = FlatStyle.Flat;
        _next.FlatAppearance.BorderSize = 0;
        _next.BackColor = Color.FromArgb(0x4C, 0xC2, 0xFF);
        _next.ForeColor = Color.FromArgb(0x06, 0x23, 0x34);
        _next.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
        _next.Click += async (_, _) => await OnNextAsync();

        Controls.Add(_title);
        Controls.Add(_subtitle);
        Controls.Add(_content);
        Controls.Add(_progress);
        Controls.Add(_status);
        Controls.Add(_back);
        Controls.Add(_next);

        GoToStep(0);
    }

    private void GoToStep(int step)
    {
        _step = step;
        _content.Controls.Clear();
        _status.Text = string.Empty;

        switch (step)
        {
            case 0:
                BuildOptionsStep();
                _back.Visible = false;
                _next.Text = "下一步";
                _next.Visible = true;
                break;

            case 1:
                BuildWidgetStep();
                _back.Visible = true;
                _next.Text = "开始安装";
                _next.Visible = true;
                break;

            default:
                BuildBusyStep();
                _back.Visible = false;
                _next.Visible = false;
                break;
        }
    }

    private void BuildOptionsStep()
    {
        _title.Text = "安装 TaskbarPulse";
        _subtitle.Text = "把「正在播放」做成任务栏的一部分。装到当前用户目录，不需要管理员权限。";

        var label = new Label
        {
            Text = "安装位置",
            Location = new Point(0, 0),
            AutoSize = true,
            ForeColor = Color.FromArgb(0xE0, 0xE0, 0xE0),
        };

        _path.Location = new Point(0, 24);
        _path.Size = new Size(460, 26);
        _path.BackColor = Color.FromArgb(0x2B, 0x2B, 0x2B);
        _path.ForeColor = Color.FromArgb(0xF3, 0xF3, 0xF3);
        _path.BorderStyle = BorderStyle.FixedSingle;
        _path.Text = Installer.ExistingDirectory() ?? Installer.DefaultDirectory;

        var browse = new Button
        {
            Text = "浏览…",
            Location = new Point(470, 23),
            Size = new Size(90, 27),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(0x2B, 0x2B, 0x2B),
            ForeColor = Color.FromArgb(0xF3, 0xF3, 0xF3),
        };
        browse.FlatAppearance.BorderColor = Color.FromArgb(0x50, 0x50, 0x50);
        browse.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog { SelectedPath = _path.Text };
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                _path.Text = Path.Combine(dialog.SelectedPath, "TaskbarPulse");
            }
        };

        var hint = new Label
        {
            Text = "建议放在固定位置（别选桌面或 U 盘），开机自启会记住这个路径。",
            Location = new Point(0, 56),
            Size = new Size(560, 20),
            ForeColor = Color.FromArgb(0x8F, 0x8F, 0x8F),
        };

        _desktop.Text = "在桌面创建快捷方式";
        _desktop.Checked = true;
        _desktop.Location = new Point(0, 96);
        _desktop.AutoSize = true;

        _startMenu.Text = "在开始菜单创建快捷方式";
        _startMenu.Checked = true;
        _startMenu.Location = new Point(0, 124);
        _startMenu.AutoSize = true;

        _autoStart.Text = "开机时自动启动";
        _autoStart.Checked = true;
        _autoStart.Location = new Point(0, 152);
        _autoStart.AutoSize = true;

        foreach (var check in new[] { _desktop, _startMenu, _autoStart })
        {
            check.ForeColor = Color.FromArgb(0xE6, 0xE6, 0xE6);
        }

        _content.Controls.Add(label);
        _content.Controls.Add(_path);
        _content.Controls.Add(browse);
        _content.Controls.Add(hint);
        _content.Controls.Add(_desktop);
        _content.Controls.Add(_startMenu);
        _content.Controls.Add(_autoStart);

        // 先加进可视树再设文本：TextBox 在未挂到窗口时设置 Text 偶发不生效
        // （见过在 125% 缩放下整框空白），这里显式再写一次并刷新。
        _path.Text = Installer.ExistingDirectory() ?? Installer.DefaultDirectory;
        _path.Refresh();
    }

    private void BuildWidgetStep()
    {
        _title.Text = "先关掉任务栏的小组件";
        _subtitle.Text = "面板要占的位置，原本是任务栏最左边的天气挂件。";

        var body = new Label
        {
            Location = new Point(0, 0),
            Size = new Size(580, 104),
            ForeColor = Color.FromArgb(0xDD, 0xDD, 0xDD),
            Text =
                "Windows 11 默认把天气挂件放在任务栏最左端，TaskbarPulse 要用的是同一段位置；" +
                "不关掉的话，两者会重叠在一起。\n\n" +
                "关一次就行，之后不会再来打扰：\n" +
                "        设置 → 个性化 → 任务栏 → 关掉「小组件」",
        };

        var open = new Button
        {
            Text = "打开任务栏设置",
            Location = new Point(0, 116),
            Size = new Size(150, 32),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(0x2B, 0x2B, 0x2B),
            ForeColor = Color.FromArgb(0xF3, 0xF3, 0xF3),
        };
        open.FlatAppearance.BorderColor = Color.FromArgb(0x50, 0x50, 0x50);
        open.Click += (_, _) =>
        {
            try
            {
                Process.Start(new ProcessStartInfo("ms-settings:taskbar") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"打开设置失败：{ex.Message}", "TaskbarPulse", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };

        var skip = new Label
        {
            Text = "已经关掉了？直接点「开始安装」即可。",
            Location = new Point(0, 154),
            Size = new Size(580, 20),
            ForeColor = Color.FromArgb(0x8F, 0x8F, 0x8F),
        };

        _content.Controls.Add(body);
        _content.Controls.Add(open);
        _content.Controls.Add(skip);
    }

    private void BuildBusyStep()
    {
        _title.Text = "正在安装";
        _subtitle.Text = "解压程序文件、创建快捷方式、登记卸载信息。";
        _progress.Visible = true;

        _runNow.Text = "安装完成后立即启动 TaskbarPulse";
        _runNow.Checked = true;
        _runNow.Location = new Point(0, 148);
        _runNow.AutoSize = true;
        _runNow.ForeColor = Color.FromArgb(0xE6, 0xE6, 0xE6);
        _runNow.Visible = false;
        _content.Controls.Add(_runNow);
    }

    private async Task OnNextAsync()
    {
        if (_step == 0)
        {
            if (string.IsNullOrWhiteSpace(_path.Text))
            {
                MessageBox.Show(this, "请先选择安装位置。", "TaskbarPulse", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            GoToStep(1);
            return;
        }

        if (_step == 1)
        {
            GoToStep(2);
            await InstallAsync();
        }
    }

    private async Task InstallAsync()
    {
        _next.Visible = false;
        _back.Visible = false;

        var target = _path.Text.Trim().TrimEnd('\\');

        // 进度同时更新三处：进度条百分比、右侧数字、下方说明文字。
        var progress = new Progress<Installer.Progress>(p =>
        {
            _progress.Value = p.Percent;
            _progress.Caption = $"{p.Percent}%";
            _status.Text = p.Message;
        });

        try
        {
            await Task.Run(() => Installer.Install(
                target,
                _desktop.Checked,
                _startMenu.Checked,
                _autoStart.Checked,
                progress));

            _progress.Value = 100;
            _progress.Caption = "100%";
        }
        catch (Exception ex)
        {
            _progress.Visible = false;
            _title.Text = "安装失败";
            _subtitle.Text = "没有改动系统设置，可以修好问题后重新运行安装程序。";
            _status.Text = ex.Message;

            var retry = new Button
            {
                Text = "关闭",
                Size = new Size(120, 32),
                Location = new Point(440, 384),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(0x2B, 0x2B, 0x2B),
                ForeColor = Color.FromArgb(0xF3, 0xF3, 0xF3),
            };
            retry.FlatAppearance.BorderColor = Color.FromArgb(0x50, 0x50, 0x50);
            retry.Click += (_, _) => Close();
            Controls.Add(retry);
            return;
        }

        // 保留进度条并停在 100%：让用户看到「确实走完了」，也免得下面空一大片。
        _progress.Value = 100;
        _progress.Caption = "100%";
        _title.Text = "安装完成";
        _subtitle.Text = "已经装好了。托盘里会出现蓝色圆环图标，任务栏最左端就是播放面板。";
        _status.Text = $"安装位置：{target}";
        _runNow.Visible = true;

        _next.Text = "完成";
        _next.Visible = true;
        _next.Click -= null;
        _next.Click += (_, _) =>
        {
            if (_runNow.Checked)
            {
                try
                {
                    Process.Start(new ProcessStartInfo(Path.Combine(target, "TaskbarPulse.exe")) { UseShellExecute = true, WorkingDirectory = target });
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, $"启动失败：{ex.Message}", "TaskbarPulse", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }

            Close();
        };
    }
}
