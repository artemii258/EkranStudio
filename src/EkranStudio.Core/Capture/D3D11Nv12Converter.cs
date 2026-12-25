using EkranStudio.Core.Utils;
using Vortice;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace EkranStudio.Core.Capture;

/// <summary>
/// Hardware GPU BGRA → NV12 color converter using D3D11 VideoProcessor (BT.709 limited-range output).
/// Cuts GPU→CPU staging readback and FFmpeg Named Pipe bandwidth by 2.67× (1.5 B/px vs 4 B/px).
/// </summary>
public sealed class D3D11Nv12Converter : IDisposable
{
    private readonly ID3D11DeviceContext _context;
    private readonly ID3D11VideoContext _videoContext;
    private readonly ID3D11VideoProcessorEnumerator _vpEnum;
    private readonly ID3D11VideoProcessor _vp;
    private readonly ID3D11Texture2D _inputTex;
    private readonly ID3D11VideoProcessorInputView _inputView;
    private readonly ID3D11Texture2D _outputTex;
    private readonly ID3D11VideoProcessorOutputView _outputView;
    private readonly ID3D11Texture2D _stagingTex;
    private readonly ID3D11Texture2D? _clearTex;
    private readonly int _width;
    private readonly int _height;
    private bool _disposed;

    public int OutputByteLength => _width * _height * 3 / 2;

    private D3D11Nv12Converter(
        ID3D11DeviceContext context,
        ID3D11VideoContext videoContext,
        ID3D11VideoProcessorEnumerator vpEnum,
        ID3D11VideoProcessor vp,
        ID3D11Texture2D inputTex,
        ID3D11VideoProcessorInputView inputView,
        ID3D11Texture2D outputTex,
        ID3D11VideoProcessorOutputView outputView,
        ID3D11Texture2D stagingTex,
        ID3D11Texture2D? clearTex,
        int width,
        int height)
    {
        _context = context;
        _videoContext = videoContext;
        _vpEnum = vpEnum;
        _vp = vp;
        _inputTex = inputTex;
        _inputView = inputView;
        _outputTex = outputTex;
        _outputView = outputView;
        _stagingTex = stagingTex;
        _clearTex = clearTex;
        _width = width;
        _height = height;
    }

