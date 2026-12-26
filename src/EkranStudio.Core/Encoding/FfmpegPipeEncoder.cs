using System.Diagnostics;
using System.IO.Pipes;
using EkranStudio.Core.Capture;
using EkranStudio.Core.Models;
using EkranStudio.Core.Utils;

namespace EkranStudio.Core.Encoding;

/// <summary>
/// Streams live BGRA video frames and 48 kHz stereo PCM audio into bundled ffmpeg.exe over Windows Named Pipes.
/// Encodes directly into MP4/WebM during recording so saving on Stop takes &lt; 0.5 seconds.
/// </summary>
public sealed class FfmpegPipeEncoder : IDisposable
{
    private readonly string _ffmpegPath;
    private readonly AppLogger? _logger;
    private readonly string _videoPipeName;
    private readonly string _audioPipeName;
    private readonly bool _hasAudio;

    private NamedPipeServerStream? _videoPipe;
    private NamedPipeServerStream? _audioPipe;
    private readonly object _pipeLock = new();
    private Process? _process;
    private readonly System.Text.StringBuilder _stderrTail = new();
    private readonly object _stderrLock = new();
    private Task? _stderrTask;
    private Task? _videoConnectTask;
    private Task? _audioConnectTask;
    private bool _disposed;

    private static readonly object ProbeLock = new();
    private static bool _hwProbeDone;
    private static string? _cachedHwEncoder;

    public string OutputPath { get; }
    public string EncoderName { get; }
    public bool IsConnected => _videoPipe?.IsConnected == true;

    public FfmpegPipeEncoder(
        string ffmpegPath,
        string outputPath,
        int width,
        int height,
        int fps,
        VideoFormat format,
        VideoQuality quality,
        bool hasAudio,
        string encoderName,
        AppLogger? logger = null,
        string inputPixFmt = "bgra",
        int frameByteLength = 0)
    {
        _ffmpegPath = ffmpegPath;
        OutputPath = outputPath;
        _hasAudio = hasAudio;
        EncoderName = encoderName;
        _logger = logger;

        string id = Guid.NewGuid().ToString("N")[..12];
        _videoPipeName = $"ekran_v_{id}";
        _audioPipeName = $"ekran_a_{id}";

        string videoPipePath = $@"\\.\pipe\{_videoPipeName}";
        string? audioPipePath = hasAudio ? $@"\\.\pipe\{_audioPipeName}" : null;

        int rawBytes = frameByteLength > 0 ? frameByteLength : width * height * 4;
        int videoBufSize = Math.Clamp(rawBytes * 2, 512 * 1024, 16 * 1024 * 1024);
        _videoPipe = new NamedPipeServerStream(
            _videoPipeName,
            PipeDirection.Out,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            0,
            videoBufSize);

        if (hasAudio)
        {
            _audioPipe = new NamedPipeServerStream(
                _audioPipeName,
                PipeDirection.Out,
                1,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous,
                0,
                256 * 1024);
        }

        _videoConnectTask = _videoPipe.WaitForConnectionAsync();
        if (_audioPipe is not null)
        {
            _audioConnectTask = _audioPipe.WaitForConnectionAsync();
        }

        var args = FfmpegArgs.BuildLivePipeArgs(
            videoPipePath, audioPipePath, width, height, fps, format, quality, encoderName, outputPath, inputPixFmt);

        var psi = new ProcessStartInfo
        {
            FileName = _ffmpegPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        _logger?.Info("FFmpeg", $"Launching live pipe encoder ({encoderName}): {string.Join(' ', args)}");
        _process = Process.Start(psi) ?? throw new InvalidOperationException("Не удалось запустить FFmpeg.");

        _stderrTask = Task.Run(async () =>
        {
            try
            {
                using var reader = _process.StandardError;
                char[] buf = new char[1024];
                int read;
                while ((read = await reader.ReadAsync(buf, 0, buf.Length)) > 0)
                {
                    lock (_stderrLock)
                    {
                        _stderrTail.Append(buf, 0, read);
                        if (_stderrTail.Length > 6000)
                        {
                            _stderrTail.Remove(0, _stderrTail.Length - 6000);
                        }
                    }
                }
            }
            catch
            {
                // ignore
            }
        });
    }

    public async Task WaitForVideoPipeConnectedAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        if (_videoConnectTask is null) return;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        var completed = await Task.WhenAny(_videoConnectTask, Task.Delay(Timeout.Infinite, cts.Token));
        if (completed != _videoConnectTask)
        {
            ct.ThrowIfCancellationRequested();
            throw new TimeoutException($"FFmpeg не подключился к видеоканалу за {timeout.TotalSeconds:0.#} с. {GetStderrTail()}");
        }
        await _videoConnectTask;
    }

    public bool WaitForAudioPipeConnected(TimeSpan timeout)
    {
        if (_audioConnectTask is null) return false;
        try
        {
            return _audioConnectTask.Wait(timeout);
        }
        catch
        {
            return false;
        }
    }

