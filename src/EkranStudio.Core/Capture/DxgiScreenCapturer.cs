using EkranStudio.Core.Utils;
using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using MapFlags = Vortice.Direct3D11.MapFlags;

namespace EkranStudio.Core.Capture;

/// <summary>
/// High-performance GPU screen/region capturer via Vortice DXGI Desktop Duplication.
/// Enumerates ALL DXGI adapters so hybrid laptops (AMD/Intel + NVIDIA) bind to the owning GPU.
/// Uses GPU BGRA→NV12 conversion when supported (2.67× less staging/pipe bandwidth), event-driven
/// <c>AcquireNextFrame(16)</c>, and zero-copy skips on static desktop frames.
/// </summary>
public sealed class DxgiScreenCapturer : IVideoCaptureSource
{
    private const int DXGI_ERROR_WAIT_TIMEOUT_CODE = unchecked((int)0x887A0027);
    private const int DXGI_ERROR_ACCESS_LOST_CODE = unchecked((int)0x887A0026);

    private readonly string _monitorDeviceName;
    private readonly int _cropX;
    private readonly int _cropY;
    private readonly int _cropWidth;
    private readonly int _cropHeight;
    private readonly int _monitorLeft;
    private readonly int _monitorTop;
    private readonly AppLogger? _logger;
    private readonly CursorAndClickOverlay _overlay;
    private readonly bool _ownsOverlay;
    private readonly bool _highlightClicks;

    private ID3D11Device? _device;
    private ID3D11DeviceContext? _context;
    private IDXGIOutputDuplication? _duplication;
    private D3D11Nv12Converter? _nv12Converter;
    private ID3D11Texture2D? _stagingBgraTexture;
    private byte[]? _cpuBgraScratch;
    private bool _lockedNv12;
    private bool _formatLocked;
    private int _desktopWidth;
    private int _desktopHeight;
    private int _safeCropX;
    private int _safeCropY;
    private bool _hasInitialFrame;
    private bool _disposed;
    private byte[] _cleanFrameBuffer = [];

    public int Width => _cropWidth;
    public int Height => _cropHeight;
    public string BackendName => _lockedNv12 ? (_nv12Converter is not null ? "DXGI (NV12)" : "DXGI (NV12-CPU)") : "DXGI";
    public string FfmpegPixelFormat => _lockedNv12 ? "nv12" : "bgra";
    public int FrameByteLength => _lockedNv12 ? _cropWidth * _cropHeight * 3 / 2 : _cropWidth * _cropHeight * 4;
    public bool IsEventDriven => true;

    public DxgiScreenCapturer(
        string monitorDeviceName,
        int monitorLeft,
        int monitorTop,
        int cropX,
        int cropY,
        int cropWidth,
        int cropHeight,
        AppLogger? logger = null,
        CursorAndClickOverlay? overlay = null,
        bool highlightClicks = false)
    {
        _monitorDeviceName = monitorDeviceName;
        _monitorLeft = monitorLeft;
        _monitorTop = monitorTop;
        _cropX = cropX;
        _cropY = cropY;
        _cropWidth = RegionMath.MakeEven(cropWidth);
        _cropHeight = RegionMath.MakeEven(cropHeight);
        _logger = logger;
        _ownsOverlay = overlay is null;
        _overlay = overlay ?? new CursorAndClickOverlay();
        _highlightClicks = highlightClicks;

        Initialize();
    }

