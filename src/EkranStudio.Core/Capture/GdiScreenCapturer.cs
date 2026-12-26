using System.Runtime.InteropServices;
using EkranStudio.Core.Utils;

namespace EkranStudio.Core.Capture;

/// <summary>
/// Universal Windows 10/11 screen, region, and window capturer using GDI BitBlt / PrintWindow.
/// Serves both as the primary window capturer (PW_RENDERFULLCONTENT) and universal fallback
/// when DXGI is unavailable (VMs, RDP, hybrid GPU edge cases).
/// </summary>
public sealed class GdiScreenCapturer : IVideoCaptureSource
{
    private const int SRCCOPY = 0x00CC0020;
    private const int CAPTUREBLT = 0x40000000;
    private const uint PW_RENDERFULLCONTENT = 2;
    private const uint BLACKNESS = 0x00000042;

    private readonly IntPtr _windowHandle;
    private readonly int _originX;
    private readonly int _originY;
    private readonly int _width;
    private readonly int _height;
    private readonly bool _isWindowMode;
    private readonly CursorAndClickOverlay? _overlay;
    private readonly bool _highlightClicks;

    private IntPtr _screenDc;
    private IntPtr _memDc;
    private IntPtr _dib;
    private IntPtr _bits;
    private IntPtr _oldObj;
    private int _lastWinW;
    private int _lastWinH;
    private bool _disposed;

    public int Width => _width;
    public int Height => _height;
    public string BackendName => _isWindowMode ? "PrintWindow" : "GDI";
    public string FfmpegPixelFormat => "bgra";
    public int FrameByteLength => _width * _height * 4;
    public bool IsEventDriven => false;

    public GdiScreenCapturer(
        int originX,
        int originY,
        int width,
        int height,
        CursorAndClickOverlay? overlay = null,
        bool highlightClicks = false)
    {
        _isWindowMode = false;
        _windowHandle = IntPtr.Zero;
        _originX = originX;
        _originY = originY;
        _width = RegionMath.MakeEven(width);
        _height = RegionMath.MakeEven(height);
        _overlay = overlay;
        _highlightClicks = highlightClicks;
        InitDib();
    }

    public GdiScreenCapturer(
        IntPtr windowHandle,
        CursorAndClickOverlay? overlay = null,
        bool highlightClicks = false)
    {
        _isWindowMode = true;
        _windowHandle = windowHandle;
        _overlay = overlay;
        _highlightClicks = highlightClicks;
        if (!SourceEnumerator.GetWindowRect(windowHandle, out var rect) || rect.Width < 16 || rect.Height < 16)
        {
            throw new InvalidOperationException("Выбранное окно недоступно или свёрнуто.");
        }
        _originX = rect.Left;
        _originY = rect.Top;
        _width = RegionMath.MakeEven(rect.Width);
        _height = RegionMath.MakeEven(rect.Height);
        InitDib();
    }

    private void InitDib()
    {
        _screenDc = SourceEnumerator.GetDC(IntPtr.Zero);
        (_memDc, _dib, _bits) = SourceEnumerator.CreateTopDownBgraDib(_screenDc, _width, _height);
        _oldObj = SourceEnumerator.SelectObject(_memDc, _dib);
    }

    public bool TryCaptureFrame(byte[] bgraBuffer)
    {
        if (_disposed || _memDc == IntPtr.Zero || _bits == IntPtr.Zero) return false;

        int clickOriginX = _originX;
        int clickOriginY = _originY;

        if (_isWindowMode)
        {
            if (!SourceEnumerator.IsWindow(_windowHandle) || SourceEnumerator.IsIconic(_windowHandle))
            {
                return false;
            }
            if (SourceEnumerator.GetWindowRect(_windowHandle, out var rect) && rect.Width >= 16 && rect.Height >= 16)
            {
                if (rect.Width < _lastWinW || rect.Height < _lastWinH || rect.Width < _width || rect.Height < _height)
                {
                    SourceEnumerator.PatBlt(_memDc, 0, 0, _width, _height, BLACKNESS);
                }
                _lastWinW = rect.Width;
                _lastWinH = rect.Height;
                if (SourceEnumerator.GetExtendedWindowRect(_windowHandle, out var extRect))
                {
                    clickOriginX = extRect.Left;
                    clickOriginY = extRect.Top;
                }
                else
                {
                    clickOriginX = rect.Left;
                    clickOriginY = rect.Top;
                }
                bool ok = SourceEnumerator.PrintWindow(_windowHandle, _memDc, PW_RENDERFULLCONTENT);
                if (!ok)
                {
                    SourceEnumerator.BitBlt(_memDc, 0, 0, Math.Min(_width, rect.Width), Math.Min(_height, rect.Height),
                        _screenDc, rect.Left, rect.Top, SRCCOPY | CAPTUREBLT);
                }
                SourceEnumerator.DrawCursorOnHdc(_memDc, rect.Left, rect.Top);
            }
            else
            {
                return false;
            }
        }
        else
        {
            SourceEnumerator.BitBlt(_memDc, 0, 0, _width, _height, _screenDc, _originX, _originY, SRCCOPY | CAPTUREBLT);
            SourceEnumerator.DrawCursorOnHdc(_memDc, _originX, _originY);
        }

        int byteCount = _width * _height * 4;
        Marshal.Copy(_bits, bgraBuffer, 0, Math.Min(byteCount, bgraBuffer.Length));
        if (_highlightClicks && _overlay is not null)
        {
            _overlay.CompositeOnBgra(bgraBuffer, _width, _height, clickOriginX, clickOriginY, drawCursor: false, drawClicks: true);
        }
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_memDc != IntPtr.Zero)
        {
            if (_oldObj != IntPtr.Zero) SourceEnumerator.SelectObject(_memDc, _oldObj);
            if (_dib != IntPtr.Zero) DeleteObject(_dib);
            SourceEnumerator.DeleteDC(_memDc);
        }
        if (_screenDc != IntPtr.Zero) SourceEnumerator.ReleaseDC(IntPtr.Zero, _screenDc);
        _memDc = IntPtr.Zero;
        _dib = IntPtr.Zero;
        _bits = IntPtr.Zero;
        _oldObj = IntPtr.Zero;
        _screenDc = IntPtr.Zero;
    }

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);
}
