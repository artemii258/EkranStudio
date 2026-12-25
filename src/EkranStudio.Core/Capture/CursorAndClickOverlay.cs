using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace EkranStudio.Core.Capture;

/// <summary>
/// Thread-safe cursor cache and click-ring compositor for both NV12 and BGRA frame buffers.
/// Extracts the Win32 cursor shape once per <c>hCursor</c> handle using dual black+white DIBs so alpha
/// shadows and I-beams composite cleanly without round-tripping the desktop frame through GDI.
/// </summary>
public sealed class CursorAndClickOverlay : IDisposable
{
    private const int DI_NORMAL = 0x0003;
    private const int CURSOR_SHOWING = 0x00000001;
    private const int CursorPatchSize = 64;
    private const double ClickDurationMs = 360.0;

    private readonly record struct ClickEvent(int ScreenX, int ScreenY, bool IsRightClick, long Timestamp);

    private readonly object _clickLock = new();
    private readonly List<ClickEvent> _clicks = new(16);
    private readonly object _cursorLock = new();

    private IntPtr _cachedCursorHandle;
    private int _cachedHotX;
    private int _cachedHotY;
    private int _cachedW;
    private int _cachedH;
    private int _cachedMinX;
    private int _cachedMinY;
    private byte[]? _cachedBgra; // straight-alpha BGRA pixels inside [cachedMinX..cachedMinX+cachedW, ...]

    private IntPtr _blackDc;
    private IntPtr _blackDib;
    private IntPtr _blackBits;
    private IntPtr _blackOld;
    private IntPtr _whiteDc;
    private IntPtr _whiteDib;
    private IntPtr _whiteBits;
    private IntPtr _whiteOld;
    private byte[]? _tmpBlack;
    private byte[]? _tmpWhite;

    // Last rendered visual state for 0-copy static frame skip
    private bool _hasLastState;
    private IntPtr _lastCursorHandle;
    private int _lastCursorX;
    private int _lastCursorY;
    private bool _lastCursorVisible;
    private bool _lastHadClicks;
    private bool _disposed;

    public void RecordClick(int screenX, int screenY, bool isRightClick)
    {
        long now = Stopwatch.GetTimestamp();
        lock (_clickLock)
        {
            PruneExpiredClicksLocked(now);
            if (_clicks.Count >= 24)
            {
                _clicks.RemoveAt(0);
            }
            _clicks.Add(new ClickEvent(screenX, screenY, isRightClick, now));
        }
    }

    public void ClearClicks()
    {
        lock (_clickLock)
        {
            _clicks.Clear();
        }
    }

    public bool HasActiveClicks()
    {
        long now = Stopwatch.GetTimestamp();
        lock (_clickLock)
        {
            PruneExpiredClicksLocked(now);
            return _clicks.Count > 0;
        }
    }

    public bool HasVisualStateChanged(int originX, int originY, int width, int height, bool drawCursor, bool drawClicks)
    {
        bool hasClicks = drawClicks && HasActiveClicks();
        if (hasClicks)
        {
            return true;
        }

        if (!drawCursor)
        {
            bool changed = !_hasLastState || _lastHadClicks;
            _hasLastState = true;
            _lastHadClicks = false;
            return changed;
        }

        var ci = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        bool visible = GetCursorInfo(ref ci) && (ci.flags & CURSOR_SHOWING) != 0 && ci.hCursor != IntPtr.Zero;
        int relX = visible ? ci.ptScreenPos.X - originX : int.MinValue;
        int relY = visible ? ci.ptScreenPos.Y - originY : int.MinValue;
        if (visible && (relX < -CursorPatchSize || relY < -CursorPatchSize || relX > width + CursorPatchSize || relY > height + CursorPatchSize))
        {
            visible = false;
        }

        if (!_hasLastState
            || _lastHadClicks
            || _lastCursorVisible != visible
            || _lastCursorHandle != (visible ? ci.hCursor : IntPtr.Zero)
            || _lastCursorX != relX
            || _lastCursorY != relY)
        {
            return true;
        }

        return false;
    }