    private void Initialize()
    {
        DisposeD3D();

        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        IDXGIAdapter1? matchedAdapter = null;
        IDXGIOutput1? matchedOutput = null;

        try
        {
            for (uint ai = 0; factory.EnumAdapters1(ai, out var adapter).Success; ai++)
            {
                bool keepAdapter = false;
                for (uint oi = 0; adapter.EnumOutputs(oi, out var output).Success; oi++)
                {
                    var desc = output.Description;
                    bool matches = !string.IsNullOrEmpty(_monitorDeviceName)
                        ? string.Equals(desc.DeviceName, _monitorDeviceName, StringComparison.OrdinalIgnoreCase)
                        : desc.DesktopCoordinates.Left == _monitorLeft && desc.DesktopCoordinates.Top == _monitorTop;

                    if (matches)
                    {
                        matchedAdapter = adapter;
                        matchedOutput = output.QueryInterface<IDXGIOutput1>();
                        output.Dispose();
                        keepAdapter = true;
                        break;
                    }
                    output.Dispose();
                }

                if (keepAdapter) break;
                adapter.Dispose();
            }

            if (matchedAdapter is null || matchedOutput is null)
            {
                throw new InvalidOperationException($"Не найден DXGI output для монитора {_monitorDeviceName}.");
            }

            var outDesc = matchedOutput.Description;
            _desktopWidth = outDesc.DesktopCoordinates.Right - outDesc.DesktopCoordinates.Left;
            _desktopHeight = outDesc.DesktopCoordinates.Bottom - outDesc.DesktopCoordinates.Top;
            _safeCropX = Math.Clamp(_cropX, 0, Math.Max(0, _desktopWidth - _cropWidth));
            _safeCropY = Math.Clamp(_cropY, 0, Math.Max(0, _desktopHeight - _cropHeight));

            var hr = D3D11.D3D11CreateDevice(
                matchedAdapter,
                DriverType.Unknown,
                DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport,
                [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0, FeatureLevel.Level_10_0],
                out _device,
                out _,
                out _context);

            if (hr.Failure || _device is null || _context is null)
            {
                // Fallback without VideoSupport flag for legacy drivers
                hr = D3D11.D3D11CreateDevice(
                    matchedAdapter,
                    DriverType.Unknown,
                    DeviceCreationFlags.BgraSupport,
                    [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0, FeatureLevel.Level_10_0],
                    out _device,
                    out _,
                    out _context);
            }

            if (hr.Failure || _device is null || _context is null)
            {
                throw new InvalidOperationException($"D3D11CreateDevice failed: {hr}");
            }

            _duplication = matchedOutput.DuplicateOutput(_device);

            // Try GPU BGRA->NV12 first (2.67× lower staging + pipe bandwidth).
            // Once locked on initial init, NEVER change pixel format / FrameByteLength mid-recording!
            if (!_formatLocked)
            {
                _nv12Converter = D3D11Nv12Converter.TryCreate(_device, _context, _cropWidth, _cropHeight, _logger);
                _lockedNv12 = _nv12Converter is not null;
                _formatLocked = true;
            }
            else if (_lockedNv12)
            {
                _nv12Converter = D3D11Nv12Converter.TryCreate(_device, _context, _cropWidth, _cropHeight, _logger);
            }

            if (_nv12Converter is not null)
            {
                _cleanFrameBuffer = new byte[_nv12Converter.OutputByteLength];
            }
            else
            {
                // Fallback: cropped BGRA staging texture (with CPU BGRA->NV12 if output format is locked to NV12)
                CreateBgraStagingAndBuffers();
            }
        }
        catch
        {
            DisposeD3D();
            throw;
        }
        finally
        {
            matchedOutput?.Dispose();
            matchedAdapter?.Dispose();
        }
    }

    private void CreateBgraStagingAndBuffers()
    {
        _stagingBgraTexture?.Dispose();
        var stagingDesc = new Texture2DDescription
        {
            Width = (uint)_cropWidth,
            Height = (uint)_cropHeight,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CPUAccessFlags = CpuAccessFlags.Read,
            MiscFlags = ResourceOptionFlags.None,
        };
        _stagingBgraTexture = _device!.CreateTexture2D(stagingDesc);
        if (_lockedNv12)
        {
            _cpuBgraScratch = new byte[_cropWidth * _cropHeight * 4];
            _cleanFrameBuffer = new byte[_cropWidth * _cropHeight * 3 / 2];
        }
        else
        {
            _cleanFrameBuffer = new byte[_cropWidth * _cropHeight * 4];
        }
    }

