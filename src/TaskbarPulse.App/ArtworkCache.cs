using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TaskbarPulse;

/// <summary>封面加载、主色提取与背景模糊（结果按缓存键复用）。</summary>
public static class ArtworkCache
{
    private static readonly ConcurrentDictionary<string, ImageSource> Images = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, System.Windows.Media.Color> Accents = new(StringComparer.Ordinal);
    private static readonly ConcurrentQueue<string> Order = new();
    private const int MaxEntries = 64;

    /// <summary>把原始图片字节解码成可冻结的 WPF 图像。</summary>
    public static ImageSource? FromBytes(byte[]? bytes, string key)
    {
        if (bytes is null || bytes.Length == 0)
        {
            return null;
        }

        if (Images.TryGetValue(key, out var cached))
        {
            return cached;
        }

        try
        {
            using var stream = new MemoryStream(bytes);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            Remember(key, image);
            return image;
        }
        catch (Exception ex)
        {
            Log.Debug($"封面解码失败：{ex.Message}");
            return null;
        }
    }

    /// <summary>生成放大的模糊封面，用作面板背景。</summary>
    public static ImageSource? BlurredBackground(byte[]? bytes, string key, int width, int height)
    {
        if (bytes is null || bytes.Length == 0 || width <= 0 || height <= 0)
        {
            return null;
        }

        var cacheKey = $"{key}#blur{width}x{height}";
        if (Images.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        try
        {
            using var stream = new MemoryStream(bytes);
            using var source = new Bitmap(stream);
            using var canvas = new Bitmap(64, 64, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(canvas))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;

                // 把封面拉伸铺满后叠加多层模糊 + 压暗，做出「毛玻璃」底色。
                var scale = Math.Max(64 / (double)source.Width, 64 / (double)source.Height);
                var w = (int)Math.Ceiling(source.Width * scale);
                var h = (int)Math.Ceiling(source.Height * scale);
                var x = (64 - w) / 2;
                var y = (64 - h) / 2;
                g.DrawImage(source, new System.Drawing.Rectangle(x, y, w, h));

                using var dark = new SolidBrush(System.Drawing.Color.FromArgb(110, 0, 0, 0));
                g.FillRectangle(dark, 0, 0, 64, 64);
            }

            using var blurred = BoxBlur(canvas, 3);
            var bitmap = ToBitmapSource(blurred);
            Remember(cacheKey, bitmap);
            return bitmap;
        }
        catch (Exception ex)
        {
            Log.Debug($"背景生成失败：{ex.Message}");
            return null;
        }
    }

    /// <summary>从封面提取一个饱和度适中的主色，用作进度条/按钮强调色。</summary>
    public static System.Windows.Media.Color? DominantColor(byte[]? bytes, string key)
    {
        if (bytes is null || bytes.Length == 0)
        {
            return null;
        }

        if (Accents.TryGetValue(key, out var cached))
        {
            return cached;
        }

        try
        {
            using var stream = new MemoryStream(bytes);
            using var bitmap = new Bitmap(stream);
            using var small = new Bitmap(bitmap, new System.Drawing.Size(24, 24));
            var buckets = new Dictionary<int, (int Count, long R, long G, long B)>();
            for (var y = 0; y < small.Height; y++)
            {
                for (var x = 0; x < small.Width; x++)
                {
                    var pixel = small.GetPixel(x, y);
                    if (pixel.A < 128)
                    {
                        continue;
                    }

                    var r = pixel.R;
                    var g = pixel.G;
                    var b = pixel.B;
                    var max = Math.Max(r, Math.Max(g, b));
                    var min = Math.Min(r, Math.Min(g, b));
                    var saturation = max == 0 ? 0 : (max - min) / (double)max;
                    var brightness = max / 255.0;
                    if (saturation < 0.15 || brightness < 0.12 || brightness > 0.96)
                    {
                        continue;
                    }

                    var bucketKey = (r >> 5) << 10 | (g >> 5) << 5 | (b >> 5);
                    if (buckets.TryGetValue(bucketKey, out var bucket))
                    {
                        buckets[bucketKey] = (bucket.Count + 1, bucket.R + r, bucket.G + g, bucket.B + b);
                    }
                    else
                    {
                        buckets[bucketKey] = (1, r, g, b);
                    }
                }
            }

            if (buckets.Count == 0)
            {
                return null;
            }

            var best = buckets.Values.OrderByDescending(v => v.Count).First();
            var color = System.Windows.Media.Color.FromRgb(
                (byte)(best.R / best.Count),
                (byte)(best.G / best.Count),
                (byte)(best.B / best.Count));
            Accents[key] = color;
            return color;
        }
        catch (Exception ex)
        {
            Log.Debug($"主色提取失败：{ex.Message}");
            return null;
        }
    }

    private static Bitmap BoxBlur(Bitmap input, int radius)
    {
        var width = input.Width;
        var height = input.Height;
        var result = new Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        var source = new int[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                source[y * width + x] = input.GetPixel(x, y).ToArgb();
            }
        }

        var temp = new int[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                long a = 0, r = 0, g = 0, b = 0;
                var count = 0;
                for (var dx = -radius; dx <= radius; dx++)
                {
                    var sx = Math.Clamp(x + dx, 0, width - 1);
                    var c = System.Drawing.Color.FromArgb(source[y * width + sx]);
                    a += c.A;
                    r += c.R;
                    g += c.G;
                    b += c.B;
                    count++;
                }

                temp[y * width + x] = System.Drawing.Color.FromArgb(
                    (int)(a / count), (int)(r / count), (int)(g / count), (int)(b / count)).ToArgb();
            }
        }

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                long a = 0, r = 0, g = 0, b = 0;
                var count = 0;
                for (var dy = -radius; dy <= radius; dy++)
                {
                    var sy = Math.Clamp(y + dy, 0, height - 1);
                    var c = System.Drawing.Color.FromArgb(temp[sy * width + x]);
                    a += c.A;
                    r += c.R;
                    g += c.G;
                    b += c.B;
                    count++;
                }

                result.SetPixel(x, y, System.Drawing.Color.FromArgb(
                    (int)(a / count), (int)(r / count), (int)(g / count), (int)(b / count)));
            }
        }

        return result;
    }

    private static BitmapSource ToBitmapSource(Bitmap bitmap)
    {
        using var memory = new MemoryStream();
        bitmap.Save(memory, ImageFormat.Png);
        memory.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = memory;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private static void Remember(string key, ImageSource image)
    {
        Images[key] = image;
        Order.Enqueue(key);
        while (Order.Count > MaxEntries)
        {
            if (!Order.TryDequeue(out var oldest))
            {
                break;
            }

            Images.TryRemove(oldest, out _);
            Accents.TryRemove(oldest, out _);
        }
    }
}
