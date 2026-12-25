using System.Runtime.InteropServices;

namespace EkranStudio.Core.Utils;

public static class OsCompat
{
    private const uint WDA_NONE = 0x00000000;
    private const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

    public static int ParseWindowsBuild(Version? version = null)
    {
        var v = version ?? Environment.OSVersion.Version;
        return v.Major >= 10 ? v.Build : 0;
    }

    /// <summary>
    /// WDA_EXCLUDEFROMCAPTURE works properly starting with Windows 10 2004 (build 19041) and all Windows 11.
    /// On older builds (1809/1903/1909) it turns protected windows into solid black boxes in captures.
    /// </summary>
    public static bool SupportsExcludeFromCapture(int? buildOverride = null)
    {
        int build = buildOverride ?? ParseWindowsBuild();
        return build >= 19041;
    }

    public static bool IsWindows11(int? buildOverride = null)
    {
        int build = buildOverride ?? ParseWindowsBuild();
        return build >= 22000;
    }

    public static string GetWindowsDisplayName(int? buildOverride = null)
    {
        int build = buildOverride ?? ParseWindowsBuild();
        if (build <= 0) return $"Windows ({Environment.OSVersion.Version})";
        return build >= 22000 ? $"Windows 11 (сборка {build})" : $"Windows 10 (сборка {build})";
    }

    public static bool TrySetExcludeFromCapture(IntPtr hwnd, bool exclude)
    {
        if (hwnd == IntPtr.Zero) return false;
        if (exclude && !SupportsExcludeFromCapture()) return false;
        try
        {
            return SetWindowDisplayAffinity(hwnd, exclude ? WDA_EXCLUDEFROMCAPTURE : WDA_NONE);
        }
        catch
        {
            return false;
        }
    }
}
