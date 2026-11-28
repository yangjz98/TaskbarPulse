using System;
using System.IO;
using System.Runtime.InteropServices;

namespace TaskbarPulse;

/// <summary>系统主题（浅色/深色）。</summary>
public enum SystemTheme
{
    Dark = 0,
    Light = 1,
}

/// <summary>从注册表读取系统主题与任务栏透明效果等外观信息。</summary>
public static class ThemeHelper
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string DwmKey = @"Software\Microsoft\Windows\CurrentVersion\Dwm";
    private const string ExplorerAdvancedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    private static readonly nint HkeyCurrentUser = unchecked((nint)0x80000001);
    private const int KeyRead = 0x20019;
    private const int RegDword = 4;

    public static SystemTheme CurrentTheme =>
        ReadDword(PersonalizeKey, "SystemUsesLightTheme", 0) != 0 ? SystemTheme.Light : SystemTheme.Dark;

    /// <summary>
    /// 应用（窗口/卡片/浮层）层面的深浅，对应系统「设置 → 个性化 → 颜色 → 默认应用模式」。
    ///
    /// 注意它跟 <see cref="CurrentTheme"/> 是两个不同的开关：前者管任务栏和开始菜单，
    /// 后者管应用窗口，用户完全可以把任务栏设成深色、应用设成浅色。
    /// 我们的通知卡、助手卡片、设置窗口属于「应用」，所以看这个。
    /// </summary>
    public static SystemTheme AppTheme
    {
        get
        {
            // 没写这个值时按系统主题兜底，避免老系统上默认成浅色。
            var fallback = CurrentTheme == SystemTheme.Light ? 1 : 0;
            return ReadDword(PersonalizeKey, "AppsUseLightTheme", fallback) != 0 ? SystemTheme.Light : SystemTheme.Dark;
        }
    }

    /// <summary>应用是否该用深色。高对比度一律按深色处理（保证文字对比度）。</summary>
    public static bool AppIsDark => AppTheme == SystemTheme.Dark || System.Windows.SystemParameters.HighContrast;

    public static bool TaskbarTransparencyEnabled => ReadDword(PersonalizeKey, "EnableTransparency", 1) != 0;

    public static bool SmallTaskbarButtons => ReadDword(ExplorerAdvancedKey, "TaskbarSmallIcons", 0) != 0;

    /// <summary>读取系统强调色（ABGR 存储），用于默认配色。</summary>
    public static System.Windows.Media.Color? TryGetAccentColor()
    {
        var accent = ReadDword(DwmKey, "AccentColor", -1);
        if (accent < 0)
        {
            return null;
        }

        var a = (byte)((accent >> 24) & 0xFF);
        var b = (byte)((accent >> 16) & 0xFF);
        var g = (byte)((accent >> 8) & 0xFF);
        var r = (byte)(accent & 0xFF);
        if (a == 0)
        {
            a = 0xFF;
        }

        return System.Windows.Media.Color.FromArgb(a, r, g, b);
    }

    private static int ReadDword(string subKey, string valueName, int fallback)
    {
        if (RegOpenKeyExW(HkeyCurrentUser, subKey, 0, KeyRead, out var key) != 0)
        {
            return fallback;
        }

        try
        {
            unsafe
            {
                var type = 0;
                var data = 0;
                var size = sizeof(int);
                if (RegQueryValueExW(key, valueName, nint.Zero, &type, (byte*)&data, &size) != 0)
                {
                    return fallback;
                }

                return type == RegDword ? data : fallback;
            }
        }
        finally
        {
            RegCloseKey(key);
        }
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int RegOpenKeyExW(nint hKey, string lpSubKey, int ulOptions, int samDesired, out nint phkResult);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern unsafe int RegQueryValueExW(nint hKey, string? lpValueName, nint lpReserved, int* lpType, byte* lpData, int* lpcbData);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern int RegCloseKey(nint hKey);
}
