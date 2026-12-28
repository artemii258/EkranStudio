using EkranStudio.Core.Models;

namespace EkranStudio.Core.Utils;

public static class RegionMath
{
    public const int MinRegionSize = 64;

    public static int MakeEven(double value)
    {
        int rounded = (int)Math.Round(value);
        return Math.Max(2, rounded & ~1);
    }

    public static int MakeEvenMin(double value, int minSize = MinRegionSize)
    {
        int minEven = minSize & ~1;
        int rounded = (int)Math.Round(value) & ~1;
        return Math.Max(minEven, rounded);
    }

    /// <summary>
    /// Normalizes a dragged rectangle inside a display (physical or logical bounds),
    /// handling negative drag directions, clamping to bounds, and enforcing minimum size.
    /// </summary>
    public static (int X, int Y, int Width, int Height) NormalizeRect(
        double rawX,
        double rawY,
        double rawWidth,
        double rawHeight,
        int boundsWidth,
        int boundsHeight,
        int minSize = MinRegionSize)
    {
        double x1 = rawWidth >= 0 ? rawX : rawX + rawWidth;
        double y1 = rawHeight >= 0 ? rawY : rawY + rawHeight;
        double w = Math.Abs(rawWidth);
        double h = Math.Abs(rawHeight);

        int safeBoundsW = Math.Max(2, boundsWidth);
        int safeBoundsH = Math.Max(2, boundsHeight);

        int clampedW = Math.Min(Math.Max((int)Math.Round(w), Math.Min(minSize, safeBoundsW)), safeBoundsW);
        int clampedH = Math.Min(Math.Max((int)Math.Round(h), Math.Min(minSize, safeBoundsH)), safeBoundsH);

        int clampedX = Math.Max(0, Math.Min((int)Math.Round(x1), safeBoundsW - clampedW));
        int clampedY = Math.Max(0, Math.Min((int)Math.Round(y1), safeBoundsH - clampedH));

        return (clampedX, clampedY, clampedW, clampedH);
    }

    /// <summary>
    /// Resizes a selection rectangle from the specified handle (<c>n/s/e/w</c> combination),
    /// keeping the opposite edge strictly anchored when hitting the minimum size or display bounds.
    /// </summary>
    public static (double X, double Y, double Width, double Height) ResizeAnchoredRect(
        double originX,
        double originY,
        double originW,
        double originH,
        string handle,
        double dx,
        double dy,
        double boundsWidth,
        double boundsHeight,
        double minSize = MinRegionSize)
    {
        double safeBoundsW = Math.Max(2, boundsWidth);
        double safeBoundsH = Math.Max(2, boundsHeight);
        double effMinW = Math.Min(minSize, safeBoundsW);
        double effMinH = Math.Min(minSize, safeBoundsH);

        double left = originX;
        double right = originX + originW;
        double top = originY;
        double bottom = originY + originH;

        if (handle.Contains('w'))
        {
            left = Math.Clamp(originX + dx, 0, Math.Max(0, right - effMinW));
        }
        if (handle.Contains('e'))
        {
            right = Math.Clamp(originX + originW + dx, Math.Min(safeBoundsW, left + effMinW), safeBoundsW);
        }
        if (handle.Contains('n'))
        {
            top = Math.Clamp(originY + dy, 0, Math.Max(0, bottom - effMinH));
        }
        if (handle.Contains('s'))
        {
            bottom = Math.Clamp(originY + originH + dy, Math.Min(safeBoundsH, top + effMinH), safeBoundsH);
        }

        return (left, top, right - left, bottom - top);
    }

    /// <summary>
    /// Maps a RegionRect strictly into even physical pixel crop bounds within the captured frame dimensions.
    /// Required for H.264 yuv420p encoding across all Windows 10/11 DPI scaling modes.
    /// </summary>
    public static (int X, int Y, int Width, int Height) ToPhysicalCrop(
        RegionRect region,
        int frameWidth,
        int frameHeight)
    {
        int safeFrameW = MakeEven(Math.Max(2, frameWidth));
        int safeFrameH = MakeEven(Math.Max(2, frameHeight));
        double scaleX = region.MonitorWidth > 0 ? (double)safeFrameW / region.MonitorWidth : 1.0;
        double scaleY = region.MonitorHeight > 0 ? (double)safeFrameH / region.MonitorHeight : 1.0;

        int minEven = Math.Min(MinRegionSize & ~1, Math.Min(safeFrameW, safeFrameH));
        int width = Math.Clamp(MakeEven(region.Width * scaleX), minEven, safeFrameW);
        int height = Math.Clamp(MakeEven(region.Height * scaleY), minEven, safeFrameH);

        int x = (int)Math.Round(region.X * scaleX);
        int y = (int)Math.Round(region.Y * scaleY);

        x = Math.Clamp(x, 0, safeFrameW - width);
        y = Math.Clamp(y, 0, safeFrameH - height);

        return (x, y, width, height);
    }

    /// <summary>
    /// Places the click-through highlight border strictly outside the captured region
    /// so it never intrudes into recorded pixels.
    /// </summary>
    public static (int Left, int Top, int Width, int Height) ToBorderBounds(RegionRect region, int thickness = 2)
    {
        return (
            region.MonitorLeft + region.X - thickness,
            region.MonitorTop + region.Y - thickness,
            region.Width + thickness * 2,
            region.Height + thickness * 2
        );
    }
}