    public void CompositeOnNv12(byte[] nv12, int width, int height, int originX, int originY, bool drawCursor, bool drawClicks)
    {
        bool hadClicks = false;
        if (drawClicks)
        {
            hadClicks = DrawClicksOnNv12(nv12, width, height, originX, originY);
        }

        bool cursorVisible = false;
        IntPtr cursorHandle = IntPtr.Zero;
        int relX = int.MinValue, relY = int.MinValue;

        if (drawCursor)
        {
            cursorVisible = TryGetCursor(originX, originY, width, height, out cursorHandle, out relX, out relY);
            if (cursorVisible)
            {
                lock (_cursorLock)
                {
                    if (EnsureCachedCursorLocked(cursorHandle) && _cachedBgra is not null)
                    {
                        BlitCursorOnNv12(nv12, width, height, relX - _cachedHotX + _cachedMinX, relY - _cachedHotY + _cachedMinY,
                            _cachedW, _cachedH, _cachedBgra);
                    }
                }
            }
        }

        _hasLastState = true;
        _lastHadClicks = hadClicks;
        _lastCursorVisible = cursorVisible;
        _lastCursorHandle = cursorHandle;
        _lastCursorX = relX;
        _lastCursorY = relY;
    }

    public void CompositeOnBgra(byte[] bgra, int width, int height, int originX, int originY, bool drawCursor, bool drawClicks)
    {
        bool hadClicks = false;
        if (drawClicks)
        {
            hadClicks = DrawClicksOnBgra(bgra, width, height, originX, originY);
        }

        bool cursorVisible = false;
        IntPtr cursorHandle = IntPtr.Zero;
        int relX = int.MinValue, relY = int.MinValue;

        if (drawCursor)
        {
            cursorVisible = TryGetCursor(originX, originY, width, height, out cursorHandle, out relX, out relY);
            if (cursorVisible)
            {
                lock (_cursorLock)
                {
                    if (EnsureCachedCursorLocked(cursorHandle) && _cachedBgra is not null)
                    {
                        BlitCursorOnBgra(bgra, width, height, relX - _cachedHotX + _cachedMinX, relY - _cachedHotY + _cachedMinY,
                            _cachedW, _cachedH, _cachedBgra);
                    }
                }
            }
        }

        _hasLastState = true;
        _lastHadClicks = hadClicks;
        _lastCursorVisible = cursorVisible;
        _lastCursorHandle = cursorHandle;
        _lastCursorX = relX;
        _lastCursorY = relY;
    }

    private bool DrawClicksOnNv12(byte[] nv12, int width, int height, int originX, int originY)
    {
        var active = SnapshotActiveClicks();
        if (active.Count == 0) return false;

        foreach (var (relX, relY, t, isRight) in active)
        {
            int cx = relX - originX;
            int cy = relY - originY;
            float radius = 8f + 22f * t;
            const float halfThick = 1.4f; // 2.8px ring thickness
            float maxAlpha = (1f - t) * 0.85f;
            if (maxAlpha <= 0.01f) continue;

            // LMB soft blue #4B8BF5, RMB warm amber #E5A24E
            byte cr = isRight ? (byte)0xE5 : (byte)0x4B;
            byte cg = isRight ? (byte)0xA2 : (byte)0x8B;
            byte cb = isRight ? (byte)0x4E : (byte)0xF5;

            int pad = (int)Math.Ceiling(radius + halfThick + 1.5f);
            int x0 = Math.Max(0, cx - pad);
            int y0 = Math.Max(0, cy - pad);
            int x1 = Math.Min(width - 1, cx + pad);
            int y1 = Math.Min(height - 1, cy + pad);

            for (int y = y0; y <= y1; y++)
            {
                float dy = y - cy;
                for (int x = x0; x <= x1; x++)
                {
                    float dx = x - cx;
                    float dist = MathF.Sqrt(dx * dx + dy * dy);
                    float edgeDist = MathF.Abs(dist - radius);
                    if (edgeDist > halfThick + 1.0f) continue;

                    float cov = Math.Clamp(halfThick + 0.5f - edgeDist, 0f, 1f);
                    int alpha = (int)MathF.Round(cov * maxAlpha * 255f);
                    if (alpha > 0)
                    {
                        BlendRgbIntoNv12(nv12, width, height, x, y, cr, cg, cb, alpha);
                    }
                }
            }
        }
        return true;
    }

