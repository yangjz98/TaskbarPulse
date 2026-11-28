using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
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

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        Log.Initialize();
        Log.Info($"TaskbarPulse 启动，版本 {typeof(App).Assembly.GetName().Version}，PID {Environment.ProcessId}");

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log.Error($"未处理异常：{args.ExceptionObject}");

        _store = new SettingsStore();
        _store.Load();
        _media = new SmtcMediaService();

        _window = new MainWindow(_store, _media);
        _window.Show();

        _tray = new TrayIcon(_window);
        _tray.Install();

        _store.Changed += (_, settings) => _window.ApplySettings(settings);

        if (_store.Current.StartWithWindows && !StartupRegistrar.IsEnabled())
        {
            StartupRegistrar.Apply(true);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        _window?.StopTimers();
        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error($"UI 线程异常：{e.Exception}");
        e.Handled = true;
    }
}
