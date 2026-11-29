using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using TaskbarPulse.Agents;
using TaskbarPulse.Media;
using TaskbarPulse.Settings;

namespace TaskbarPulse;

/// <summary>应用入口：初始化设置、媒体源、主面板与托盘图标。</summary>
public partial class App : Application
{
    private SettingsStore _store = null!;
    private SmtcMediaService _media = null!;
    private MainWindow _window = null!;
    private TrayIcon _tray = null!;
    private NavigateBridge? _bridge;

    /// <summary>
    /// 「发送测试通知」的进程内入口：由 App 在窗口创建后挂上，设置窗口调用。
    /// 为空表示当前没有面板窗口（比如只有设置窗口的启动方式），调用方回落到写收件箱。
    /// </summary>
    internal static Action? TestNotificationHook { get; set; }

    /// <summary>单实例锁。第二个进程一拿到「已被占用」就退出。</summary>
    private Mutex? _instanceMutex;

    /// <summary>让第二个进程把「请来一下」的请求转交给已在运行的那个。</summary>
    private EventWaitHandle? _wakeEvent;

    private CancellationTokenSource? _wakeLoop;

    private const string InstanceMutexName = @"Local\TaskbarPulse.Instance";
    private const string WakeEventName = @"Local\TaskbarPulse.Wake";

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 调试 / 截图用：TaskbarPulse.exe --settings 只开设置窗口（不开面板），
        // 方便单独调界面而不受托盘菜单点击的干扰。
        var settingsOnly = e.Args.Any(a => a.Equals("--settings", StringComparison.OrdinalIgnoreCase));

