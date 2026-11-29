using System.Runtime.InteropServices;
using System.Text;

namespace TaskbarPulse;

/// <summary>
/// "这台机器的显示拓扑到底是什么样"的低层查询。
///
/// 之所以要这么多种来源，是因为 <c>EnumDisplayMonitors</c> 只返回**已经启用并为桌面贡献像素**
/// 的显示器：被 OrayIddDriver / Parsec / Sunshine 之类虚拟显示器抢占、或者暂时被禁用但线仍插着的屏，
/// 它一个都不会报。用户说的"两块屏只认出一块"，通常就是这种"物理接了两个、系统只有一个在输出"。
/// </summary>
internal static class MonitorQuery
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevicesW(string? device, uint deviceNumber, ref DISPLAY_DEVICE displayDevice, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplaySettingsW(string? deviceName, int modeNum, ref DEVMODE devMode);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int cb;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;

        public uint StateFlags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;

        public short dmSpecVersion;
        public short dmDriverVersion;
        public short dmSize;
        public short dmDriverExtra;
        public int dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public int dmDisplayOrientation;
        public int dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;

        public short dmLogPixels;
        public int dmBitsPerPel;
        public int dmPelsWidth;
        public int dmPelsHeight;
        public int dmDisplayFlags;
        public int dmDisplayFrequency;
        public int dmICMMethod;
        public int dmICMIntent;
        public int dmMediaType;
        public int dmDitherType;
        public int dmReserved1;
        public int dmReserved2;
        public int dmPanningWidth;
        public int dmPanningHeight;
    }

    private const uint DisplayDeviceAttachedToDesktop = 0x00000001;
    private const uint DisplayDevicePrimaryDevice = 0x00000004;
    private const uint DisplayDeviceMirroringDriver = 0x00000008;
    private const uint DisplayDeviceRemoteDesktop = 0x00000020;

    /// <summary>适配器 → 显示器，含未启用、已断开、镜像的各种状态。</summary>
    public static IReadOnlyList<string> DescribeAdapters()
    {
        var lines = new List<string>();

        for (uint adapter = 0; adapter < 16; adapter++)
        {
            var adapterInfo = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
            if (!EnumDisplayDevicesW(null, adapter, ref adapterInfo, 0))
            {
                break;
            }

            lines.Add($"[适配器 {adapter}] {adapterInfo.DeviceName} | {adapterInfo.DeviceString} | 状态={DescribeFlags(adapterInfo.StateFlags)}");

            for (uint monitor = 0; monitor < 16; monitor++)
            {
                var monitorInfo = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
                if (!EnumDisplayDevicesW(adapterInfo.DeviceName, monitor, ref monitorInfo, 0))
                {
                    break;
                }

                lines.Add($"    └ [{monitor}] {monitorInfo.DeviceString} | 状态={DescribeFlags(monitorInfo.StateFlags)} | ID={monitorInfo.DeviceID}");
            }

            // 桌面分辨率只在适配器级别能问到。
            var mode = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
            if (EnumDisplaySettingsW(adapterInfo.DeviceName, -1, ref mode))
            {
                lines.Add($"    桌面模式：{mode.dmPelsWidth}×{mode.dmPelsHeight} @{mode.dmDisplayFrequency}Hz 位置=({mode.dmPositionX},{mode.dmPositionY})");
            }
        }

        if (lines.Count == 0)
        {
            lines.Add("EnumDisplayDevices 没有返回任何适配器");
        }

        return lines;
    }

    /// <summary>用 WMI 问显卡与它当前的输出分辨率（能看出是不是虚拟显示驱动）。</summary>
    public static IReadOnlyList<string> DescribeVideoControllers()
    {
        var lines = new List<string>();
        try
        {
            using var searcher = new System.Management.ManagementObjectSearcher(
                "SELECT Name, CurrentHorizontalResolution, CurrentVerticalResolution, DriverVersion FROM Win32_VideoController");
            foreach (System.Management.ManagementObject item in searcher.Get())
            {
                var name = item["Name"]?.ToString() ?? "?";
                var h = item["CurrentHorizontalResolution"]?.ToString() ?? "-";
                var v = item["CurrentVerticalResolution"]?.ToString() ?? "-";
                var driver = item["DriverVersion"]?.ToString() ?? "-";
                lines.Add($"{name} | 当前输出 {h}×{v} | 驱动 {driver}");
            }
        }
        catch (Exception ex)
        {
            lines.Add($"WMI 查询失败：{ex.Message}");
        }

        return lines;
    }

    /// <summary>DisplayConfig 的路径数：只有活动路径、以及包含"已连接但未启用"的全部路径。</summary>
    public static IReadOnlyList<string> DescribeDisplayPaths()
    {
        var lines = new List<string>();

        foreach (var (flags, label) in new[]
                 {
                     (MonitorMethods.QdcOnlyActivePaths, "仅活动路径"),
                     (0u, "全部路径（含未启用/已断开）"),
                 })
        {
            var status = MonitorMethods.GetDisplayConfigBufferSizes(flags, out var pathCount, out var modeCount);
            if (status != 0)
            {
                lines.Add($"{label}：读取失败（{status}）");
                continue;
            }

            lines.Add($"{label}：{pathCount} 条路径，{modeCount} 个模式");
        }

        return lines;
    }

    private static string DescribeFlags(uint flags)
    {
        var parts = new List<string>();
        if ((flags & DisplayDeviceAttachedToDesktop) != 0)
        {
            parts.Add("已接入桌面");
        }

        if ((flags & DisplayDevicePrimaryDevice) != 0)
        {
            parts.Add("主适配器");
        }

        if ((flags & DisplayDeviceMirroringDriver) != 0)
        {
            parts.Add("镜像驱动");
        }

        if ((flags & DisplayDeviceRemoteDesktop) != 0)
        {
            parts.Add("远程桌面");
        }

        return parts.Count == 0 ? "未启用" : string.Join("/", parts);
    }

    /// <summary>把上面几段拼成一段纯文本，诊断报告里直接贴。</summary>
    public static string Describe()
    {
        var builder = new StringBuilder();
        foreach (var line in DescribeAdapters())
        {
            builder.AppendLine(line);
        }

        return builder.ToString();
    }
}
