using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace TaskbarPulse;

/// <summary>
/// 屏幕截屏与取色。
///
/// 为什么需要它：面板要"融进任务栏"，就必须知道任务栏此刻到底是什么颜色
/// （跟随壁纸的透明效果、跟随主题的深/浅色，甚至系统强调色都会影响它）。
/// 硬编码颜色一定会在某个主题下露馅，所以直接截一格任务栏看。
///
/// 注意：某些远程桌面 / 隐私防护工具会在屏幕上盖一层窗口，但 `CopyFromScreen`
/// 抓到的是合成后的画面，取任务栏自身的区域仍然有效。
/// </summary>
internal static class ScreenSampler
{
    /// <summary>截取指定屏幕区域；取不到（区域为空、被裁剪成 0 面积）时返回 null。</summary>
    public static Bitmap? Capture(NativeMethods.RECT rect)
    {
        var width = rect.Width;
        var height = rect.Height;
        if (width <= 0 || height <= 0)
        {
            return null;
        }

        try
        {
            var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            using var graphics = Graphics.FromImage(bitmap);
            graphics.CopyFromScreen(rect.Left, rect.Top, 0, 0, new Size(width, height), CopyPixelOperation.SourceCopy);
            return bitmap;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"截取任务栏失败：{ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// 用"抖动 + 中位数"取代表色。
    /// 中位数比平均值抗图标：任务栏里既有纯色背景也有彩色图标，
    /// 平均值会被图标拉偏，中位数不会。
    ///
    /// 采样点避开了几个"永远有东西"的位置：
    /// 屏幕最左（面板自己、天气残留）、顶部 6px 和底部 4px（任务栏的上下高光边）、
    /// 右端 1/8（托盘区）。
    /// </summary>
    public static System.Windows.Media.Color MedianColor(Bitmap bitmap)
    {
        var left = Math.Max(0, bitmap.Width / 4);
        var right = Math.Max(left, bitmap.Width - bitmap.Width / 8);
        var top = Math.Min(bitmap.Height - 1, 6);
        var bottom = Math.Max(top, bitmap.Height - 4);

        var reds = new List<int>(64);
        var greens = new List<int>(64);
        var blues = new List<int>(64);

        // 最多采 64 个点，够用且不会拖慢 UI 线程。
        const int steps = 8;
        for (var i = 0; i < steps; i++)
        {
            for (var j = 0; j < steps; j++)
            {
                var x = left + (right - left) * i / Math.Max(1, steps - 1);
                var y = top + (bottom - top) * j / Math.Max(1, steps - 1);
                if (x < 0 || x >= bitmap.Width || y < 0 || y >= bitmap.Height)
                {
                    continue;
                }

                var pixel = bitmap.GetPixel(x, y);
                reds.Add(pixel.R);
                greens.Add(pixel.G);
                blues.Add(pixel.B);
            }
        }

        if (reds.Count == 0)
        {
            return TaskbarSurface.Default(false);
        }

        reds.Sort();
        greens.Sort();
        blues.Sort();
        var mid = reds.Count / 2;
        return System.Windows.Media.Color.FromRgb((byte)reds[mid], (byte)greens[mid], (byte)blues[mid]);
    }

    /// <summary>
    /// 从截屏里取三分之二分位色：比中位数更接近"任务栏本色"。
    /// 任务栏里图标占的面积不大但颜色很亮，用中位数会被拉暗；取偏亮的分位数
    /// 更贴近平铺底色。（浅色主题下调用方会传 <paramref name="preferDark"/> = false 反向取值。）
    /// </summary>
    public static System.Windows.Media.Color QuantileColor(Bitmap bitmap, bool preferDark)
    {
        var left = Math.Max(0, bitmap.Width / 4);
        var right = Math.Max(left, bitmap.Width - bitmap.Width / 8);
        var top = Math.Min(bitmap.Height - 1, 6);
        var bottom = Math.Max(top, bitmap.Height - 4);

        var samples = new List<(int R, int G, int B, int L)>(128);
        const int steps = 12;
        for (var i = 0; i < steps; i++)
        {
            for (var j = 0; j < 4; j++)
            {
                var x = left + (right - left) * i / Math.Max(1, steps - 1);
                var y = top + (bottom - top) * j;
                if (x < 0 || x >= bitmap.Width || y < 0 || y >= bitmap.Height)
                {
                    continue;
                }

                var pixel = bitmap.GetPixel(x, y);
                var l = (int)(0.2126 * pixel.R + 0.7152 * pixel.G + 0.0722 * pixel.B);
                samples.Add((pixel.R, pixel.G, pixel.B, l));
            }
        }

        if (samples.Count == 0)
        {
            return TaskbarSurface.Default(false);
        }

        samples.Sort((a, b) => a.L.CompareTo(b.L));
        // 深色任务栏取偏亮的一档（去掉 icon 的极暗像素），浅色任务栏取偏暗的一档。
        var index = preferDark
            ? Math.Min(samples.Count - 1, samples.Count * 2 / 3)
            : Math.Max(0, samples.Count / 3);
        var pick = samples[index];
        return System.Windows.Media.Color.FromRgb((byte)pick.R, (byte)pick.G, (byte)pick.B);
    }
}
