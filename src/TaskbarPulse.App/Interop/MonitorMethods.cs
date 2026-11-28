using System.Runtime.InteropServices;

namespace TaskbarPulse;

[StructLayout(LayoutKind.Sequential)]
internal struct MONITORINFOEXW
{
    public int cbSize;
    public NativeMethods.RECT rcMonitor;
    public NativeMethods.RECT rcWork;
    public uint dwFlags;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
    public string szDevice;
}

internal static class MonitorMethods
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetMonitorInfoW(nint hMonitor, ref MONITORINFOEXW lpmi);

    [DllImport("user32.dll")]
    internal static extern nint MonitorFromPoint(POINT pt, uint dwFlags);

    [StructLayout(LayoutKind.Sequential)]
    internal struct POINT
    {
        public int X;
        public int Y;

        public POINT(int x, int y)
        {
            X = x;
            Y = y;
        }
    }

    internal static bool TryGetMonitorFull(nint monitor, out MONITORINFOEXW info)
    {
        info = new MONITORINFOEXW
        {
            cbSize = Marshal.SizeOf<MONITORINFOEXW>(),
            szDevice = string.Empty,
        };
        return monitor != nint.Zero && GetMonitorInfoW(monitor, ref info);
    }

    /// <summary>枚举所有显示器。回调用 false 继续，true 停止。</summary>
    internal delegate bool MonitorEnumProc(nint hMonitor, nint hdc, ref NativeMethods.RECT rect, nint data);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool EnumDisplayMonitors(nint hdc, nint clip, MonitorEnumProc callback, nint data);
}

/// <summary>
/// 一台显示器的描述。用来给「面板放哪块屏」「弹窗放哪块屏」做下拉选项。
/// </summary>
public sealed record MonitorInfo(
    int Index,
    string Device,
    NativeMethods.RECT Bounds,
    NativeMethods.RECT WorkArea,
    bool IsPrimary,
    string DisplayName)
{
    /// <summary>下拉里显示的文字，例如「1 · 主显示器 2560×1440」。</summary>
    public string Label =>
        $"{Index + 1} · {(IsPrimary ? "主显示器" : "副显示器")} {Bounds.Width}×{Bounds.Height}";

    public override string ToString() => Label;
}

/// <summary>列显示器。索引从 0 开始，顺序稳定（主屏在前）。</summary>
public static class Monitors
{
    /// <summary>当前连接的所有显示器；顺序固定为主屏在前、其余按枚举顺序。</summary>
    public static IReadOnlyList<MonitorInfo> All()
    {
        var found = new List<MonitorInfo>();

        bool Callback(nint hMonitor, nint hdc, ref NativeMethods.RECT rect, nint data)
        {
            if (MonitorMethods.TryGetMonitorFull(hMonitor, out var info))
            {
                var isPrimary = (info.dwFlags & 1) != 0; // MONITORINFOF_PRIMARY
                var device = info.szDevice ?? string.Empty;
                found.Add(new MonitorInfo(
                    found.Count,
                    device,
                    info.rcMonitor,
                    info.rcWork,
                    isPrimary,
                    DescribeDevice(device, info.rcMonitor)));
            }

            return true;
        }

        try
        {
            MonitorMethods.EnumDisplayMonitors(nint.Zero, nint.Zero, Callback, nint.Zero);
        }
        catch (Exception ex)
        {
            Log.Warn($"枚举显示器失败：{ex.Message}");
        }

        if (found.Count == 0)
        {
            // 兜底：至少给出主屏，避免 UI 里一个选项都没有。
            var metrics = SystemParametersFallback.Primary();
            if (metrics.Width > 0 && metrics.Height > 0)
            {
                found.Add(new MonitorInfo(0, string.Empty, metrics, metrics, true, "主显示器"));
            }
        }

        // 主屏排前面，其余保持枚举顺序；索引按这个顺序重排，
        // 这样 users 在设置里看到的「1 号屏」永远是主屏，不会因为插拔显示器乱跳。
        var ordered = found
            .OrderByDescending(m => m.IsPrimary)
            .Select((m, i) => m with { Index = i })
            .ToList();

        return ordered;
    }

    /// <summary>按索引取显示器；越界时回落到主屏。</summary>
    public static MonitorInfo Resolve(int index)
    {
        var all = All();
        if (all.Count == 0)
        {
            var metrics = SystemParametersFallback.Primary();
            return new MonitorInfo(0, string.Empty, metrics, metrics, true, "主显示器");
        }

        return all.FirstOrDefault(m => m.Index == index) ?? all[0];
    }

    private static string DescribeDevice(string device, NativeMethods.RECT bounds)
        => string.IsNullOrWhiteSpace(device)
            ? $"{bounds.Width}×{bounds.Height}"
            : device.TrimStart('\\', '.', '\\');
}
/// <summary>零显示器时拿主屏尺寸兜底（正常情况下用不到）。</summary>
internal static class SystemParametersFallback
{
    internal static NativeMethods.RECT Primary()
    {
        var w = NativeMethods.GetSystemMetrics(0); // SM_CXSCREEN
        var h = NativeMethods.GetSystemMetrics(1); // SM_CYSCREEN
        return new NativeMethods.RECT { Left = 0, Top = 0, Right = w, Bottom = h };
    }
}