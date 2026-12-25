using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using EkranStudio.Core.Models;

namespace EkranStudio.Core.Capture;

public static class SourceEnumerator
{
    private const int MONITORINFOF_PRIMARY = 1;
    private const int MDT_EFFECTIVE_DPI = 0;
    private const uint GW_OWNER = 4;
    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    private const int DWMWA_CLOAKED = 14;
    private const uint PW_RENDERFULLCONTENT = 2;
    private const uint BI_RGB = 0;
    private const uint DIB_RGB_COLORS = 0;
    private const int SRCCOPY = 0x00CC0020;
    private const int CAPTUREBLT = 0x40000000;
    private const int CURSOR_SHOWING = 0x00000001;
    private const int DI_NORMAL = 0x0003;

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left, Top, Right, Bottom;
        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CURSORINFO
    {
        public int cbSize;
        public int flags;
        public IntPtr hCursor;
        public POINT ptScreenPos;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        [MarshalAs(UnmanagedType.Bool)]
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX lpmi);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    public static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

    public static bool GetExtendedWindowRect(IntPtr hWnd, out RECT rect)
    {
        if (DwmGetWindowAttribute(hWnd, DWMWA_EXTENDED_FRAME_BOUNDS, out rect, Marshal.SizeOf<RECT>()) == 0
            && rect.Width > 0 && rect.Height > 0)
        {
            return true;
        }
        return GetWindowRect(hWnd, out rect);
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorInfo(ref CURSORINFO pci);

    [DllImport("user32.dll")]
    private static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO piconinfo);

