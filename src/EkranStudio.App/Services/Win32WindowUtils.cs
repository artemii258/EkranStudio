using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using EkranStudio.Core.Utils;

namespace EkranStudio.App.Services;

public static class Win32WindowUtils
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int SWP_NOMOVE = 0x0002;
    private const int SWP_NOSIZE = 0x0001;
    private const int SWP_NOACTIVATE = 0x0010;
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const int MDT_EFFECTIVE_DPI = 0;
    private static readonly IntPtr HWND_TOPMOST = new(-1);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool MoveWindow(IntPtr hWnd, int X, int Y, int nWidth, int nHeight, bool bRepaint);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    public static IntPtr GetHandle(Window window) => new WindowInteropHelper(window).Handle;

    public static double GetDpiScaleForPoint(int physicalX, int physicalY)
    {
        try
        {
            IntPtr hMon = MonitorFromPoint(new POINT { X = physicalX, Y = physicalY }, MONITOR_DEFAULTTONEAREST);
            if (hMon != IntPtr.Zero && GetDpiForMonitor(hMon, MDT_EFFECTIVE_DPI, out uint dpiX, out _) == 0 && dpiX > 0)
            {
                return dpiX / 96.0;
            }
        }
        catch
        {
            // Fallback on older systems
        }
        return 1.0;
    }

    public static (int Left, int Top, int Width, int Height) GetExtendedWindowBounds(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return (0, 0, 0, 0);
        if (DwmGetWindowAttribute(hwnd, 9, out RECT rect, Marshal.SizeOf<RECT>()) == 0
            && rect.Right > rect.Left && rect.Bottom > rect.Top)
        {
            return (rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
        }
        if (GetWindowRect(hwnd, out rect))
        {
            return (rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
        }
        return (0, 0, 0, 0);
    }

    public static void MakeClickThroughOverlay(Window window, bool excludeFromCapture = true)
    {
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, exStyle | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
        if (excludeFromCapture)
        {
            OsCompat.TrySetExcludeFromCapture(hwnd, true);
        }
        SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    public static void MakeToolOverlay(Window window, bool excludeFromCapture)
    {
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, exStyle | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
        OsCompat.TrySetExcludeFromCapture(hwnd, excludeFromCapture);
        SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    public static (int Left, int Top, int Width, int Height)? GetWindowRectPhysical(Window window)
    {
        var hwnd = GetHandle(window);
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out RECT rect)) return null;
        return (rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
    }

    public static void SetBoundsPhysical(Window window, int left, int top, int width, int height)
    {
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        MoveWindow(hwnd, left, top, width, height, true);
    }

    public static void SetTopMostNoActivate(Window window)
    {
        var hwnd = GetHandle(window);
        if (hwnd != IntPtr.Zero)
        {
            SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }
    }
}