    public void FlushAndCaptureFreshFrame(byte[] frameBuffer)
    {
        if (_disposed || _duplication is null || _context is null) return;

        int originX = _monitorLeft + _safeCropX;
        int originY = _monitorTop + _safeCropY;

        // DXGI Desktop Duplication holds a single accumulated surface (NOT a FIFO queue!).
        // Never discard an acquired frame before decoding it — acquire once to grab the latest post-hide desktop.
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (_duplication is null) return;
            IDXGIResource? desktopResource = null;
            bool releaseFresh = false;
            try
            {
                var result = _duplication.AcquireNextFrame(100u, out _, out desktopResource);
                if (result.Code == DXGI_ERROR_WAIT_TIMEOUT_CODE)
                {
                    if (_hasInitialFrame)
                    {
                        CompositeFromClean(frameBuffer, originX, originY);
                    }
                    return;
                }
                if (result.Code == DXGI_ERROR_ACCESS_LOST_CODE)
                {
                    TryReinitialize();
                    continue;
                }
                if (result.Failure || desktopResource is null) return;

                releaseFresh = true;
                using var frameTexture = desktopResource.QueryInterface<ID3D11Texture2D>();
                ReadFrameIntoCleanBuffer(frameTexture);
                _hasInitialFrame = true;
                CompositeFromClean(frameBuffer, originX, originY);
                return;
            }
            catch (SharpGenException ex) when (ex.HResult == DXGI_ERROR_WAIT_TIMEOUT_CODE)
            {
                if (_hasInitialFrame)
                {
                    CompositeFromClean(frameBuffer, originX, originY);
                }
                return;
            }
            catch (SharpGenException ex) when (ex.HResult == DXGI_ERROR_ACCESS_LOST_CODE)
            {
                TryReinitialize();
                continue;
            }
            catch (Exception ex)
            {
                _logger?.Warn("DXGI", $"FlushAndCaptureFreshFrame warning: {ex.Message}");
                return;
            }
            finally
            {
                desktopResource?.Dispose();
                if (releaseFresh)
                {
                    try { _duplication?.ReleaseFrame(); } catch { /* ignore */ }
                }
            }
        }
    }

    public bool TryCaptureFrame(byte[] frameBuffer)
    {
        if (_disposed || _duplication is null || _context is null)
        {
            return false;
        }

        int originX = _monitorLeft + _safeCropX;
        int originY = _monitorTop + _safeCropY;

        IDXGIResource? desktopResource = null;
        bool needRelease = false;
        try
        {
            // Event-driven wait: sleeps cleanly on static desktops and wakes immediately on DWM frame arrival
            uint timeoutMs = _hasInitialFrame ? 16u : 150u;
            var result = _duplication.AcquireNextFrame(timeoutMs, out _, out desktopResource);

            if (result.Code == DXGI_ERROR_WAIT_TIMEOUT_CODE)
            {
                return HandleStaticTimeout(frameBuffer, originX, originY);
            }

            if (result.Code == DXGI_ERROR_ACCESS_LOST_CODE)
            {
                _logger?.Warn("DXGI", "DXGI_ERROR_ACCESS_LOST — reinitializing duplication.");
                TryReinitialize();
                return false;
            }

            if (result.Failure || desktopResource is null)
            {
                return false;
            }

            needRelease = true;
            using var frameTexture = desktopResource.QueryInterface<ID3D11Texture2D>();
            if (!ReadFrameIntoCleanBuffer(frameTexture)) return false;

            _hasInitialFrame = true;
            CompositeFromClean(frameBuffer, originX, originY);
            return true;
        }
        catch (SharpGenException ex) when (ex.HResult == DXGI_ERROR_WAIT_TIMEOUT_CODE)
        {
            return HandleStaticTimeout(frameBuffer, originX, originY);
        }
        catch (SharpGenException ex) when (ex.HResult == DXGI_ERROR_ACCESS_LOST_CODE)
        {
            _logger?.Warn("DXGI", "SharpGen DXGI_ERROR_ACCESS_LOST — reinitializing duplication.");
            TryReinitialize();
            return false;
        }
        finally
        {
            desktopResource?.Dispose();
            if (needRelease)
            {
                try { _duplication?.ReleaseFrame(); } catch { /* ignore */ }
            }
        }
    }

    private bool HandleStaticTimeout(byte[] frameBuffer, int originX, int originY)
    {
        if (!_hasInitialFrame) return false;

        // Zero-copy skip when desktop, cursor position/shape, and click animations are all unchanged
        if (!_overlay.HasVisualStateChanged(originX, originY, _cropWidth, _cropHeight, drawCursor: true, drawClicks: _highlightClicks))
        {
            return false;
        }

        CompositeFromClean(frameBuffer, originX, originY);
        return true;
    }

    internal static (int X, int Y, int W, int H) ClampCopyBox(int safeX, int safeY, int cropW, int cropH, int texW, int texH)
    {
        int x = Math.Clamp(safeX, 0, Math.Max(0, texW - 1));
        int y = Math.Clamp(safeY, 0, Math.Max(0, texH - 1));
        int w = Math.Clamp(cropW, 1, Math.Max(1, texW - x));
        int h = Math.Clamp(cropH, 1, Math.Max(1, texH - y));
        return (x, y, w, h);
    }

    private bool ReadFrameIntoCleanBuffer(ID3D11Texture2D frameTexture)
    {
        var texDesc = frameTexture.Description;
        var (sx, sy, cw, ch) = ClampCopyBox(_safeCropX, _safeCropY, _cropWidth, _cropHeight, (int)texDesc.Width, (int)texDesc.Height);

        if (_nv12Converter is not null)
        {
            try
            {
                _nv12Converter.ConvertAndReadback(frameTexture, sx, sy, cw, ch, _cleanFrameBuffer);
                return true;
            }
            catch (Exception ex)
            {
                _logger?.Warn("DXGI", $"NV12 runtime failure ({ex.Message}); keeping locked pixel format via staging fallback.");
                _nv12Converter.Dispose();
                _nv12Converter = null;
                if (_device is null) return false;
                CreateBgraStagingAndBuffers();
            }
        }

        if (_stagingBgraTexture is null) return false;
        ReadbackBgra(frameTexture, sx, sy, cw, ch);
        return true;
    }

    private void CompositeFromClean(byte[] frameBuffer, int originX, int originY)
    {
        int len = Math.Min(_cleanFrameBuffer.Length, frameBuffer.Length);
        Buffer.BlockCopy(_cleanFrameBuffer, 0, frameBuffer, 0, len);
        if (_lockedNv12)
        {
            _overlay.CompositeOnNv12(frameBuffer, _cropWidth, _cropHeight, originX, originY, drawCursor: true, drawClicks: _highlightClicks);
        }
        else
        {
            _overlay.CompositeOnBgra(frameBuffer, _cropWidth, _cropHeight, originX, originY, drawCursor: true, drawClicks: _highlightClicks);
        }
    }

    private unsafe void ReadbackBgra(ID3D11Texture2D frameTexture, int srcX, int srcY, int copyW, int copyH)
    {
        var srcBox = new Box(srcX, srcY, 0, srcX + copyW, srcY + copyH, 1);
        _context!.CopySubresourceRegion(_stagingBgraTexture!, 0, 0, 0, 0, frameTexture, 0, srcBox);

        var mapped = _context.Map(_stagingBgraTexture!, 0, MapMode.Read, MapFlags.None);
        try
        {
            bool shrunk = copyW < _cropWidth || copyH < _cropHeight;
            if (_lockedNv12 && _cpuBgraScratch is not null)
            {
                if (shrunk) Array.Clear(_cpuBgraScratch, 0, _cpuBgraScratch.Length);
                CopyStagingBgra(mapped.DataPointer, (int)mapped.RowPitch, _cpuBgraScratch, copyW, copyH);
                ConvertBgraToNv12Cpu(_cpuBgraScratch, _cleanFrameBuffer, _cropWidth, _cropHeight);
            }
            else
            {
                if (shrunk) Array.Clear(_cleanFrameBuffer, 0, _cleanFrameBuffer.Length);
                CopyStagingBgra(mapped.DataPointer, (int)mapped.RowPitch, _cleanFrameBuffer, copyW, copyH);
            }
        }
        finally
        {
            _context.Unmap(_stagingBgraTexture!, 0);
        }
    }

    /// <summary>
    /// Safe BT.709 limited-range CPU fallback BGRA→NV12 converter used only if the D3D11 VideoProcessor
    /// fails mid-recording after NV12 format was already locked for the FFmpeg pipe.
    /// </summary>
    internal static void ConvertBgraToNv12Cpu(byte[] bgra, byte[] nv12, int width, int height)
    {
        int stride = width * 4;
        int uvBase = width * height;

        for (int y = 0; y < height; y++)
        {
            int rowOff = y * stride;
            int yRow = y * width;
            bool uvRowActive = (y & 1) == 0;
            int uvRow = uvBase + (y >> 1) * width;

            for (int x = 0; x < width; x++)
            {
                int i = rowOff + x * 4;
                int b = bgra[i + 0];
                int g = bgra[i + 1];
                int r = bgra[i + 2];

                int yVal = ((47 * r + 157 * g + 16 * b + 128) >> 8) + 16;
                nv12[yRow + x] = (byte)Math.Clamp(yVal, 16, 235);

                if (uvRowActive && (x & 1) == 0)
                {
                    // Exact zero-sum BT.709 chroma coeffs (-25 - 87 + 112 = 0, 112 - 102 - 10 = 0)
                    int uVal = ((-25 * r - 87 * g + 112 * b + 128) >> 8) + 128;
                    int vVal = ((112 * r - 102 * g - 10 * b + 128) >> 8) + 128;
                    nv12[uvRow + x] = (byte)Math.Clamp(uVal, 16, 240);
                    nv12[uvRow + x + 1] = (byte)Math.Clamp(vVal, 16, 240);
                }
            }
        }
    }

    private unsafe void CopyStagingBgra(IntPtr srcBase, int srcPitch, byte[] dst, int copyW, int copyH)
    {
        int dstRowBytes = _cropWidth * 4;
        int copyRowBytes = copyW * 4;
        byte* srcPtr = (byte*)srcBase;
        fixed (byte* dstPtr = dst)
        {
            if (srcPitch == dstRowBytes && copyW == _cropWidth && copyH == _cropHeight)
            {
                Buffer.MemoryCopy(srcPtr, dstPtr, dst.Length, dst.Length);
                return;
            }
            for (int y = 0; y < copyH; y++)
            {
                Buffer.MemoryCopy(
                    srcPtr + y * srcPitch,
                    dstPtr + y * dstRowBytes,
                    dstRowBytes,
                    copyRowBytes);
            }
        }
    }

    private void TryReinitialize()
    {
        try
        {
            Initialize();
        }
        catch (Exception ex)
        {
            _logger?.Error("DXGI", $"Reinitialize failed: {ex.Message}");
        }
    }

    private void DisposeD3D()
    {
        _duplication?.Dispose();
        _duplication = null;
        _nv12Converter?.Dispose();
        _nv12Converter = null;
        _stagingBgraTexture?.Dispose();
        _stagingBgraTexture = null;
        _context?.Dispose();
        _context = null;
        _device?.Dispose();
        _device = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DisposeD3D();
        if (_ownsOverlay)
        {
            _overlay.Dispose();
        }
    }
}
