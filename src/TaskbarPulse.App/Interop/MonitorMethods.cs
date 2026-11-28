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
}
