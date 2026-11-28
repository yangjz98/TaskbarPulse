using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TaskbarPulse.Widgets;

/// <summary>
/// 从一个 exe 里抠出它自己的图标，给「助手卡片」用。
///
/// 为什么不用通用线条图标：ChatGPT / 豆包 / DSH 都有自己的品牌 logo，
/// 用户一眼就能认出来；换成星形、对话气泡这些线条反而要读文字。
/// 抠不到（比如 Claude 没装）时才退回 Fluent 字形。
/// </summary>
public static class AppIcons
{
    private static readonly Dictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 取 exe 的图标。返回 null 表示拿不到（文件不存在 / 没有图标资源）。
    /// 结果按 exe 路径缓存，卡片每弹一次不会重复抠。
    /// </summary>
    public static ImageSource? Get(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return null;
        }

        lock (Cache)
        {
            if (Cache.TryGetValue(executablePath, out var cached))
            {
                return cached;
            }

            var image = Extract(executablePath);
            Cache[executablePath] = image;
            return image;
        }
    }

    /// <summary>清空缓存（设置里换了 exe 路径时用）。</summary>
    public static void Clear()
    {
        lock (Cache)
        {
            Cache.Clear();
        }
    }

    private static ImageSource? Extract(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            // 用 SHGetFileInfo 而不是 ExtractIconEx：
            // 前者会挑「最适合当前尺寸」的那个图标（比如 32x32 或 48x48），
            // 后者固定取第一个，常常是 16x16 的小图，放大后很糊。
            var info = new NativeMethods.SHFILEINFO();
            var result = NativeMethods.SHGetFileInfo(
                path,
                0,
                ref info,
                (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.SHFILEINFO>(),
                NativeMethods.SHGFI_ICON | NativeMethods.SHGFI_LARGEICON);

            if (result == nint.Zero || info.hIcon == nint.Zero)
            {
                return null;
            }

            try
            {
                var source = Imaging.CreateBitmapSourceFromHIcon(
                    info.hIcon,
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                return source;
            }
            finally
            {
                NativeMethods.DestroyIcon(info.hIcon);
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"提取图标失败 {path}：{ex.Message}");
            return null;
        }
    }
}
