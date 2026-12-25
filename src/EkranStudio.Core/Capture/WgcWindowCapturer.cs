using System.Runtime.InteropServices;
using EkranStudio.Core.Utils;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using Windows.Foundation.Metadata;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;
using MapFlags = Vortice.Direct3D11.MapFlags;

namespace EkranStudio.Core.Capture;

/// <summary>
/// GPU-accelerated individual window capturer via Windows Graphics Capture (WGC).
/// Works smoothly even for occluded windows, browsers, and Electron apps, with GPU BGRA→NV12
/// conversion and automatic zero-copy skips when a window is static.
/// </summary>
public sealed class WgcWindowCapturer : IVideoCaptureSource
{
    private readonly IntPtr _windowHandle;
    private readonly AppLogger? _logger;
    private readonly CursorAndClickOverlay _overlay;
    private readonly bool _ownsOverlay;
    private readonly bool _highlightClicks;
    private readonly ManualResetEventSlim _frameSignal = new(false);

    private ID3D11Device? _device;
    private ID3D11DeviceContext? _context;
    private IDirect3DDevice? _winrtDevice;
    private GraphicsCaptureItem? _item;
    private Direct3D11CaptureFramePool? _framePool;
    private GraphicsCaptureSession? _session;
    private D3D11Nv12Converter? _nv12Converter;
    private ID3D11Texture2D? _stagingBgraTexture;
    private SizeInt32 _poolSize;
    private byte[] _cleanFrameBuffer = [];
    private bool _hasInitialFrame;
    private volatile bool _itemClosed;
    private bool _disposed;

    public int Width { get; private set; }
    public int Height { get; private set; }
    public string BackendName => _nv12Converter is not null ? "WGC (NV12)" : "WGC";
    public string FfmpegPixelFormat => _nv12Converter is not null ? "nv12" : "bgra";
    public int FrameByteLength => _nv12Converter is not null ? Width * Height * 3 / 2 : Width * Height * 4;
    public bool IsEventDriven => true;

    public static bool IsSupported()
    {
        try
        {
            return OsCompat.ParseWindowsBuild() >= 18362 && GraphicsCaptureSession.IsSupported();
        }
        catch
        {
            return false;
        }
    }

    public WgcWindowCapturer(
        IntPtr windowHandle,
        AppLogger? logger = null,
        CursorAndClickOverlay? overlay = null,
        bool highlightClicks = false)
    {
        _windowHandle = windowHandle;
        _logger = logger;
        _ownsOverlay = overlay is null;
        _overlay = overlay ?? new CursorAndClickOverlay();
        _highlightClicks = highlightClicks;

        Initialize();
    }

    private void Initialize()
    {
        var item = CreateItemForWindow(_windowHandle);
        if (item is null || item.Size.Width < 16 || item.Size.Height < 16)
        {
            throw new InvalidOperationException("Не удалось инициализировать WGC для выбранного окна.");
        }
        _item = item;
        _item.Closed += OnItemClosed;
        _poolSize = item.Size;
        Width = RegionMath.MakeEven(Math.Max(16, item.Size.Width));
        Height = RegionMath.MakeEven(Math.Max(16, item.Size.Height));

        var hr = D3D11.D3D11CreateDevice(
            null,
            DriverType.Hardware,
            DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport,
            [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0, FeatureLevel.Level_10_0],
            out _device,
            out _,
            out _context);

        if (hr.Failure || _device is null || _context is null)
        {
            hr = D3D11.D3D11CreateDevice(
                null,
                DriverType.Hardware,
                DeviceCreationFlags.BgraSupport,
                [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0, FeatureLevel.Level_10_0],
                out _device,
                out _,
                out _context);
        }

        if (hr.Failure || _device is null || _context is null)
        {
            throw new InvalidOperationException($"WGC D3D11CreateDevice failed: {hr}");
        }

        using var dxgiDevice = _device.QueryInterface<IDXGIDevice>();
        int winrtHr = CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice.NativePointer, out IntPtr inspectable);
        if (winrtHr != 0 || inspectable == IntPtr.Zero)
        {
            throw new InvalidOperationException($"CreateDirect3D11DeviceFromDXGIDevice failed: 0x{winrtHr:X8}");
        }

        try
        {
            _winrtDevice = MarshalInterface<IDirect3DDevice>.FromAbi(inspectable);
        }
        finally
        {
            Marshal.Release(inspectable);
        }

