using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace TaskbarPulse.Widgets;

/// <summary>
/// 把无边框浮层从「分层窗口」换成不透明窗口。
///
/// 起因：<c>AllowsTransparency=true</c> 会让窗口变成 <c>WS_EX_LAYERED</c>，
/// 而系统在分层窗口上一律禁用 ClearType，只剩灰度抗锯齿 —— 这就是
/// 「通知和扩展页里的字看着不清晰」的真正原因（面板本身是不透明子窗口，
/// 所以面板里的字一直是锐的）。
///
/// 代价是没法再靠窗口透明度画圆角外的区域和投影，于是：
/// • 四角用 <c>SetWindowRgn</c> 真正剪出来（见 <see cref="WindowCorners.ApplyRoundedRegion"/>）；
/// • 投影没有了，靠底色和 1px 描边区分层次。
/// </summary>
internal static class OpaqueFlyout
{
    /// <summary>圆角半径（DIP）。通知卡 8，扩展卡片 12，跟原来的视觉保持一致。</summary>
    public const double NotificationRadius = 8;
    public const double CardRadius = 12;

    public static void Apply(Window window, bool dark, double radiusDip)
    {
        window.WindowStyle = WindowStyle.None;
        window.AllowsTransparency = false;
        window.Background = new SolidColorBrush(dark ? NotificationSurface.DarkAcrylic : NotificationSurface.LightAcrylic);
        window.ShowInTaskbar = false;
        window.ResizeMode = ResizeMode.NoResize;
        window.WindowStartupLocation = WindowStartupLocation.Manual;

        var handle = nint.Zero;

        void Clip()
        {
            if (handle == nint.Zero || window.ActualWidth <= 0 || window.ActualHeight <= 0)
            {
                return;
            }

            var dpi = VisualTreeHelper.GetDpi(window);
            WindowCorners.ApplyRoundedRegion(
                handle,
                (int)Math.Round(window.ActualWidth * dpi.DpiScaleX),
                (int)Math.Round(window.ActualHeight * dpi.DpiScaleY),
                (int)Math.Round(radiusDip * dpi.DpiScaleX));
        }

        window.SourceInitialized += (_, _) => handle = new WindowInteropHelper(window).Handle;
        window.SizeChanged += (_, _) => Clip();

        // 首次渲染后 WPF 还会再调一次窗口尺寸，那次会把区域清掉，所以延迟补一遍。
        window.Loaded += (_, _) =>
        {
            Clip();
            window.Dispatcher.BeginInvoke(new Action(Clip), DispatcherPriority.Loaded);
            var late = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
            late.Tick += (_, _) =>
            {
                late.Stop();
                Clip();
            };
            late.Start();
        };
    }
}