    private bool DrawClicksOnBgra(byte[] bgra, int width, int height, int originX, int originY)
    {
        var active = SnapshotActiveClicks();
        if (active.Count == 0) return false;

        int stride = width * 4;
        foreach (var (relX, relY, t, isRight) in active)
        {
            int cx = relX - originX;
            int cy = relY - originY;
            float radius = 8f + 22f * t;
            const float halfThick = 1.4f;
            float maxAlpha = (1f - t) * 0.85f;
            if (maxAlpha <= 0.01f) continue;

            byte cr = isRight ? (byte)0xE5 : (byte)0x4B;
            byte cg = isRight ? (byte)0xA2 : (byte)0x8B;
            byte cb = isRight ? (byte)0x4E : (byte)0xF5;

            int pad = (int)Math.Ceiling(radius + halfThick + 1.5f);
            int x0 = Math.Max(0, cx - pad);
            int y0 = Math.Max(0, cy - pad);
            int x1 = Math.Min(width - 1, cx + pad);
            int y1 = Math.Min(height - 1, cy + pad);

            for (int y = y0; y <= y1; y++)
            {
                float dy = y - cy;
                for (int x = x0; x <= x1; x++)
                {
                    float dx = x - cx;
                    float dist = MathF.Sqrt(dx * dx + dy * dy);
                    float edgeDist = MathF.Abs(dist - radius);
                    if (edgeDist > halfThick + 1.0f) continue;

                    float cov = Math.Clamp(halfThick + 0.5f - edgeDist, 0f, 1f);
                    int alpha = (int)MathF.Round(cov * maxAlpha * 255f);
                    if (alpha <= 0) continue;

                    int idx = y * stride + x * 4;
                    int inv = 255 - alpha;
                    bgra[idx + 0] = (byte)((bgra[idx + 0] * inv + cb * alpha) / 255);
                    bgra[idx + 1] = (byte)((bgra[idx + 1] * inv + cg * alpha) / 255);
                    bgra[idx + 2] = (byte)((bgra[idx + 2] * inv + cr * alpha) / 255);
                    bgra[idx + 3] = 255;
                }
            }
        }
        return true;
    }

    private List<(int ScreenX, int ScreenY, float T, bool IsRight)> SnapshotActiveClicks()
    {
        long now = Stopwatch.GetTimestamp();
        double freq = Stopwatch.Frequency;
        var result = new List<(int, int, float, bool)>();
        lock (_clickLock)
        {
            PruneExpiredClicksLocked(now);
            foreach (var c in _clicks)
            {
                float t = (float)Math.Clamp(((now - c.Timestamp) * 1000.0 / freq) / ClickDurationMs, 0.0, 1.0);
                result.Add((c.ScreenX, c.ScreenY, t, c.IsRightClick));
            }
        }
        return result;
    }

    private void PruneExpiredClicksLocked(long now)
    {
        long maxTicks = (long)(ClickDurationMs * Stopwatch.Frequency / 1000.0);
        for (int i = _clicks.Count - 1; i >= 0; i--)
        {
            if (now - _clicks[i].Timestamp >= maxTicks)
            {
                _clicks.RemoveAt(i);
            }
        }
    }