        _nv12Converter = D3D11Nv12Converter.TryCreate(_device, _context, Width, Height, _logger);
        if (_nv12Converter is not null)
        {
            _cleanFrameBuffer = new byte[_nv12Converter.OutputByteLength];
        }
        else
        {
            _stagingBgraTexture = _device.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)Width,
                Height = (uint)Height,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Staging,
                BindFlags = BindFlags.None,
                CPUAccessFlags = CpuAccessFlags.Read,
            });
            _cleanFrameBuffer = new byte[Width * Height * 4];
        }

        _framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(
            _winrtDevice,
            DirectXPixelFormat.B8G8R8A8UIntNormalized,
            2,
            _poolSize);
        _framePool.FrameArrived += OnFrameArrived;

        _session = _framePool.CreateCaptureSession(_item);
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
        {
            _session.IsCursorCaptureEnabled = true;
        }

        if (ApiInformation.IsPropertyPresent("Windows.Graphics.Capture.GraphicsCaptureSession", "IsBorderRequired"))
        {
            try
            {
                _session.GetType().GetProperty("IsBorderRequired")?.SetValue(_session, false);
            }
            catch
            {
                // Border suppression may be blocked by OS policy on older builds
            }
        }

        _session.StartCapture();
        _logger?.Info("WGC", $"Started capture ({BackendName}) {Width}x{Height} for hwnd=0x{_windowHandle:X}.");
    }

    private void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        _frameSignal.Set();
    }

    private void OnItemClosed(GraphicsCaptureItem sender, object args)
    {
        _itemClosed = true;
        _frameSignal.Set();
        _logger?.Info("WGC", $"Captured window closed (hwnd=0x{_windowHandle:X}).");
    }

    public void FlushAndCaptureFreshFrame(byte[] frameBuffer)
    {
        if (_disposed || _itemClosed || _framePool is null || _context is null || _winrtDevice is null)
            return;

        // TryCaptureLatestFrame drains older queued frames and decodes the LATEST one (never discards it!)
        if (TryCaptureLatestFrame(frameBuffer))
        {
            return;
        }

        // Pool was empty: wait briefly for a fresh frame (or retain clean frame if window is totally static)
        if (_frameSignal.Wait(120))
        {
            _frameSignal.Reset();
            TryCaptureLatestFrame(frameBuffer);
        }
        else if (_hasInitialFrame)
        {
            CompositeFromClean(frameBuffer);
        }
    }

    public bool TryCaptureFrame(byte[] frameBuffer)
    {
        if (_disposed || _itemClosed || _framePool is null || _context is null || _winrtDevice is null)
            return false;

        int waitMs = _hasInitialFrame ? 16 : 250;
        if (!_frameSignal.Wait(waitMs))
        {
            return HandleStaticTimeout(frameBuffer);
        }
        _frameSignal.Reset();
        if (_itemClosed) return false;

        return TryCaptureLatestFrame(frameBuffer);
    }

    private bool TryCaptureLatestFrame(byte[] frameBuffer)
    {
        if (_disposed || _itemClosed || _framePool is null || _context is null || _winrtDevice is null)
            return false;

        // Drain queued frames so latency stays at 1 frame
        Direct3D11CaptureFrame? latest = null;
        while (true)
        {
            var next = _framePool.TryGetNextFrame();
            if (next is null) break;
            latest?.Dispose();
            latest = next;
        }

        if (latest is null)
        {
            return HandleStaticTimeout(frameBuffer);
        }

        using (latest)
        {
            var contentSize = latest.ContentSize;
            if (contentSize.Width != _poolSize.Width || contentSize.Height != _poolSize.Height)
            {
                if (contentSize.Width >= 16 && contentSize.Height >= 16)
                {
                    _poolSize = contentSize;
                    try
                    {
                        _framePool.Recreate(_winrtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, _poolSize);
                    }
                    catch (Exception ex)
                    {
                        _logger?.Warn("WGC", $"FramePool.Recreate failed: {ex.Message}");
                    }
                }
            }

            var surfaceAccess = latest.Surface.As<IDirect3DDxgiInterfaceAccess>();
            var iid = typeof(ID3D11Texture2D).GUID;
            IntPtr texPtr = surfaceAccess.GetInterface(ref iid);
            if (texPtr == IntPtr.Zero) return false;

            using var frameTex = new ID3D11Texture2D(texPtr);
            var texDesc = frameTex.Description;
            int copyW = Math.Min((int)texDesc.Width, Width);
            int copyH = Math.Min((int)texDesc.Height, Height);
            if (copyW < 2 || copyH < 2) return false;

            if (_nv12Converter is not null)
            {
                _nv12Converter.ConvertAndReadback(frameTex, 0, 0, copyW, copyH, _cleanFrameBuffer);
            }
            else if (_stagingBgraTexture is not null)
            {
                if (copyW < Width || copyH < Height)
                {
                    Array.Clear(_cleanFrameBuffer, 0, _cleanFrameBuffer.Length);
                }
                var srcBox = new Box(0, 0, 0, copyW, copyH, 1);
                _context.CopySubresourceRegion(_stagingBgraTexture, 0, 0, 0, 0, frameTex, 0, srcBox);
                var mapped = _context.Map(_stagingBgraTexture, 0, MapMode.Read, MapFlags.None);
                try
                {
                    CopyStagingBgra(mapped.DataPointer, (int)mapped.RowPitch, _cleanFrameBuffer, copyW, copyH);
                }
                finally
                {
                    _context.Unmap(_stagingBgraTexture, 0);
                }
            }
            else
            {
                return false;
            }
        }

        _hasInitialFrame = true;
        CompositeFromClean(frameBuffer);
        return true;
    }

    private bool HandleStaticTimeout(byte[] frameBuffer)
    {
        if (!_hasInitialFrame) return false;
        if (!_highlightClicks || !_overlay.HasActiveClicks())
        {
            return false;
        }
        CompositeFromClean(frameBuffer);
        return true;
    }

    private void CompositeFromClean(byte[] frameBuffer)
    {
        Buffer.BlockCopy(_cleanFrameBuffer, 0, frameBuffer, 0, _cleanFrameBuffer.Length);
        if (!_highlightClicks) return;

        int originX = 0, originY = 0;
        if (SourceEnumerator.GetExtendedWindowRect(_windowHandle, out var rect))
        {
            originX = rect.Left;
            originY = rect.Top;
        }

        // WGC captures the hardware cursor natively, so composite click rings ONLY!
        if (_nv12Converter is not null)
        {
            _overlay.CompositeOnNv12(frameBuffer, Width, Height, originX, originY, drawCursor: false, drawClicks: true);
        }
        else
        {
            _overlay.CompositeOnBgra(frameBuffer, Width, Height, originX, originY, drawCursor: false, drawClicks: true);
        }
    }

    private unsafe void CopyStagingBgra(IntPtr srcBase, int srcPitch, byte[] dst, int copyW, int copyH)
    {
        int dstRowBytes = Width * 4;
        int copyRowBytes = copyW * 4;
        byte* srcPtr = (byte*)srcBase;
        fixed (byte* dstPtr = dst)
        {
            if (srcPitch == dstRowBytes && copyW == Width && copyH == Height)
            {
                Buffer.MemoryCopy(srcPtr, dstPtr, dst.Length, dst.Length);
                return;
            }
            for (int y = 0; y < copyH; y++)
            {
                Buffer.MemoryCopy(srcPtr + y * srcPitch, dstPtr + y * dstRowBytes, dstRowBytes, copyRowBytes);
            }
        }
    }

    private static GraphicsCaptureItem? CreateItemForWindow(IntPtr hwnd)
    {
        var interop = GraphicsCaptureItem.As<IGraphicsCaptureItemInterop>();
        var iid = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760"); // IGraphicsCaptureItem
        int hr = interop.CreateForWindow(hwnd, ref iid, out IntPtr itemPtr);
        if (hr != 0 || itemPtr == IntPtr.Zero)
        {
            throw new InvalidOperationException($"IGraphicsCaptureItemInterop.CreateForWindow failed: 0x{hr:X8}");
        }
        try
        {
            return GraphicsCaptureItem.FromAbi(itemPtr);
        }
        finally
        {
            Marshal.Release(itemPtr);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _frameSignal.Set();

        if (_framePool is not null)
        {
            try { _framePool.FrameArrived -= OnFrameArrived; } catch { /* ignore */ }
        }
        if (_item is not null)
        {
            try { _item.Closed -= OnItemClosed; } catch { /* ignore */ }
        }
        try { _session?.Dispose(); } catch { /* ignore */ }
        _session = null;
        try { _framePool?.Dispose(); } catch { /* ignore */ }
        _framePool = null;
        _winrtDevice = null;
        _item = null;
        _nv12Converter?.Dispose();
        _nv12Converter = null;
        _stagingBgraTexture?.Dispose();
        _stagingBgraTexture = null;
        _context?.Dispose();
        _context = null;
        _device?.Dispose();
        _device = null;
        _frameSignal.Dispose();
        if (_ownsOverlay)
        {
            _overlay.Dispose();
        }
    }

    [ComImport]
    [System.Runtime.InteropServices.Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        [PreserveSig]
        int CreateForWindow([In] IntPtr window, [In] ref Guid iid, out IntPtr result);

        [PreserveSig]
        int CreateForMonitor([In] IntPtr monitor, [In] ref Guid iid, out IntPtr result);
    }

    [ComImport]
    [System.Runtime.InteropServices.Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDirect3DDxgiInterfaceAccess
    {
        IntPtr GetInterface([In] ref Guid iid);
    }

    [DllImport("d3d11.dll", EntryPoint = "CreateDirect3D11DeviceFromDXGIDevice", SetLastError = true, ExactSpelling = true)]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);
}
