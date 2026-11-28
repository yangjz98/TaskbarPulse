using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace TaskbarPulse.Widgets;

/// <summary>
/// 面板下方弹出的「歌词短信封」：只放一张卡片，跟着任务栏换边。
///
/// 与通知气泡的区别是它没有生命周期计时器 —— 歌词会一直显示，直到暂停或换模式，
/// 由调用方主动 <see cref="Dismiss"/>。
/// </summary>
public sealed class FlyoutWindow : Window
{
    private readonly StackPanel _stack;
    private readonly bool _dark;

    public FlyoutWindow(bool dark, TimeSpan? autoHide = null)
    {
        _dark = dark;

        WindowStyle = WindowStyle.None;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;

        // 不透明窗口 + 区域剪圆角，卡片里的字才能用 ClearType（详见 OpaqueFlyout）。
        OpaqueFlyout.Apply(this, dark, OpaqueFlyout.NotificationRadius);

        _stack = new StackPanel { Width = 320 };

        Content = new Border
        {
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            Child = _stack,
        };

        SourceInitialized += (_, _) =>
        {
            var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            var exStyle = WindowNative.GetWindowLongPtr(handle, NativeMethods.GWL_EXSTYLE).ToInt64();
            exStyle |= NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE;
            exStyle &= ~NativeMethods.WS_EX_APPWINDOW;
            WindowNative.SetWindowLongPtr(handle, NativeMethods.GWL_EXSTYLE, new IntPtr(exStyle));
            WindowCorners.Apply(handle);
        };

        // autoHide 保留参数位：歌词短信封默认不自动消失，
        // 但调试或压测时给了时长就按时收。
        if (autoHide is { } lifetime)
        {
            var timer = new DispatcherTimer { Interval = lifetime };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                Hide();
            };
            timer.Start();
        }
    }

    /// <summary>换一张卡片（同一时刻只保留一张）。</summary>
    public void ShowCard(UIElement card)
    {
        _stack.Children.Clear();
        _stack.Children.Add(card);

        if (!IsVisible)
        {
            Show();
        }

        Opacity = 1;
    }

    /// <summary>把窗口按任务栏所在边摆到面板旁边，并夹在屏幕里。</summary>
    public void PlaceNear(NativeMethods.RECT anchorRect, TaskbarEdge edge)
    {
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        if (scale <= 0)
        {
            scale = 1;
        }

        var width = (ActualWidth > 0 ? ActualWidth : 220) * scale;
        var height = (ActualHeight > 0 ? ActualHeight : 60) * scale;

        var left = anchorRect.Left;
        var top = edge switch
        {
            // 任务栏在底部：浮在面板上方。
            TaskbarEdge.Bottom => anchorRect.Top - height - 6,
            // 竖向任务栏：贴着面板内侧往下排。
            TaskbarEdge.Left or TaskbarEdge.Right => anchorRect.Top,
            _ => anchorRect.Bottom + 6,
        };

        // 任务栏在顶部时，短信封正好压在桌面图标那一排上，把 Y 拉到任务栏下方再留点空。
        if (edge is TaskbarEdge.Top or TaskbarEdge.Unknown)
        {
            var clear = (anchorRect.Bottom - anchorRect.Top) + 14;
            top = Math.Max(top, clear);
        }

        Left = left / scale;
        Top = top / scale;
        KeepOnScreen();
    }

    /// <summary>收起短信封（不销毁窗口，下次直接复用）。</summary>
    public void Dismiss()
    {
        if (IsVisible)
        {
            Hide();
        }
    }

    private void KeepOnScreen()
    {
        var work = SystemParameters.WorkArea;
        if (Left + ActualWidth > work.Right)
        {
            Left = Math.Max(work.Left, work.Right - ActualWidth);
        }

        if (Top + ActualHeight > work.Bottom)
        {
            Top = Math.Max(work.Top, work.Bottom - ActualHeight);
        }
    }
}