    private static bool TryGetCursor(int originX, int originY, int width, int height, out IntPtr handle, out int relX, out int relY)
    {
        handle = IntPtr.Zero;
        relX = int.MinValue;
        relY = int.MinValue;
        var ci = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (!GetCursorInfo(ref ci) || (ci.flags & CURSOR_SHOWING) == 0 || ci.hCursor == IntPtr.Zero)
            return false;

        int x = ci.ptScreenPos.X - originX;
        int y = ci.ptScreenPos.Y - originY;
        if (x < -CursorPatchSize || y < -CursorPatchSize || x > width + CursorPatchSize || y > height + CursorPatchSize)
            return false;

        handle = ci.hCursor;
        relX = x;
        relY = y;
        return true;
    }

    private bool EnsureCachedCursorLocked(IntPtr hCursor)
    {
        if (hCursor == _cachedCursorHandle && _cachedBgra is not null)
        {
            return true;
        }

        try
        {
            EnsureScratchDibsLocked();
            if (_blackDc == IntPtr.Zero || _whiteDc == IntPtr.Zero || _tmpBlack is null || _tmpWhite is null)
                return false;

            int hotX = 0, hotY = 0;
            if (GetIconInfo(hCursor, out ICONINFO ii))
            {
                hotX = ii.xHotspot;
                hotY = ii.yHotspot;
                if (ii.hbmMask != IntPtr.Zero) DeleteObject(ii.hbmMask);
                if (ii.hbmColor != IntPtr.Zero) DeleteObject(ii.hbmColor);
            }

            Array.Clear(_tmpBlack, 0, _tmpBlack.Length);
            Array.Fill(_tmpWhite, (byte)255);
            Marshal.Copy(_tmpBlack, 0, _blackBits, _tmpBlack.Length);
            Marshal.Copy(_tmpWhite, 0, _whiteBits, _tmpWhite.Length);

            DrawIconEx(_blackDc, 0, 0, hCursor, 0, 0, 0, IntPtr.Zero, DI_NORMAL);
            DrawIconEx(_whiteDc, 0, 0, hCursor, 0, 0, 0, IntPtr.Zero, DI_NORMAL);

            Marshal.Copy(_blackBits, _tmpBlack, 0, _tmpBlack.Length);
            Marshal.Copy(_whiteBits, _tmpWhite, 0, _tmpWhite.Length);

            // Recover exact straight alpha and RGB via dual-background matting (handles shadows + I-beam XOR)
            int minX = CursorPatchSize, minY = CursorPatchSize, maxX = -1, maxY = -1;
            var full = new byte[CursorPatchSize * CursorPatchSize * 4];
            for (int y = 0; y < CursorPatchSize; y++)
            {
                for (int x = 0; x < CursorPatchSize; x++)
                {
                    int i = (y * CursorPatchSize + x) * 4;
                    int bb = _tmpBlack[i + 0], bg = _tmpBlack[i + 1], br = _tmpBlack[i + 2];
                    int wb = _tmpWhite[i + 0], wg = _tmpWhite[i + 1], wr = _tmpWhite[i + 2];

                    // Alpha from diff between white & black renders: on white, result = fg + (1-a)*255; on black, result = fg
                    int diffB = wb - bb;
                    int diffG = wg - bg;
                    int diffR = wr - br;
                    int alpha;
                    if (diffB < 0 || diffG < 0 || diffR < 0)
                    {
                        // Inverted XOR cursor (e.g. text I-beam) -> render as crisp dark-outlined glyph
                        alpha = 230;
                        full[i + 0] = 20;
                        full[i + 1] = 20;
                        full[i + 2] = 20;
                        full[i + 3] = (byte)alpha;
                    }
                    else
                    {
                        int invA = Math.Clamp((diffB + diffG + diffR) / 3, 0, 255);
                        alpha = 255 - invA;
                        if (alpha == 0) continue;
                        full[i + 0] = (byte)Math.Clamp(bb * 255 / alpha, 0, 255);
                        full[i + 1] = (byte)Math.Clamp(bg * 255 / alpha, 0, 255);
                        full[i + 2] = (byte)Math.Clamp(br * 255 / alpha, 0, 255);
                        full[i + 3] = (byte)alpha;
                    }

                    if (x < minX) minX = x;
                    if (y < minY) minY = y;
                    if (x > maxX) maxX = x;
                    if (y > maxY) maxY = y;
                }
            }

            _cachedCursorHandle = hCursor;
            _cachedHotX = hotX;
            _cachedHotY = hotY;

            if (maxX < minX || maxY < minY)
            {
                _cachedMinX = 0;
                _cachedMinY = 0;
                _cachedW = 0;
                _cachedH = 0;
                _cachedBgra = [];
                return true;
            }

            _cachedMinX = minX;
            _cachedMinY = minY;
            _cachedW = maxX - minX + 1;
            _cachedH = maxY - minY + 1;
            _cachedBgra = new byte[_cachedW * _cachedH * 4];
            for (int row = 0; row < _cachedH; row++)
            {
                Buffer.BlockCopy(
                    full,
                    ((minY + row) * CursorPatchSize + minX) * 4,
                    _cachedBgra,
                    row * _cachedW * 4,
                    _cachedW * 4);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void EnsureScratchDibsLocked()
    {
        if (_blackDc != IntPtr.Zero) return;
        IntPtr screenDc = SourceEnumerator.GetDC(IntPtr.Zero);
        (_blackDc, _blackDib, _blackBits) = SourceEnumerator.CreateTopDownBgraDib(screenDc, CursorPatchSize, CursorPatchSize);
        _blackOld = SourceEnumerator.SelectObject(_blackDc, _blackDib);
        (_whiteDc, _whiteDib, _whiteBits) = SourceEnumerator.CreateTopDownBgraDib(screenDc, CursorPatchSize, CursorPatchSize);
        _whiteOld = SourceEnumerator.SelectObject(_whiteDc, _whiteDib);
        SourceEnumerator.ReleaseDC(IntPtr.Zero, screenDc);

        int len = CursorPatchSize * CursorPatchSize * 4;
        _tmpBlack = new byte[len];
        _tmpWhite = new byte[len];
    }

    private static void BlitCursorOnNv12(byte[] nv12, int width, int height, int dstX, int dstY, int cw, int ch, byte[] cursorBgra)
    {
        if (cw <= 0 || ch <= 0) return;
        int x0 = Math.Max(0, -dstX);
        int y0 = Math.Max(0, -dstY);
        int x1 = Math.Min(cw, width - dstX);
        int y1 = Math.Min(ch, height - dstY);
        if (x1 <= x0 || y1 <= y0) return;

        for (int cy = y0; cy < y1; cy++)
        {
            int py = dstY + cy;
            int rowOff = cy * cw * 4;
            for (int cx = x0; cx < x1; cx++)
            {
                int i = rowOff + cx * 4;
                int a = cursorBgra[i + 3];
                if (a == 0) continue;
                BlendRgbIntoNv12(nv12, width, height, dstX + cx, py, cursorBgra[i + 2], cursorBgra[i + 1], cursorBgra[i + 0], a);
            }
        }
    }

    private static void BlitCursorOnBgra(byte[] bgra, int width, int height, int dstX, int dstY, int cw, int ch, byte[] cursorBgra)
    {
        if (cw <= 0 || ch <= 0) return;
        int x0 = Math.Max(0, -dstX);
        int y0 = Math.Max(0, -dstY);
        int x1 = Math.Min(cw, width - dstX);
        int y1 = Math.Min(ch, height - dstY);
        if (x1 <= x0 || y1 <= y0) return;

        int dstStride = width * 4;
        for (int cy = y0; cy < y1; cy++)
        {
            int dstRow = (dstY + cy) * dstStride;
            int srcRow = cy * cw * 4;
            for (int cx = x0; cx < x1; cx++)
            {
                int si = srcRow + cx * 4;
                int a = cursorBgra[si + 3];
                if (a == 0) continue;
                int di = dstRow + (dstX + cx) * 4;
                if (a == 255)
                {
                    bgra[di + 0] = cursorBgra[si + 0];
                    bgra[di + 1] = cursorBgra[si + 1];
                    bgra[di + 2] = cursorBgra[si + 2];
                    bgra[di + 3] = 255;
                }
                else
                {
                    int inv = 255 - a;
                    bgra[di + 0] = (byte)((bgra[di + 0] * inv + cursorBgra[si + 0] * a) / 255);
                    bgra[di + 1] = (byte)((bgra[di + 1] * inv + cursorBgra[si + 1] * a) / 255);
                    bgra[di + 2] = (byte)((bgra[di + 2] * inv + cursorBgra[si + 2] * a) / 255);
                    bgra[di + 3] = 255;
                }
            }
        }
    }

    /// <summary>
    /// Bounds-safe BT.709 limited-range RGB→YUV alpha blend directly into an NV12 frame buffer.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void BlendRgbIntoNv12(byte[] nv12, int width, int height, int x, int y, byte r, byte g, byte b, int alpha)
    {
        if ((uint)x >= (uint)width || (uint)y >= (uint)height || alpha <= 0)
            return;

        // BT.709 studio/limited range integer coefficients:
        // Y = ((47*R + 157*G + 16*B + 128) >> 8) + 16
        // U = ((-26*R - 87*G + 112*B + 128) >> 8) + 128
        // V = ((112*R - 102*G - 10*B + 128) >> 8) + 128
        int yVal = ((47 * r + 157 * g + 16 * b + 128) >> 8) + 16;
        int yIdx = y * width + x;
        if (yIdx >= nv12.Length) return;

        if (alpha >= 255)
        {
            nv12[yIdx] = (byte)Math.Clamp(yVal, 16, 235);
        }
        else
        {
            int inv = 255 - alpha;
            nv12[yIdx] = (byte)((nv12[yIdx] * inv + Math.Clamp(yVal, 16, 235) * alpha) / 255);
        }

        int uvBase = width * height;
        int uvIdx = uvBase + (y >> 1) * width + (x & ~1);
        if (uvIdx + 1 >= nv12.Length) return;

        int uVal = Math.Clamp(((-25 * r - 87 * g + 112 * b + 128) >> 8) + 128, 16, 240);
        int vVal = Math.Clamp(((112 * r - 102 * g - 10 * b + 128) >> 8) + 128, 16, 240);

        // Soften chroma blend slightly for 2x2 subsampling so thin edges don't fringe
        int chromaAlpha = alpha >= 255 ? 200 : (alpha * 200) / 255;
        int cInv = 255 - chromaAlpha;
        nv12[uvIdx] = (byte)((nv12[uvIdx] * cInv + uVal * chromaAlpha) / 255);
        nv12[uvIdx + 1] = (byte)((nv12[uvIdx + 1] * cInv + vVal * chromaAlpha) / 255);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (_cursorLock)
        {
            if (_blackDc != IntPtr.Zero)
            {
                if (_blackOld != IntPtr.Zero) SourceEnumerator.SelectObject(_blackDc, _blackOld);
                if (_blackDib != IntPtr.Zero) DeleteObject(_blackDib);
                SourceEnumerator.DeleteDC(_blackDc);
                _blackDc = IntPtr.Zero;
            }
            if (_whiteDc != IntPtr.Zero)
            {
                if (_whiteOld != IntPtr.Zero) SourceEnumerator.SelectObject(_whiteDc, _whiteOld);
                if (_whiteDib != IntPtr.Zero) DeleteObject(_whiteDib);
                SourceEnumerator.DeleteDC(_whiteDc);
                _whiteDc = IntPtr.Zero;
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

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

    [DllImport("user32.dll")]
    private static extern bool GetCursorInfo(ref CURSORINFO pci);

    [DllImport("user32.dll")]
    private static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO piconinfo);

    [DllImport("user32.dll")]
    private static extern bool DrawIconEx(IntPtr hdc, int xLeft, int yTop, IntPtr hIcon, int cxWidth, int cyWidth, uint istepIfAniCur, IntPtr hbrFlickerFreeDraw, uint diFlags);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);
}
