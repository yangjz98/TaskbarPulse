using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TaskbarPulse.Widgets;

/// <summary>
/// 「请我喝杯咖啡」的小窗：展示收款码。
///
/// 为什么不做成打开浏览器跳 GitHub Sponsors：国内用户多半走微信/支付宝，
/// 跳出去还得再回来扫，多一步就少一半人。这里直接把码放在本地，
/// 断网也能看，扫完关掉就完事。
/// </summary>
public sealed class SponsorWindow : Window
{
    public SponsorWindow(bool dark, Window? owner = null)
    {
        Title = "请我喝杯咖啡";
        Width = 300;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;

        OpaqueFlyout.Apply(this, dark, 12);

        var text = new SolidColorBrush(dark ? Color.FromRgb(0xF3, 0xF3, 0xF3) : Color.FromRgb(0x1A, 0x1A, 0x1A));
        var subText = new SolidColorBrush(dark ? Color.FromRgb(0xAC, 0xAC, 0xAC) : Color.FromRgb(0x5D, 0x5D, 0x5D));
        var accent = new SolidColorBrush(dark ? Color.FromRgb(0x4C, 0xC2, 0xFF) : Color.FromRgb(0x00, 0x67, 0xC0));

        var stack = new StackPanel { Margin = new Thickness(20, 18, 20, 18) };

        stack.Children.Add(new TextBlock
        {
            Text = "☕ 请我喝杯咖啡",
            FontFamily = Fluent.UiFont,
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = text,
        });

        stack.Children.Add(new TextBlock
        {
            Text = "这个项目是我业余时间写的，没有任何广告和内购。\n如果它每天帮你省下几次切窗口，可以请我喝一杯。",
            FontFamily = Fluent.UiFont,
            FontSize = 12,
            LineHeight = 19,
            TextWrapping = TextWrapping.Wrap,
            Foreground = subText,
            Margin = new Thickness(0, 8, 0, 14),
        });

        var image = new Image
        {
            Source = LoadQrCode(),
            Width = 220,
            Height = 220,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            SnapsToDevicePixels = true,
            UseLayoutRounding = true,
        };
        System.Windows.Media.RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        stack.Children.Add(new Border
        {
            Background = Brushes.White,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = image,
        });

        stack.Children.Add(new TextBlock
        {
            Text = "微信扫码 · 金额随意",
            FontFamily = Fluent.UiFont,
            FontSize = 12,
            Foreground = subText,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 12, 0, 0),
        });

        var close = new Button
        {
            Content = "关闭",
            MinWidth = 88,
            Height = 30,
            Margin = new Thickness(0, 16, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            Background = accent,
            Foreground = new SolidColorBrush(dark ? Color.FromRgb(0x06, 0x23, 0x34) : Colors.White),
            BorderThickness = new Thickness(0),
            Cursor = System.Windows.Input.Cursors.Hand,
        };
        close.Click += (_, _) => Close();
        stack.Children.Add(close);

        Content = stack;
        KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape)
            {
                Close();
            }
        };
    }

    private static ImageSource? LoadQrCode()
    {
        try
        {
            var resource = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/sponsor-wechat.jpg"));
            if (resource is null)
            {
                return null;
            }

            using var stream = resource.Stream;
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex)
        {
            Log.Warn($"加载收款码失败：{ex.Message}");
            return null;
        }
    }
}
