using System.Runtime.InteropServices;

namespace TaskbarPulse;

// CharSet 必须显式写 Unicode：ByValTStr 在默认（Ansi）下只按 32 字节算，
// 于是结构体大小变成 72 而不是 104，szDevice 会把宽字符当单字节读，
// 结果只读到一个反斜杠、被 TrimStart 吃掉后变成空串 —— 诊断报告里 device= 一直是空的。
[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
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

    // ---- 以下是"Win32 枚举失败时"的兜底：直接问系统设置选的那几块屏 ----
    //
    // EnumDisplayMonitors 在混合 DPI、远程桌面、部分虚拟显示器（Parsec / Sunshine /
    // 显卡驱动虚拟屏）上会漏屏，行为还跟调用方线程的 DPI 上下文有关。用户反馈过
    // "两显示器只认出一个"，所以再补一条走 DisplayConfig 的路径。

    [DllImport("user32.dll")]
    internal static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);

    [DllImport("user32.dll")]
    internal static extern int QueryDisplayConfig(
        uint flags,
        ref uint numPathArrayElements,
        [Out] DISPLAYCONFIG_PATH_INFO[] pathArray,
        ref uint numModeInfoArrayElements,
        [Out] DISPLAYCONFIG_MODE_INFO[] modeInfoArray,
        nint currentTopologyId);

    internal const uint QdcOnlyActivePaths = 0x00000002;

    [StructLayout(LayoutKind.Sequential)]
    internal struct DISPLAYCONFIG_PATH_INFO
    {
        public DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo;
        public DISPLAYCONFIG_PATH_TARGET_INFO targetInfo;
        public uint flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DISPLAYCONFIG_PATH_SOURCE_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DISPLAYCONFIG_PATH_TARGET_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint outputTechnology;
        public uint rotation;
        public uint scaling;
        public DISPLAYCONFIG_RATIONAL refreshRate;
        public uint scanLineOrdering;
        public int targetAvailable;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DISPLAYCONFIG_RATIONAL
    {
        public uint Numerator;
        public uint Denominator;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DISPLAYCONFIG_MODE_INFO
    {
        public uint infoType;
        public uint id;
        public LUID adapterId;
        public DISPLAYCONFIG_MODE_INFO_UNION modeInfo;
    }

    // 联合体里最大的一块是 targetMode（44 字节），这里给足 64 字节并保持顺序布局，
    // 只当作不透明缓冲区使用 —— 我们只关心它占多大、不让 QueryDisplayConfig 越界写。
    [StructLayout(LayoutKind.Sequential)]
    internal struct DISPLAYCONFIG_MODE_INFO_UNION
    {
        public long Padding0;
        public long Padding1;
        public long Padding2;
        public long Padding3;
    }

    /// <summary>用 DisplayConfig 数一遍活动路径（= 有信号输出的显示目标）。失败返回 null。</summary>
    internal static int? CountActivePaths()
    {
        try
        {
            var status = GetDisplayConfigBufferSizes(QdcOnlyActivePaths, out var pathCount, out var modeCount);
            if (status != 0 || pathCount == 0)
            {
                return null;
            }

            var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
            var modes = new DISPLAYCONFIG_MODE_INFO[Math.Max(modeCount, 1u)];
            status = QueryDisplayConfig(QdcOnlyActivePaths, ref pathCount, paths, ref modeCount, modes, nint.Zero);
            if (status != 0)
            {
                Log.Debug($"QueryDisplayConfig 失败：{status}");
                return null;
            }

            var active = 0;
            for (var i = 0; i < pathCount; i++)
            {
                if (paths[i].targetInfo.targetAvailable != 0)
                {
                    active++;
                }
            }

            return active;
        }
        catch (Exception ex)
        {
            Log.Debug($"DisplayConfig 计数失败：{ex.Message}");
            return null;
        }
    }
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

        // Win32 枚举漏屏时说一声：用 DisplayConfig 再数一遍活动路径，
        // 数字对不上就写进日志，用户跑 --diag 时能直接看到（比如"枚举到 1 块，系统有 2 条活动路径"）。
        var activePaths = MonitorMethods.CountActivePaths();
        if (activePaths.HasValue && activePaths.Value != ordered.Count)
        {
            Log.Warn($"显示器数量不一致：EnumDisplayMonitors 得到 {ordered.Count} 块，DisplayConfig 显示 {activePaths.Value} 条活动路径。"
                + $" 枚举结果：{string.Join("；", ordered.Select(m => $"{m.Label}@{m.Device}"))}");
        }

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