        // 卸载：安装包把 UninstallString 指到这里（任务栏「应用和功能」里点卸载也走它）。
        // 加 --yes 就不弹确认框，方便脚本 / 批量部署里直接调。
        if (e.Args.Any(a => a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase)))
        {
            Log.Initialize();
            Uninstaller.Run(silent: e.Args.Any(a => a.Equals("--yes", StringComparison.OrdinalIgnoreCase)));
            Shutdown(0);
            return;
        }

        // 体检：把环境、媒体会话、收件箱、配置一次性倒进日志目录里的文本文件。
        // 别人的机器上"认不出播放器/通知不来"基本靠这个定位，比来回问快得多。
        if (e.Args.Any(a => a.Equals("--diag", StringComparison.OrdinalIgnoreCase)))
        {
            Log.Initialize();
            var store = new SettingsStore();
            store.Load();
            var path = Diagnostics.Run(store);
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe")
                {
                    Arguments = $"/select,\"{path}\"",
                    UseShellExecute = true,
                });
            }
            catch (Exception ex)
            {
                Log.Warn($"打开报告目录失败：{ex.Message}");
            }

            Shutdown(0);
            return;
        }

        // 单独打开收款码窗口：方便做桌面快捷方式 / 从 README 直接调起，
        // 也让我能单独验证这个窗口而不必先点进设置里的关于卡片。
        if (e.Args.Any(a => a.Equals("--sponsor", StringComparison.OrdinalIgnoreCase)))
        {
            Log.Initialize();
            System.Windows.Media.RenderOptions.ProcessRenderMode =
                System.Windows.Interop.RenderMode.SoftwareOnly;
            var sponsorWindow = new Widgets.SponsorWindow(ThemeHelper.AppIsDark);
            sponsorWindow.Show();
            sponsorWindow.Closed += (_, _) => Shutdown(0);
            return;
        }

        Log.Initialize();

        // ── 单实例检查 ───────────────────────────────────────────────
        // 托盘程序多开没有意义：两个进程会各挂一个托盘图标、各开一个任务栏面板，
        // 互相压在一起，而且都会去抢导航桥的 17891 端口（后起的那个还会静默失去跳转能力）。
        if (!TryAcquireSingleInstance(settingsOnly))
        {
            Log.Info("已有一个 TaskbarPulse 在运行，本次启动直接退出（已通知它显示界面）");
            Shutdown(0);
            return;
        }

        Log.Info($"TaskbarPulse 启动，版本 {typeof(App).Assembly.GetName().Version}，PID {Environment.ProcessId}");

        // 本机（Win11 25H2 26200 + 这台机的显卡驱动）GPU 合成路径下，WPF 窗口内容会整片画成白色，
        // 只剩标题栏可见；同一个 app 里 WinForms 窗口、以及 WPF 强制软件渲染都正常。
        // 面板本身是关闭透明、自绘的窗口，由逐帧的 DispatcherTimer 驱动，不受影响；
        // 设置窗口 / 通知卡片这类标准 WPF 窗口则必须走软件渲染，否则开出来就是白板。
        // 代价是这几扇窗的重绘走 CPU，但它们的更新频率只有「打开时」和「来通知时」。
        RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        Log.Info($"WPF 渲染模式：{RenderOptions.ProcessRenderMode}");

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log.Error($"未处理异常：{args.ExceptionObject}");

        _store = new SettingsStore();
        _store.Load();
        Log.Verbose = _store.Current.Verbose;
        _media = new SmtcMediaService();

        _window = new MainWindow(_store, _media);
        if (!settingsOnly)
        {
            _window.Show();
        }

        _window.Destroyed += OnPanelDestroyed;

        // 设置窗口和面板在同一个进程里（单实例），所以「测试通知」可以直接
        // 在进程内走一遍真实事件通道 —— 这条路径能跑通，就说明弹窗本身没问题，
        // 剩下的只可能是收件箱文件那一侧。
        TestNotificationHook = () => _window.ShowTestNotification();

        // 命令行也能自测：`TaskbarPulse.exe --testnotify` 起一个面板并立刻弹一条通知。
        // 排查「通知不显示」时比在设置里点按钮少一层变量（不依赖窗口位置、不依赖收件箱）。
        if (e.Args.Any(a => a.Equals("--testnotify", StringComparison.OrdinalIgnoreCase)))
        {
            Dispatcher.BeginInvoke(
                new Action(() =>
                {
                    Log.Info("命令行自测：弹一条测试通知");
                    _window.ShowTestNotification();
                }),
                System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }

        _tray = new TrayIcon(_window);
        _tray.Install();

        _store.Changed += (_, settings) => _window.ApplySettings(settings);

        // 点通知要跳到「那条具体对话」只有 DSH 渲染层做得到，所以挂一个本机端点，
        // 由 DSH 的 client 侧插件轮询取走 sessionId 后自己 openSession。
        _bridge = new NavigateBridge();
        if (_bridge.Start())
        {
            AgentNavigator.Bridge = _bridge;
        }
        else
        {
            _bridge.Dispose();
            _bridge = null;
        }

        if (_store.Current.StartWithWindows && !StartupRegistrar.IsEnabled())
        {
            StartupRegistrar.Apply(true);
        }

        // 调试 / 截图用：TaskbarPulse.exe --settings 直接开设置窗口。
        if (settingsOnly)
        {
            Dispatcher.BeginInvoke(new Action(() => _window.ShowSettingsWindow()));
        }

        StartWakeListener();
    }

    /// <summary>
    /// 面板窗口被任务栏连带销毁后重建。
    ///
    /// 这条路是刻意选的：面板必须是 `Shell_TrayWnd` 的子窗口才能画在任务栏之上，
    /// 而子窗口跟着父窗口一起销毁是 Win32 的既定行为，绕不过去。
    /// WPF 的 Window 又不能"复活"，所以只能整扇窗重建 —— 代价是一次几十毫秒的闪烁。
    /// </summary>
    private void OnPanelDestroyed(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                Log.Info("正在重建面板窗口");
                _window.Destroyed -= OnPanelDestroyed;
                _window.PrepareForRebuild();

                _window = new MainWindow(_store, _media);
                _window.Destroyed += OnPanelDestroyed;
                _window.Show();
                _window.ApplySettings(_store.Current);

                Log.Info("面板窗口已重建");
            }
            catch (Exception ex)
            {
                Log.Error($"重建面板失败：{ex}");
            }
        }));
    }

    /// <summary>
    /// 抢单实例锁。
    ///
    /// 抢到返回 true；抢不到说明已有实例在跑，这时把「显示界面」的请求塞给那个实例再返回 false，
    /// 让调用方直接退出 —— 用户双击了图标，期望是"界面出来"，而不是"没反应"。
    /// </summary>
    private bool TryAcquireSingleInstance(bool wantSettings)
    {
        var mutex = new Mutex(initiallyOwned: true, InstanceMutexName, out var createdNew);
        try
        {
            if (!createdNew)
            {
                // 已存在：先尝试短暂等它 —— 上一个进程可能刚退出、还没释放句柄。
                if (!mutex.WaitOne(TimeSpan.FromMilliseconds(300)))
                {
                    mutex.Dispose();
                    SignalExistingInstance(wantSettings);
                    return false;
                }
            }
        }
        catch (AbandonedMutexException)
        {
            // 上一个进程是被强杀的，锁虽然拿到了但状态是"遗弃" —— 正常继续。
            Log.Warn("检测到被遗弃的单实例锁（上次进程非正常退出），继续启动");
        }

        _instanceMutex = mutex;
        return true;
    }

    /// <summary>把自己想干的事转交给已在运行的那个实例。</summary>
    private static void SignalExistingInstance(bool wantSettings)
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(WakeEventName, out var wake))
            {
                // 事件本身带"要不要开设置"的语义：开设置时多 Set 一次，
                // 由监听方按次数决定，避免再加一个事件对象。
                wake.Set();
                if (wantSettings)
                {
                    wake.Set();
                }

                wake.Dispose();
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"通知已运行实例失败：{ex.Message}");
        }
    }

    /// <summary>后台等第二个进程的唤醒信号，拿到就把自己的界面亮出来。</summary>
    private void StartWakeListener()
    {
        try
        {
            _wakeEvent = new EventWaitHandle(false, EventResetMode.AutoReset, WakeEventName);
        }
        catch (Exception ex)
        {
            Log.Warn($"创建唤醒事件失败：{ex.Message}");
            return;
        }

        _wakeLoop = new CancellationTokenSource();
        var token = _wakeLoop.Token;
        var handle = _wakeEvent;

        var thread = new Thread(() =>
        {
            var hits = 0;
            while (!token.IsCancellationRequested)
            {
                if (!handle.WaitOne(500))
                {
                    continue;
                }

                hits++;
                // 停一拍看还有没有第二下：有就是「开设置」，没有就是「把面板露出来」。
                var second = handle.WaitOne(220);
                var openSettings = second || hits >= 2;
                hits = 0;

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (openSettings)
                    {
                        _window.ShowSettingsWindow();
                    }
                    else
                    {
                        _window.ToggleVisibility();
                    }
                }));
            }
        })
        {
            IsBackground = true,
            Name = "TaskbarPulse.Wake",
        };

        thread.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        _window?.StopTimers();
        _bridge?.Dispose();

        try
        {
            _wakeLoop?.Cancel();
            _wakeEvent?.Dispose();
        }
        catch
        {
            // 退出阶段吞掉：这时候抛异常没有任何补救意义。
        }

        try
        {
            _instanceMutex?.ReleaseMutex();
        }
        catch
        {
            // 没拿到锁（或已被遗弃）就别 Release。
        }

        _instanceMutex?.Dispose();
        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error($"UI 线程异常：{e.Exception}");
        e.Handled = true;
    }
}