    public static D3D11Nv12Converter? TryCreate(
        ID3D11Device device,
        ID3D11DeviceContext context,
        int width,
        int height,
        AppLogger? logger = null)
    {
        if (width < 2 || height < 2 || (width & 1) != 0 || (height & 1) != 0)
            return null;

        ID3D11VideoDevice? videoDevice = null;
        ID3D11VideoContext? videoContext = null;
        ID3D11VideoProcessorEnumerator? vpEnum = null;
        ID3D11VideoProcessor? vp = null;
        ID3D11Texture2D? inputTex = null;
        ID3D11VideoProcessorInputView? inputView = null;
        ID3D11Texture2D? outputTex = null;
        ID3D11VideoProcessorOutputView? outputView = null;
        ID3D11Texture2D? stagingTex = null;
        ID3D11Texture2D? clearTex = null;

        try
        {
            videoDevice = device.QueryInterface<ID3D11VideoDevice>();
            videoContext = context.QueryInterface<ID3D11VideoContext>();

            var contentDesc = new VideoProcessorContentDescription
            {
                InputFrameFormat = VideoFrameFormat.Progressive,
                InputFrameRate = new Rational(60, 1),
                InputWidth = (uint)width,
                InputHeight = (uint)height,
                OutputFrameRate = new Rational(60, 1),
                OutputWidth = (uint)width,
                OutputHeight = (uint)height,
                Usage = VideoUsage.OptimalSpeed,
            };

            videoDevice.CreateVideoProcessorEnumerator(ref contentDesc, out vpEnum);
            videoDevice.CreateVideoProcessor(vpEnum, 0, out vp);

            // Check that the driver supports BGRA input and NV12 output on the video processor
            var bgraSupport = vpEnum.CheckVideoProcessorFormat(Format.B8G8R8A8_UNorm);
            var nv12Support = vpEnum.CheckVideoProcessorFormat(Format.NV12);
            if (!bgraSupport.HasFlag(VideoProcessorFormatSupport.Input) ||
                !nv12Support.HasFlag(VideoProcessorFormatSupport.Output))
            {
                logger?.Warn("NV12", $"VideoProcessor lacks BGRA->NV12 support (in={bgraSupport}, out={nv12Support}).");
                return null;
            }

            // Configure clean progressive BT.709 color conversion (full-range RGB -> studio-range NV12)
            videoContext.VideoProcessorSetStreamFrameFormat(vp, 0, VideoFrameFormat.Progressive);
            videoContext.VideoProcessorSetStreamAutoProcessingMode(vp, 0, false);

            var rect = new RawRect(0, 0, width, height);
            videoContext.VideoProcessorSetStreamSourceRect(vp, 0, true, rect);
            videoContext.VideoProcessorSetStreamDestRect(vp, 0, true, rect);
            videoContext.VideoProcessorSetOutputTargetRect(vp, true, rect);

            var inColor = new VideoProcessorColorSpace
            {
                Usage = 0, // playback/conversion
                RGB_Range = 0, // full range 0..255
                YCbCr_Matrix = 1, // BT.709
                YCbCr_xvYCC = 0,
                Nominal_Range = (uint)VideoProcessorNominalRange.Range_0_255,
            };
            var outColor = new VideoProcessorColorSpace
            {
                Usage = 0,
                RGB_Range = 0,
                YCbCr_Matrix = 1, // BT.709
                YCbCr_xvYCC = 0,
                Nominal_Range = (uint)VideoProcessorNominalRange.Range_16_235,
            };
            videoContext.VideoProcessorSetStreamColorSpace(vp, 0, inColor);
            videoContext.VideoProcessorSetOutputColorSpace(vp, outColor);

            var inputDesc = new Texture2DDescription
            {
                Width = (uint)width,
                Height = (uint)height,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.None,
                CPUAccessFlags = CpuAccessFlags.None,
            };
            inputTex = device.CreateTexture2D(inputDesc);

            var inViewDesc = new VideoProcessorInputViewDescription
            {
                FourCC = 0,
                ViewDimension = VideoProcessorInputViewDimension.Texture2D,
                Texture2D = new Texture2DVideoProcessorInputView { MipSlice = 0, ArraySlice = 0 },
            };
            videoDevice.CreateVideoProcessorInputView(inputTex, vpEnum, inViewDesc, out inputView);

            var outputDesc = new Texture2DDescription
            {
                Width = (uint)width,
                Height = (uint)height,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.NV12,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.RenderTarget,
                CPUAccessFlags = CpuAccessFlags.None,
            };
            outputTex = device.CreateTexture2D(outputDesc);

            var outViewDesc = new VideoProcessorOutputViewDescription
            {
                ViewDimension = VideoProcessorOutputViewDimension.Texture2D,
                Texture2D = new Texture2DVideoProcessorOutputView { MipSlice = 0 },
            };
            videoDevice.CreateVideoProcessorOutputView(outputTex, vpEnum, outViewDesc, out outputView);

            var stagingDesc = new Texture2DDescription
            {
                Width = (uint)width,
                Height = (uint)height,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.NV12,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Staging,
                BindFlags = BindFlags.None,
                CPUAccessFlags = CpuAccessFlags.Read,
            };
            stagingTex = device.CreateTexture2D(stagingDesc);

            // Optional black GPU texture used only when a resized source window shrinks smaller than locked output size
            clearTex = device.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)width,
                Height = (uint)height,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.None,
            });

            var converter = new D3D11Nv12Converter(
                context, videoContext, vpEnum, vp,
                inputTex, inputView, outputTex, outputView, stagingTex, clearTex,
                width, height);

            // Transfer ownership
            videoContext = null;
            vpEnum = null;
            vp = null;
            inputTex = null;
            inputView = null;
            outputTex = null;
            outputView = null;
            stagingTex = null;
            clearTex = null;

            logger?.Info("NV12", $"D3D11 VideoProcessor BGRA->NV12 initialized ({width}x{height}).");
            return converter;
        }
        catch (Exception ex)
        {
            logger?.Warn("NV12", $"D3D11 VideoProcessor unavailable ({ex.Message}); falling back to BGRA.");
            return null;
        }
        finally
        {
            clearTex?.Dispose();
            stagingTex?.Dispose();
            outputView?.Dispose();
            outputTex?.Dispose();
            inputView?.Dispose();
            inputTex?.Dispose();
            vp?.Dispose();
            vpEnum?.Dispose();
            videoContext?.Dispose();
            videoDevice?.Dispose();
        }
    }

    public unsafe void ConvertAndReadback(
        ID3D11Texture2D srcTexture,
        int srcX,
        int srcY,
        int copyWidth,
        int copyHeight,
        byte[] dstNv12)
    {
        if (_disposed) return;

        int cw = Math.Clamp(copyWidth, 1, _width);
        int ch = Math.Clamp(copyHeight, 1, _height);

        if ((cw < _width || ch < _height) && _clearTex is not null)
        {
            _context.CopyResource(_inputTex, _clearTex);
        }

        var srcBox = new Box(srcX, srcY, 0, srcX + cw, srcY + ch, 1);
        _context.CopySubresourceRegion(_inputTex, 0, 0, 0, 0, srcTexture, 0, srcBox);

        var stream = new VideoProcessorStream
        {
            Enable = true,
            OutputIndex = 0,
            InputFrameOrField = 0,
            InputSurface = _inputView,
        };
        _videoContext.VideoProcessorBlt(_vp, _outputView, 0, 1, [stream]);

        _context.CopyResource(_stagingTex, _outputTex);

        var mapped = _context.Map(_stagingTex, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            int pitch = (int)mapped.RowPitch;
            byte* srcBase = (byte*)mapped.DataPointer;
            int yPlaneBytes = _width * _height;
            int uvRows = _height / 2;

            fixed (byte* dstBase = dstNv12)
            {
                if (pitch == _width)
                {
                    Buffer.MemoryCopy(srcBase, dstBase, dstNv12.Length, yPlaneBytes + uvRows * _width);
                }
                else
                {
                    // Y plane
                    for (int y = 0; y < _height; y++)
                    {
                        Buffer.MemoryCopy(srcBase + y * pitch, dstBase + y * _width, _width, _width);
                    }
                    // Interleaved UV plane starts immediately at row _height in D3D11 NV12 staging texture
                    byte* srcUv = srcBase + _height * pitch;
                    byte* dstUv = dstBase + yPlaneBytes;
                    for (int r = 0; r < uvRows; r++)
                    {
                        Buffer.MemoryCopy(srcUv + r * pitch, dstUv + r * _width, _width, _width);
                    }
                }
            }
        }
        finally
        {
            _context.Unmap(_stagingTex, 0);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _clearTex?.Dispose();
        _stagingTex.Dispose();
        _outputView.Dispose();
        _outputTex.Dispose();
        _inputView.Dispose();
        _inputTex.Dispose();
        _vp.Dispose();
        _vpEnum.Dispose();
        _videoContext.Dispose();
    }
}
