namespace EkranStudio.Core.Capture;

public interface IVideoCaptureSource : IDisposable
{
    int Width { get; }
    int Height { get; }
    string BackendName { get; }
    string FfmpegPixelFormat { get; }
    int FrameByteLength { get; }
    bool IsEventDriven { get; }

    /// <summary>
    /// Captures the latest video frame into <paramref name="frameBuffer"/> (size &gt;= <see cref="FrameByteLength"/>).
    /// Returns true if <paramref name="frameBuffer"/> was updated (new frame or cursor/click overlay change);
    /// false if completely unchanged so the caller can keep the previous buffer with zero copies.
    /// </summary>
    bool TryCaptureFrame(byte[] frameBuffer);

    /// <summary>
    /// Drains any stale queued frames (e.g. frames captured while countdown/main window was still visible)
    /// and writes a fresh post-countdown frame into <paramref name="frameBuffer"/>.
    /// </summary>
    void FlushAndCaptureFreshFrame(byte[] frameBuffer) => TryCaptureFrame(frameBuffer);
}
