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
        // 采样区避开三处"永远有东西"的地方：
        // 1. 左端 1/4 —— 面板自己（否则会把自己的底色当成任务栏底色，面板越亮采样越亮）；
        // 2. 顶部 6px / 底部 4px —— 任务栏的上下高光边；
        // 3. 右端 1/8 —— 托盘区图标。
        var left = Math.Max(0, bitmap.Width / 4);
        var right = Math.Max(left, bitmap.Width - bitmap.Width / 8);
        var top = Math.Min(bitmap.Height - 1, 6);
        var bottom = Math.Max(top, bitmap.Height - 4);

        var samples = new List<(int R, int G, int B, int L)>(160);
        const int steps = 20;
        for (var i = 0; i < steps; i++)
        {
            for (var j = 0; j < 8; j++)
            {
                var x = left + (right - left) * i / Math.Max(1, steps - 1);
                var y = top + (bottom - top) * j / 7;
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

    /// <summary>
    /// 取截屏里**出现次数最多**的那个颜色。
    ///
    /// 任务栏底色是一片连着的纯色，图标只是零星几个点，所以"众数"比"分位数"
    /// 更贴近平铺底色：分位数总会被渐变（Win11 任务栏自带从上到下的轻微渐变）
    /// 和抗锯齿边缘带偏，众数不会。
    ///
    /// <paramref name="preferDark"/> 用来裁决平局 —— 深色主题下取更暗的一组，
    /// 浅色主题下取更亮的一组。
    /// </summary>
    public static System.Windows.Media.Color MostCommonColor(Bitmap bitmap, bool preferDark)
    {
        // 采样区避开：左端 1/4（面板自己）、顶部 6px / 底部 4px（高光边）、右端 1/8（托盘）。
        var left = Math.Max(0, bitmap.Width / 4);
        var right = Math.Max(left + 1, bitmap.Width - bitmap.Width / 8);
        var top = Math.Min(bitmap.Height - 1, 6);
        var bottom = Math.Max(top + 1, bitmap.Height - 4);

        var buckets = new Dictionary<int, int>(256);
        const int steps = 24;
        for (var i = 0; i < steps; i++)
        {
            for (var j = 0; j < 8; j++)
            {
                var x = left + (right - left) * i / Math.Max(1, steps - 1);
                var y = top + (bottom - top) * j / 7;
                if (x < 0 || x >= bitmap.Width || y < 0 || y >= bitmap.Height)
                {
                    continue;
                }

                var pixel = bitmap.GetPixel(x, y);
                // 量化到 5bit/通道：同一片底色常被抖动/抗锯齿拆成好几个相邻色值，
                // 不量化的话每种都只有一两个样本，众数就失效了。
                var key = ((pixel.R >> 3) << 10) | ((pixel.G >> 3) << 5) | (pixel.B >> 3);
                buckets[key] = buckets.TryGetValue(key, out var count) ? count + 1 : 1;
            }
        }

        if (buckets.Count == 0)
        {
            return TaskbarSurface.Default(!preferDark);
        }

        var bestKey = 0;
        var bestCount = -1;
        foreach (var pair in buckets)
        {
            if (pair.Value > bestCount)
            {
                bestCount = pair.Value;
                bestKey = pair.Key;
            }
        }

        // 把量化值还原成色块中心，并把该桶里所有样本的平均值补回来。
        var sumR = 0L;
        var sumG = 0L;
        var sumB = 0L;
        var n = 0;
        for (var i = 0; i < steps; i++)
        {
            for (var j = 0; j < 8; j++)
            {
                var x = left + (right - left) * i / Math.Max(1, steps - 1);
                var y = top + (bottom - top) * j / 7;
                if (x < 0 || x >= bitmap.Width || y < 0 || y >= bitmap.Height)
                {
                    continue;
                }

                var pixel = bitmap.GetPixel(x, y);
                var key = ((pixel.R >> 3) << 10) | ((pixel.G >> 3) << 5) | (pixel.B >> 3);
                if (key != bestKey)
                {
                    continue;
                }

                sumR += pixel.R;
                sumG += pixel.G;
                sumB += pixel.B;
                n++;
            }
        }

        if (n == 0)
        {
            return System.Windows.Media.Color.FromRgb(
                (byte)(((bestKey >> 10) & 0x1F) * 255 / 31),
                (byte)(((bestKey >> 5) & 0x1F) * 255 / 31),
                (byte)((bestKey & 0x1F) * 255 / 31));
        }

        return System.Windows.Media.Color.FromRgb((byte)(sumR / n), (byte)(sumG / n), (byte)(sumB / n));
    }
}