    [DllImport("user32.dll")]
    private static extern bool DrawIconEx(IntPtr hdc, int xLeft, int yTop, IntPtr hIcon, int cxWidth, int cyWidth, uint istepIfAniCur, IntPtr hbrFlickerFreeDraw, uint diFlags);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("user32.dll")]
    public static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    public static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    public static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    public static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);

    [DllImport("gdi32.dll")]
    public static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

    [DllImport("gdi32.dll")]
    public static extern bool BitBlt(IntPtr hdcDest, int xDest, int yDest, int w, int h, IntPtr hdcSrc, int xSrc, int ySrc, int rop);

    [DllImport("gdi32.dll")]
    public static extern bool PatBlt(IntPtr hdc, int x, int y, int width, int height, uint rop);

    [DllImport("user32.dll")]
    public static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam, uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

    public static List<MonitorInfoItem> GetMonitors()
    {
        var list = new List<MonitorInfoItem>();
        int idx = 1;

        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr _, ref RECT _, IntPtr _) =>
        {
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfo(hMon, ref mi))
            {
                double scale = 1.0;
                try
                {
                    if (GetDpiForMonitor(hMon, MDT_EFFECTIVE_DPI, out uint dpiX, out _) == 0 && dpiX > 0)
                    {
                        scale = Math.Round(dpiX / 96.0, 2);
                    }
                }
                catch
                {
                    scale = 1.0;
                }

                bool isPrimary = (mi.dwFlags & MONITORINFOF_PRIMARY) != 0;
                string suffix = isPrimary ? " (основной)" : string.Empty;
                list.Add(new MonitorInfoItem
                {
                    DeviceName = mi.szDevice,
                    DisplayName = $"Экран {idx}{suffix} — {mi.rcMonitor.Width}×{mi.rcMonitor.Height}",
                    Left = mi.rcMonitor.Left,
                    Top = mi.rcMonitor.Top,
                    Width = mi.rcMonitor.Width,
                    Height = mi.rcMonitor.Height,
                    ScaleFactor = scale,
                    IsPrimary = isPrimary,
                });
                idx++;
            }
            return true;
        }, IntPtr.Zero);

        return list
            .OrderByDescending(m => m.IsPrimary)
            .ThenBy(m => m.Left)
            .ToList();
    }

    public static List<WindowInfoItem> GetWindows()
    {
        var list = new List<WindowInfoItem>();
        uint currentPid = (uint)Environment.ProcessId;

        EnumWindows((hWnd, _) =>
        {
            if (!IsWindowVisible(hWnd) || IsIconic(hWnd)) return true;
            if (GetWindow(hWnd, GW_OWNER) != IntPtr.Zero) return true;

            int len = GetWindowTextLength(hWnd);
            if (len <= 0) return true;

            // Skip cloaked UWP/background shell windows
            if (DwmGetWindowAttribute(hWnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
            {
                return true;
            }

            GetWindowThreadProcessId(hWnd, out uint pid);
            if (pid == currentPid) return true;

            if (!GetWindowRect(hWnd, out RECT rect) || rect.Width < 120 || rect.Height < 80)
            {
                return true;
            }

            var sb = new StringBuilder(len + 1);
            GetWindowText(hWnd, sb, sb.Capacity);
            string title = sb.ToString().Trim();
            if (string.IsNullOrEmpty(title)) return true;
            if (title is "Program Manager" or "Windows Input Experience" or "Settings") return true;

            string procName = string.Empty;
            try
            {
                using var proc = Process.GetProcessById((int)pid);
                procName = proc.ProcessName;
            }
            catch
            {
                // ignore access denied
            }

            list.Add(new WindowInfoItem
            {
                Handle = hWnd.ToInt64(),
                Title = title,
                ProcessName = procName,
                Width = rect.Width,
                Height = rect.Height,
                IconPng = TryGetWindowIconPng(hWnd),
            });

            return true;
        }, IntPtr.Zero);

        return list.OrderBy(w => w.Title, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static void DrawCursorOnHdc(IntPtr hdc, int captureOriginX, int captureOriginY, double scaleX = 1.0, double scaleY = 1.0)
    {
        var ci = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (!GetCursorInfo(ref ci) || (ci.flags & CURSOR_SHOWING) == 0 || ci.hCursor == IntPtr.Zero)
        {
            return;
        }

        int hotX = 0, hotY = 0;
        if (GetIconInfo(ci.hCursor, out ICONINFO ii))
        {
            hotX = ii.xHotspot;
            hotY = ii.yHotspot;
            if (ii.hbmMask != IntPtr.Zero) DeleteObject(ii.hbmMask);
            if (ii.hbmColor != IntPtr.Zero) DeleteObject(ii.hbmColor);
        }

        int drawX = (int)Math.Round((ci.ptScreenPos.X - hotX - captureOriginX) * scaleX);
        int drawY = (int)Math.Round((ci.ptScreenPos.Y - hotY - captureOriginY) * scaleY);
        DrawIconEx(hdc, drawX, drawY, ci.hCursor, 0, 0, 0, IntPtr.Zero, DI_NORMAL);
    }

    public static byte[]? CapturePreviewPng(CaptureMode mode, MonitorInfoItem? monitor, RegionRect? region, IntPtr windowHandle, int maxWidth = 640)
    {
        try
        {
            if (mode == CaptureMode.Window && windowHandle != IntPtr.Zero)
            {
                if (!GetWindowRect(windowHandle, out RECT rect) || rect.Width < 16 || rect.Height < 16)
                    return null;
                using var bmp = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    IntPtr hdc = g.GetHdc();
                    try
                    {
                        bool ok = PrintWindow(windowHandle, hdc, PW_RENDERFULLCONTENT);
                        if (!ok)
                        {
                            IntPtr screenDc = GetDC(IntPtr.Zero);
                            BitBlt(hdc, 0, 0, rect.Width, rect.Height, screenDc, rect.Left, rect.Top, SRCCOPY | CAPTUREBLT);
                            ReleaseDC(IntPtr.Zero, screenDc);
                        }
                    }
                    finally
                    {
                        g.ReleaseHdc(hdc);
                    }
                }
                return ResizeToPngBytes(bmp, maxWidth);
            }

            int sx, sy, sw, sh;
            if (mode == CaptureMode.Region && region is not null && region.Width >= 16 && region.Height >= 16)
            {
                sx = region.MonitorLeft + region.X;
                sy = region.MonitorTop + region.Y;
                sw = region.Width;
                sh = region.Height;
            }
            else if (monitor is not null)
            {
                sx = monitor.Left;
                sy = monitor.Top;
                sw = monitor.Width;
                sh = monitor.Height;
            }
            else
            {
                return null;
            }

            using var screenBmp = new Bitmap(sw, sh, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(screenBmp))
            {
                g.CopyFromScreen(sx, sy, 0, 0, new Size(sw, sh), CopyPixelOperation.SourceCopy);
            }
            return ResizeToPngBytes(screenBmp, maxWidth);
        }
        catch
        {
            return null;
        }
    }

    private static byte[] ResizeToPngBytes(Bitmap src, int maxWidth)
    {
        if (src.Width <= maxWidth)
        {
            using var ms = new MemoryStream();
            src.Save(ms, ImageFormat.Png);
            return ms.ToArray();
        }
        int tw = maxWidth;
        int th = Math.Max(1, (int)Math.Round(src.Height * (maxWidth / (double)src.Width)));
        using var resized = new Bitmap(tw, th, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(resized))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
            g.DrawImage(src, 0, 0, tw, th);
        }
        using var outMs = new MemoryStream();
        resized.Save(outMs, ImageFormat.Png);
        return outMs.ToArray();
    }

    public static (IntPtr MemDc, IntPtr Dib, IntPtr Bits) CreateTopDownBgraDib(IntPtr compatibleDc, int width, int height)
    {
        IntPtr memDc = CreateCompatibleDC(compatibleDc);
        var bi = new BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
            biWidth = width,
            biHeight = -height, // negative = top-down BGRA
            biPlanes = 1,
            biBitCount = 32,
            biCompression = BI_RGB,
        };
        IntPtr dib = CreateDIBSection(memDc, ref bi, DIB_RGB_COLORS, out IntPtr bits, IntPtr.Zero, 0);
        return (memDc, dib, bits);
    }

    private static byte[]? TryGetWindowIconPng(IntPtr hwnd)
    {
        try
        {
            SendMessageTimeout(hwnd, 0x007F, (IntPtr)2, IntPtr.Zero, 0x0002, 50, out IntPtr hIcon); // WM_GETICON ICON_SMALL2
            if (hIcon == IntPtr.Zero)
            {
                SendMessageTimeout(hwnd, 0x007F, (IntPtr)1, IntPtr.Zero, 0x0002, 50, out hIcon); // ICON_BIG
            }
            if (hIcon == IntPtr.Zero) return null;

            using var icon = Icon.FromHandle(hIcon);
            using var bmp = icon.ToBitmap();
            using var ms = new MemoryStream();
            bmp.Save(ms, ImageFormat.Png);
            return ms.ToArray();
        }
        catch
        {
            return null;
        }
    }
}