    public void WriteVideoFrame(byte[] bgraBuffer, int length)
    {
        NamedPipeServerStream? pipe;
        lock (_pipeLock) pipe = _videoPipe;
        if (pipe is null || !pipe.IsConnected) return;
        try
        {
            pipe.Write(bgraBuffer, 0, length);
        }
        catch (ObjectDisposedException)
        {
            // Pipe closed cleanly during shutdown
        }
    }

    public void WriteAudioPcm(byte[] pcmBuffer, int offset, int length)
    {
        NamedPipeServerStream? pipe;
        lock (_pipeLock) pipe = _audioPipe;
        if (pipe is null || !pipe.IsConnected) return;
        try
        {
            pipe.Write(pcmBuffer, offset, length);
        }
        catch (ObjectDisposedException)
        {
            // Pipe closed cleanly during shutdown
        }
    }

    public async Task<(bool Ok, int ExitCode, string StderrTail)> FinishAsync(TimeSpan timeout)
    {
        ClosePipes();

        var proc = _process;
        if (proc is null) return (false, -1, "Процесс FFmpeg отсутствует.");

        using var cts = new CancellationTokenSource(timeout);
        try
        {
            await proc.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
            return (false, -1, "Таймаут завершения FFmpeg. " + GetStderrTail());
        }

        if (_stderrTask is not null)
        {
            try { await _stderrTask.WaitAsync(TimeSpan.FromSeconds(1)); } catch { /* ignore */ }
        }

        int code = proc.ExitCode;
        bool hasFile = File.Exists(OutputPath) && new FileInfo(OutputPath).Length > 0;
        return (code == 0 && hasFile, code, GetStderrTail());
    }

    public void Abort()
    {
        ClosePipes();
        try
        {
            if (_process is { HasExited: false })
            {
                _process.Kill(entireProcessTree: true);
            }
        }
        catch { /* ignore */ }
        try
        {
            if (File.Exists(OutputPath)) File.Delete(OutputPath);
        }
        catch { /* ignore */ }
    }

    public void ClosePipes()
    {
        NamedPipeServerStream? video;
        NamedPipeServerStream? audio;
        lock (_pipeLock)
        {
            video = _videoPipe;
            audio = _audioPipe;
            _videoPipe = null;
            _audioPipe = null;
        }

        try { video?.Flush(); } catch { /* ignore */ }
        try { video?.Dispose(); } catch { /* ignore */ }
        try { audio?.Flush(); } catch { /* ignore */ }
        try { audio?.Dispose(); } catch { /* ignore */ }
    }

    public string GetStderrTail()
    {
        lock (_stderrLock)
        {
            string s = _stderrTail.ToString().Trim();
            return s.Length > 500 ? s[^500..] : s;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ClosePipes();
        try
        {
            if (_process is { HasExited: false })
            {
                _process.Kill(entireProcessTree: true);
            }
        }
        catch { /* ignore */ }
        _process?.Dispose();
        _process = null;
    }

    public static string ResolveFfmpegPath()
    {
        string[] candidates =
        [
            Path.Combine(AppContext.BaseDirectory, "ffmpeg", "ffmpeg.exe"),
            Path.Combine(AppContext.BaseDirectory, "assets", "ffmpeg", "ffmpeg.exe"),
            Path.Combine(Directory.GetCurrentDirectory(), "assets", "ffmpeg", "ffmpeg.exe"),
        ];

        foreach (var path in candidates)
        {
            if (File.Exists(path)) return path;
        }

        // Dev fallback: walk up from bin/Debug/net10.0-windows
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 6 && dir is not null; i++)
        {
            string probe = Path.Combine(dir.FullName, "assets", "ffmpeg", "ffmpeg.exe");
            if (File.Exists(probe)) return probe;
            dir = dir.Parent;
        }

        throw new FileNotFoundException("Встроенный FFmpeg (ffmpeg.exe) не найден.");
    }

    public static string? CachedHardwareEncoder
    {
        get { lock (ProbeLock) return _cachedHwEncoder; }
    }

    public static bool IsHardwareProbeCompleted
    {
        get { lock (ProbeLock) return _hwProbeDone; }
    }

    public static Task<string> WarmupHardwareProbeAsync(string ffmpegPath, AppLogger? logger = null) =>
        Task.Run(() => SelectEncoder(ffmpegPath, VideoFormat.Mp4, EncoderMode.HardwareAuto, logger));

    public static string SelectEncoder(string ffmpegPath, VideoFormat format, EncoderMode mode, AppLogger? logger = null)
    {
        if (format == VideoFormat.Webm) return "libvpx";
        if (mode == EncoderMode.Universal) return "libx264";

        lock (ProbeLock)
        {
            if (_hwProbeDone)
            {
                return _cachedHwEncoder ?? "libx264";
            }

            // HardwareAuto: quick 1-frame null encode probe for NVENC -> QSV -> AMF (cached for process lifetime)
            foreach (string hw in new[] { "h264_nvenc", "h264_qsv", "h264_amf" })
            {
                if (ProbeEncoder(ffmpegPath, hw))
                {
                    _cachedHwEncoder = hw;
                    _hwProbeDone = true;
                    logger?.Info("FFmpeg", $"Hardware encoder probe succeeded (cached): {hw}");
                    return hw;
                }
            }

            _cachedHwEncoder = null;
            _hwProbeDone = true;
            logger?.Info("FFmpeg", "No hardware H.264 encoder available, using universal libx264 (cached).");
            return "libx264";
        }
    }

    public static async Task<(bool Ok, string Error)> TrimVideoAsync(
        string ffmpegPath,
        string inputPath,
        string outputPath,
        double startSec,
        double endSec,
        VideoFormat format,
        AppLogger? logger = null,
        bool exactReencode = false)
    {
        bool ok;
        string stderr;
        if (!exactReencode)
        {
            var copyArgs = FfmpegArgs.BuildTrimCopyArgs(inputPath, outputPath, startSec, endSec, format);
            (ok, stderr) = await RunFfmpegToFileAsync(ffmpegPath, copyArgs, outputPath);
            if (ok)
            {
                logger?.Info("FFmpeg", $"Lossless trim succeeded: {outputPath} ({startSec:0.###}s..{endSec:0.###}s)");
                return (true, string.Empty);
            }

            logger?.Warn("FFmpeg", $"Stream-copy trim failed, retrying with fast re-encode: {stderr}");
            try { if (File.Exists(outputPath)) File.Delete(outputPath); } catch { /* ignore */ }
        }

        var reencArgs = FfmpegArgs.BuildTrimReencodeArgs(inputPath, outputPath, startSec, endSec, format);
        (ok, stderr) = await RunFfmpegToFileAsync(ffmpegPath, reencArgs, outputPath);
        if (ok)
        {
            logger?.Info("FFmpeg", $"{(exactReencode ? "Exact" : "Re-encode")} trim succeeded: {outputPath} ({startSec:0.###}s..{endSec:0.###}s)");
            return (true, string.Empty);
        }

        try { if (File.Exists(outputPath)) File.Delete(outputPath); } catch { /* ignore */ }
        return (false, stderr.Length > 300 ? stderr[^300..] : stderr);
    }

    private static async Task<(bool Ok, string Stderr)> RunFfmpegToFileAsync(string ffmpegPath, List<string> args, string outputPath)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);

            using var proc = Process.Start(psi);
            if (proc is null) return (false, "Не удалось запустить FFmpeg.");
            string stderr = await proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync();
            bool hasFile = File.Exists(outputPath) && new FileInfo(outputPath).Length > 0;
            return (proc.ExitCode == 0 && hasFile, stderr.Trim());
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    private static bool ProbeEncoder(string ffmpegPath, string encoder)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
            };
            foreach (var a in FfmpegArgs.BuildHardwareProbeArgs(encoder))
            {
                psi.ArgumentList.Add(a);
            }

            using var proc = Process.Start(psi);
            if (proc is null) return false;

            // Drain stdout & stderr concurrently so >4 KB driver warnings never deadlock the pipe!
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            var drainOut = proc.StandardOutput.ReadToEndAsync(cts.Token);
            var drainErr = proc.StandardError.ReadToEndAsync(cts.Token);
            try
            {
                proc.WaitForExitAsync(cts.Token).GetAwaiter().GetResult();
                Task.WhenAll(drainOut, drainErr).Wait(TimeSpan.FromMilliseconds(500));
                return proc.ExitCode == 0;
            }
            catch (OperationCanceledException)
            {
                try { proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
                return false;
            }
        }
        catch
        {
            return false;
        }
    }

    public static async Task<(double DurationSec, int Width, int Height)> ProbeMediaAsync(string ffmpegPath, string inputPath)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add("-hide_banner");
            psi.ArgumentList.Add("-i");
            psi.ArgumentList.Add(inputPath);

            using var proc = Process.Start(psi);
            if (proc is null) return (0, 0, 0);
            string stderr = await proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync();
            return FfmpegArgs.ParseProbeOutput(stderr);
        }
        catch
        {
            return (0, 0, 0);
        }
    }

    public static async Task<string?> GenerateThumbnailAsync(string ffmpegPath, string inputPath, string thumbPath, double durationSec)
    {
        double seek = durationSec > 1.5 ? Math.Min(1.0, durationSec * 0.25) : 0.0;
        if (await RunThumbAsync(ffmpegPath, inputPath, thumbPath, seek)) return thumbPath;
        if (seek > 0 && await RunThumbAsync(ffmpegPath, inputPath, thumbPath, 0.0)) return thumbPath;
        return null;
    }

    private static async Task<bool> RunThumbAsync(string ffmpegPath, string inputPath, string thumbPath, double seek)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
            };
            foreach (var a in FfmpegArgs.BuildThumbnailArgs(inputPath, thumbPath, seek))
            {
                psi.ArgumentList.Add(a);
            }
            using var proc = Process.Start(psi);
            if (proc is null) return false;
            await proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync();
            return proc.ExitCode == 0 && File.Exists(thumbPath) && new FileInfo(thumbPath).Length > 0;
        }
        catch
        {
            return false;
        }
    }
}
