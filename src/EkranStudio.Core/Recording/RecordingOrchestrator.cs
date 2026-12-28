using System.Diagnostics;
using System.Runtime.InteropServices;
using EkranStudio.Core.Capture;
using EkranStudio.Core.Encoding;
using EkranStudio.Core.Models;
using EkranStudio.Core.Storage;
using EkranStudio.Core.Utils;

namespace EkranStudio.Core.Recording;

public sealed class PreparedSession
{
    public required AppSettings Settings { get; init; }
    public required CaptureMode Mode { get; init; }
    public required IVideoCaptureSource Capturer { get; init; }
    public required WasapiAudioMixer AudioMixer { get; init; }
    public required FfmpegPipeEncoder Encoder { get; init; }
    public required byte[] FrameBuffer { get; init; }
    public required string OutputPath { get; init; }
    public required string FileName { get; init; }
    public required DateTime StartedAt { get; init; }
    public required List<string> Warnings { get; init; }
}

/// <summary>
/// Coordinates capture warmup (parallel with countdown), 1ms Windows timer precision,
/// decoupled double-buffered capture + video pipe pumping for rock-solid 60 FPS,
/// synchronized lockstep pause/resume, and sub-second MP4/WebM finalization.
/// </summary>
public sealed class RecordingOrchestrator : IDisposable
{
    [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    private static extern uint TimeBeginPeriod(uint uPeriod);

    [DllImport("winmm.dll", EntryPoint = "timeEndPeriod")]
    private static extern uint TimeEndPeriod(uint uPeriod);

    private readonly AppStore _store;
    private readonly AppLogger _logger;
    private readonly object _stateLock = new();
    private readonly object _bufferLock = new();
    private readonly object _clockLock = new();

    private PreparedSession? _session;
    private readonly CursorAndClickOverlay _clickOverlay = new();
    private byte[]? _captureBuf;
    private byte[]? _sharedBuf;
    private byte[]? _encodeBuf;
    private bool _hasNewSharedFrame;
    private Thread? _captureThread;
    private Thread? _videoThread;
    private Thread? _audioThread;
    private CancellationTokenSource? _pumpCts;
    private volatile bool _isPaused;
    private volatile bool _fatalPipeError;
    private string? _fatalErrorMsg;
    private bool _timerPeriodActive;

    private readonly Stopwatch _clock = new();
    private long _accumulatedPausedMs;
    private long _pauseStartedMs;
    private System.Timers.Timer? _uiTimer;

    // Frame timing stats for diagnostics
    private long _framesWritten;
    private double _maxFrameGapMs;

    public string FfmpegPath { get; }
    public string LastCaptureBackend { get; private set; } = "—";
    public string LastEncoder { get; private set; } = "—";
    public RecordingStatus Status { get; private set; } = RecordingStatus.Idle;

    public event Action<RecordingStateSnapshot>? StateChanged;
    public event Action<RecordingItem, IReadOnlyList<string>>? RecordingSaved;
    public event Action<string>? UnexpectedStop;

    public RecordingOrchestrator(AppStore store, AppLogger logger)
    {
        _store = store;
        _logger = logger;
        FfmpegPath = FfmpegPipeEncoder.ResolveFfmpegPath();
    }

    public void NotifyMouseClick(int screenX, int screenY, bool isRightClick)
    {
        if (Status is RecordingStatus.Recording or RecordingStatus.Paused)
        {
            _clickOverlay.RecordClick(screenX, screenY, isRightClick);
        }
    }

    public async Task<PreparedSession> PrepareAsync(
        AppSettings settings,
        CaptureMode mode,
        MonitorInfoItem? monitor,
        RegionRect? region,
        IntPtr windowHandle,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var warnings = new List<string>();
        _clickOverlay.ClearClicks();

        IVideoCaptureSource? capturer = null;
        WasapiAudioMixer? audioMixer = null;
        FfmpegPipeEncoder? encoder = null;

        try
        {
            capturer = CreateCapturer(settings, mode, monitor, region, windowHandle, warnings);
            LastCaptureBackend = capturer.BackendName;

            int bufLen = capturer.FrameByteLength;
            byte[] frameBuffer = new byte[bufLen];
            capturer.TryCaptureFrame(frameBuffer);

            ct.ThrowIfCancellationRequested();

            audioMixer = new WasapiAudioMixer(
                settings.RecordSystemAudio,
                settings.RecordMic,
                settings.MicDeviceId,
                _logger,
                settings.MicNoiseGate);
            warnings.AddRange(audioMixer.Warnings);

            // Ensure output directory is writable (e.g. unplugged USB drive -> fall back to default Videos folder)
            string outputDir = settings.OutputDir;
            try
            {
                Directory.CreateDirectory(outputDir);
            }
            catch (Exception ex)
            {
                _logger.Warn("Orchestrator", $"OutputDir '{outputDir}' unavailable ({ex.Message}), falling back to default.");
                outputDir = _store.DefaultOutputDir;
                Directory.CreateDirectory(outputDir);
                warnings.Add($"Папка сохранения недоступна — использована стандартная: {outputDir}");
            }

            // Warn/abort early when disk has < 100 MB free
            try
            {
                string? root = Path.GetPathRoot(Path.GetFullPath(outputDir));
                if (!string.IsNullOrEmpty(root))
                {
                    var drive = new DriveInfo(root);
                    if (drive.IsReady && drive.AvailableFreeSpace < 100L * 1024 * 1024)
                    {
                        throw new InvalidOperationException("Недостаточно свободного места на диске (нужно минимум 100 МБ).");
                    }
                }
            }
            catch (InvalidOperationException)
            {
                throw;
            }
            catch
            {
                // Ignore DriveInfo failures for network/virtual paths
            }

            var now = DateTime.Now;
            string fileName = FormatUtils.BuildRecordingFileName(now, settings.Format);
            string outputPath = Path.Combine(outputDir, fileName);
            int counter = 1;
            while (File.Exists(outputPath))
            {
                string stem = Path.GetFileNameWithoutExtension(fileName);
                string ext = Path.GetExtension(fileName);
                fileName = $"{stem}_{counter}{ext}";
                outputPath = Path.Combine(outputDir, fileName);
                counter++;
            }

            string encoderName = await Task.Run(
                () => FfmpegPipeEncoder.SelectEncoder(FfmpegPath, settings.Format, settings.EncoderMode, _logger), ct);
            LastEncoder = encoderName;

            try
            {
                encoder = new FfmpegPipeEncoder(
                    FfmpegPath,
                    outputPath,
                    capturer.Width,
                    capturer.Height,
                    settings.Fps,
                    settings.Format,
                    settings.Quality,
                    audioMixer.HasAnyAudio,
                    encoderName,
                    _logger,
                    capturer.FfmpegPixelFormat,
                    capturer.FrameByteLength);
                await encoder.WaitForVideoPipeConnectedAsync(TimeSpan.FromSeconds(5), ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (encoderName != "libx264" && settings.Format == VideoFormat.Mp4)
            {
                try { encoder?.Abort(); } catch { /* ignore */ }
                try { encoder?.Dispose(); } catch { /* ignore */ }
                encoder = null;

                _logger.Warn("Orchestrator", $"Encoder {encoderName} failed, falling back to libx264: {ex.Message}");
                warnings.Add($"Аппаратный кодер {encoderName} недоступен — использован универсальный x264.");
                encoderName = "libx264";
                LastEncoder = encoderName;
                encoder = new FfmpegPipeEncoder(
                    FfmpegPath,
                    outputPath,
                    capturer.Width,
                    capturer.Height,
                    settings.Fps,
                    settings.Format,
                    settings.Quality,
                    audioMixer.HasAnyAudio,
                    encoderName,
                    _logger,
                    capturer.FfmpegPixelFormat,
                    capturer.FrameByteLength);
                await encoder.WaitForVideoPipeConnectedAsync(TimeSpan.FromSeconds(5), ct);
            }

            ct.ThrowIfCancellationRequested();

            var session = new PreparedSession
            {
                Settings = settings.Clone(),
                Mode = mode,
                Capturer = capturer,
                AudioMixer = audioMixer,
                Encoder = encoder,
                FrameBuffer = frameBuffer,
                OutputPath = outputPath,
                FileName = fileName,
                StartedAt = now,
                Warnings = warnings,
            };

            lock (_stateLock)
            {
                ct.ThrowIfCancellationRequested();
                _session = session;
            }

            _logger.Info(
                "Orchestrator",
                $"Prepared in {sw.ElapsedMilliseconds} ms | backend={capturer.BackendName} | encoder={encoderName} | {capturer.Width}x{capturer.Height}@{settings.Fps} | sysAudio={audioMixer.HasSystemAudio} | mic={audioMixer.HasMic}");
            return session;
        }
        catch
        {
            try { encoder?.Abort(); } catch { /* ignore */ }
            try { encoder?.Dispose(); } catch { /* ignore */ }
            try { audioMixer?.Dispose(); } catch { /* ignore */ }
            try { capturer?.Dispose(); } catch { /* ignore */ }
            throw;
        }
    }

    /// <summary>
    /// Refreshes the prepared session's Frame 0 after countdown &amp; window hide so neither CountdownWindow
    /// nor MainWindow ever leaks into the beginning of the recorded video.
    /// </summary>
    public void RefreshInitialFrame()
    {
        var session = _session;
        if (session is null) return;
        session.Capturer.FlushAndCaptureFreshFrame(session.FrameBuffer);
    }

    public void BeginRecording()
    {
        var session = _session ?? throw new InvalidOperationException("Сессия не подготовлена.");

        // Always grab a fresh post-countdown Frame 0 right before pumping starts (never reuse t=-3s frame!)
        session.Capturer.FlushAndCaptureFreshFrame(session.FrameBuffer);

        int bufLen = session.FrameBuffer.Length;
        _captureBuf = new byte[bufLen];
        _sharedBuf = new byte[bufLen];
        _encodeBuf = new byte[bufLen];
        Buffer.BlockCopy(session.FrameBuffer, 0, _sharedBuf, 0, bufLen);
        Buffer.BlockCopy(session.FrameBuffer, 0, _encodeBuf, 0, bufLen);
        _hasNewSharedFrame = false;

        _isPaused = false;
        _fatalPipeError = false;
        _fatalErrorMsg = null;
        _accumulatedPausedMs = 0;
        _framesWritten = 0;
        _maxFrameGapMs = 0;

        AcquireHighResTimer();
        _clock.Restart();
        _pumpCts = new CancellationTokenSource();

        session.AudioMixer.Start();

        var token = _pumpCts.Token;
        _captureThread = new Thread(() => RunCaptureLoop(session, token))
        {
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal,
            Name = "EkranStudio-Capture",
        };
        _captureThread.Start();

        _videoThread = new Thread(() => RunVideoPump(session, token))
        {
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal,
            Name = "EkranStudio-VideoPump",
        };
        _videoThread.Start();

        if (session.AudioMixer.HasAnyAudio)
        {
            _audioThread = new Thread(() => RunAudioPump(session, token))
            {
                IsBackground = true,
                Priority = ThreadPriority.AboveNormal,
                Name = "EkranStudio-AudioPump",
            };
            _audioThread.Start();
        }

        _uiTimer = new System.Timers.Timer(250);
        _uiTimer.Elapsed += (_, _) =>
        {
            if (_fatalPipeError)
            {
                _uiTimer?.Stop();
                UnexpectedStop?.Invoke(_fatalErrorMsg ?? "Поток записи неожиданно прервался.");
                return;
            }
            RaiseState(Status);
        };
        _uiTimer.Start();

        SetStatus(RecordingStatus.Recording, session.Warnings.FirstOrDefault());
        _logger.Info("Orchestrator", $"Recording started immediately at t=0 (1ms timer, triple-buffered zero-copy, pix_fmt={session.Capturer.FfmpegPixelFormat}).");
    }

    /// <summary>
    /// Continuously captures frames into _captureBuf and swaps references with _sharedBuf under a nanosecond lock
    /// (zero frame copy!). Event-driven backends (DXGI/WGC) pace themselves via OS waits.
    /// </summary>
    private void RunCaptureLoop(PreparedSession session, CancellationToken ct)
    {
        double targetIntervalMs = 1000.0 / Math.Max(15, session.Settings.Fps);
        int sleepMs = Math.Clamp((int)Math.Floor(targetIntervalMs / 2.0), 4, 12);
        bool eventDriven = session.Capturer.IsEventDriven;
        var pollSw = Stopwatch.StartNew();

        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (_isPaused)
                {
                    Thread.Sleep(15);
                    continue;
                }

                pollSw.Restart();
                var cap = _captureBuf;
                if (cap is null) break;

                bool updated = session.Capturer.TryCaptureFrame(cap);
                if (updated)
                {
                    lock (_bufferLock)
                    {
                        (_captureBuf, _sharedBuf) = (_sharedBuf, _captureBuf);
                        _hasNewSharedFrame = true;
                    }
                }

                long elapsed = pollSw.ElapsedMilliseconds;
                if (eventDriven)
                {
                    // Guard against tight spinning if an error causes immediate return
                    if (!updated && elapsed < 2)
                    {
                        Thread.Sleep(1);
                    }
                }
                else
                {
                    int remaining = sleepMs - (int)elapsed;
                    if (remaining > 0)
                    {
                        Thread.Sleep(remaining);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested)
            {
                _logger.Warn("CaptureLoop", $"Capture loop exited: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Sends CFR video frames to FFmpeg at exact target intervals via zero-copy triple-buffer pointer swap.
    /// </summary>
    private void RunVideoPump(PreparedSession session, CancellationToken ct)
    {
        int frameBytes = session.FrameBuffer.Length;
        double frameIntervalMs = 1000.0 / Math.Max(15, session.Settings.Fps);
        long frameIndex = 0;
        double lastWriteMs = 0;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (_isPaused)
                {
                    Thread.Sleep(10);
                    continue;
                }

                double activeMs = GetActiveElapsedMs();
                double targetMs = frameIndex * frameIntervalMs;
                double waitMs = targetMs - activeMs;

                if (waitMs > 3.0)
                {
                    Thread.Sleep((int)Math.Floor(waitMs - 2.0));
                    continue;
                }
                if (waitMs > 0.2)
                {
                    Thread.SpinWait(50);
                    continue;
                }

                lock (_bufferLock)
                {
                    if (_hasNewSharedFrame && _sharedBuf is not null && _encodeBuf is not null)
                    {
                        (_encodeBuf, _sharedBuf) = (_sharedBuf, _encodeBuf);
                        _hasNewSharedFrame = false;
                    }
                }

                var encodeBuf = _encodeBuf;
                if (encodeBuf is null) break;

                // Catch up at most 2 frames if the OS preempted us briefly, keeping A/V duration locked 1:1
                int behind = Math.Clamp((int)Math.Floor((activeMs - targetMs) / frameIntervalMs), 0, 2);
                int sendCount = 1 + behind;
                for (int s = 0; s < sendCount && !ct.IsCancellationRequested; s++)
                {
                    session.Encoder.WriteVideoFrame(encodeBuf, frameBytes);
                    frameIndex++;
                    _framesWritten++;
                }

                if (_framesWritten > sendCount)
                {
                    double gap = activeMs - lastWriteMs;
                    if (gap > _maxFrameGapMs) _maxFrameGapMs = gap;
                    if (gap > 50.0)
                    {
                        _logger.Warn("VideoPump", $"Frame gap {gap:0.0} ms at activeMs={activeMs:0.0} ms (frame={_framesWritten})");
                    }
                }
                lastWriteMs = activeMs;
            }
        }
        catch (IOException ex)
        {
            if (!ct.IsCancellationRequested)
            {
                _fatalErrorMsg = $"Ошибка записи видеокадров: {ex.Message}";
                _fatalPipeError = true;
                _logger.Error("VideoPump", _fatalErrorMsg);
            }
        }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested)
            {
                _fatalErrorMsg = $"Сбой захвата видео: {ex.Message}";
                _fatalPipeError = true;
                _logger.Error("VideoPump", _fatalErrorMsg);
            }
        }
    }

    private void RunAudioPump(PreparedSession session, CancellationToken ct)
    {
        const int chunkMs = 20;
        const int chunkBytes = WasapiAudioMixer.TargetSampleRate * WasapiAudioMixer.TargetChannels * 2 / (1000 / chunkMs);
        byte[] pcmBuf = new byte[chunkBytes];
        long chunkIndex = 0;

        try
        {
            if (!session.Encoder.WaitForAudioPipeConnected(TimeSpan.FromSeconds(5)))
            {
                _logger.Warn("AudioPump", "Audio pipe did not connect within timeout.");
                return;
            }

            // AudioMixer.Start() buffers from t=0; flush from chunk 0 so audio_pts=0 matches video_pts=0 1:1
            chunkIndex = 0;

            while (!ct.IsCancellationRequested)
            {
                if (_isPaused)
                {
                    session.AudioMixer.ReadPcm16(pcmBuf, 0, pcmBuf.Length);
                    Thread.Sleep(chunkMs);
                    continue;
                }

                double activeMs = GetActiveElapsedMs();
                double targetMs = chunkIndex * chunkMs;
                double waitMs = targetMs - activeMs;
                if (waitMs > 2.5)
                {
                    Thread.Sleep((int)Math.Min(waitMs - 1.5, 10));
                    continue;
                }

                int read = session.AudioMixer.ReadPcm16(pcmBuf, 0, pcmBuf.Length);
                if (read > 0)
                {
                    session.Encoder.WriteAudioPcm(pcmBuf, 0, read);
                }
                chunkIndex++;
            }
        }
        catch (IOException ex)
        {
            if (!ct.IsCancellationRequested)
            {
                _logger.Warn("AudioPump", $"Audio pipe closed: {ex.Message}");
            }
        }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested)
            {
                _logger.Warn("AudioPump", $"Audio pump error: {ex.Message}");
            }
        }
    }

    public bool TogglePause()
    {
        if (_session is null) return false;
        lock (_clockLock)
        {
            if (Status == RecordingStatus.Recording)
            {
                _isPaused = true;
                _pauseStartedMs = _clock.ElapsedMilliseconds;
                SetStatus(RecordingStatus.Paused);
                _logger.Info("Orchestrator", "Paused.");
                return true;
            }
            if (Status == RecordingStatus.Paused)
            {
                // Flush stale audio accumulated during pause so resume stays strictly in sync
                _session.AudioMixer.ClearBuffers();
                _accumulatedPausedMs += _clock.ElapsedMilliseconds - _pauseStartedMs;
                _isPaused = false;
                SetStatus(RecordingStatus.Recording);
                _logger.Info("Orchestrator", "Resumed.");
                return false;
            }
            return _isPaused;
        }
    }

    public bool ToggleMicMute()
    {
        if (_session is null) return false;
        bool next = !_session.AudioMixer.IsMicMuted;
        _session.AudioMixer.SetMicMuted(next);
        RaiseState(Status);
        return next;
    }

    public void SetCountdownState(int value)
    {
        lock (_stateLock)
        {
            Status = value > 0 ? RecordingStatus.Countdown : RecordingStatus.Idle;
        }
        StateChanged?.Invoke(new RecordingStateSnapshot
        {
            Status = value > 0 ? RecordingStatus.Countdown : RecordingStatus.Idle,
            CountdownValue = value,
        });
    }

    public async Task<RecordingItem?> StopAsync()
    {
        var session = _session;
        if (session is null)
        {
            ReleaseHighResTimer();
            SetStatus(RecordingStatus.Idle);
            return null;
        }

        double recordedSec = GetActiveElapsedSec();
        long frames = _framesWritten;
        double maxGap = _maxFrameGapMs;
        double avgInterval = frames > 1 && recordedSec > 0 ? (recordedSec * 1000.0) / frames : 0;

        _uiTimer?.Stop();
        _uiTimer?.Dispose();
        _uiTimer = null;

        SetStatus(RecordingStatus.Processing);

        _pumpCts?.Cancel();
        _captureThread?.Join(TimeSpan.FromSeconds(2));
        bool videoJoined = _videoThread?.Join(TimeSpan.FromSeconds(2)) ?? true;
        bool audioJoined = _audioThread?.Join(TimeSpan.FromSeconds(2)) ?? true;
        if (!videoJoined || !audioJoined)
        {
            // Unblock any pending synchronous NamedPipe write before final join
            session.Encoder.ClosePipes();
            if (!videoJoined) _videoThread?.Join(TimeSpan.FromSeconds(1));
            if (!audioJoined) _audioThread?.Join(TimeSpan.FromSeconds(1));
        }
        _clock.Stop();
        ReleaseHighResTimer();

        var finalizeSw = Stopwatch.StartNew();
        var (ok, exitCode, stderrTail) = await session.Encoder.FinishAsync(TimeSpan.FromSeconds(15));
        finalizeSw.Stop();

        int width = session.Capturer.Width;
        int height = session.Capturer.Height;
        string backendUsed = session.Capturer.BackendName;
        var warnings = session.Warnings.ToList();

        CleanupSessionResources(session);
        _session = null;

        if (!ok)
        {
            string err = $"Не удалось сохранить видео (код FFmpeg {exitCode}). {stderrTail}";
            _logger.Error("Orchestrator", err);
            SetStatus(RecordingStatus.Idle, error: err);
            throw new InvalidOperationException(err);
        }

        var probe = await FfmpegPipeEncoder.ProbeMediaAsync(FfmpegPath, session.OutputPath);
        double finalDuration = probe.DurationSec > 0 ? probe.DurationSec : Math.Round(recordedSec, 1);
        string id = Guid.NewGuid().ToString("N");
        string thumbPath = Path.Combine(_store.ThumbnailsDir, $"{id}.jpg");
        string? thumb = await FfmpegPipeEncoder.GenerateThumbnailAsync(FfmpegPath, session.OutputPath, thumbPath, finalDuration);
        long fileSize = new FileInfo(session.OutputPath).Length;

        var item = new RecordingItem
        {
            Id = id,
            FileName = session.FileName,
            FilePath = session.OutputPath,
            ThumbnailPath = thumb,
            Format = session.Settings.Format,
            CreatedAt = session.StartedAt,
            DurationSec = finalDuration,
            Width = probe.Width > 0 ? probe.Width : width,
            Height = probe.Height > 0 ? probe.Height : height,
            SizeBytes = fileSize,
            Mode = session.Mode,
            CaptureBackendUsed = backendUsed,
        };

        _store.AddRecording(item);
        _logger.Info(
            "Orchestrator",
            $"Saved {item.FileName} in {finalizeSw.ElapsedMilliseconds} ms | {item.SizeBytes} B | {item.Width}x{item.Height} | dur={item.DurationSec:0.0}s (wall={recordedSec:0.00}s) | frames={frames} avgInterval={avgInterval:0.00}ms maxGap={maxGap:0.0}ms | backend={backendUsed}");
        if (item.SizeBytes < 1024)
        {
            _logger.Warn("Orchestrator", $"Small output stderr: {stderrTail}");
        }

        SetStatus(RecordingStatus.Idle);
        RecordingSaved?.Invoke(item, warnings);
        return item;
    }

    public void Abort()
    {
        _uiTimer?.Stop();
        _uiTimer?.Dispose();
        _uiTimer = null;
        _pumpCts?.Cancel();
        _captureThread?.Join(TimeSpan.FromSeconds(1));
        _videoThread?.Join(TimeSpan.FromSeconds(1));
        _audioThread?.Join(TimeSpan.FromSeconds(1));
        _clock.Stop();
        ReleaseHighResTimer();

        var session = _session;
        _session = null;
        if (session is not null)
        {
            session.Encoder.Abort();
            CleanupSessionResources(session);
        }
        SetStatus(RecordingStatus.Idle);
    }

    private void AcquireHighResTimer()
    {
        if (_timerPeriodActive) return;
        try
        {
            TimeBeginPeriod(1);
            _timerPeriodActive = true;
        }
        catch { /* ignore */ }
    }

    private void ReleaseHighResTimer()
    {
        if (!_timerPeriodActive) return;
        try
        {
            TimeEndPeriod(1);
            _timerPeriodActive = false;
        }
        catch { /* ignore */ }
    }

    private IVideoCaptureSource CreateCapturer(
        AppSettings settings,
        CaptureMode mode,
        MonitorInfoItem? monitor,
        RegionRect? region,
        IntPtr windowHandle,
        List<string> warnings)
    {
        if (mode == CaptureMode.Window)
        {
            if (windowHandle == IntPtr.Zero) throw new InvalidOperationException("Окно не выбрано.");
            if (settings.CaptureBackend != CaptureBackend.Gdi && WgcWindowCapturer.IsSupported())
            {
                try
                {
                    return new WgcWindowCapturer(windowHandle, _logger, _clickOverlay, settings.HighlightClicks);
                }
                catch (Exception ex)
                {
                    _logger.Warn("Capture", $"WGC init failed ({ex.Message}), falling back to PrintWindow.");
                }
            }
            return new GdiScreenCapturer(windowHandle, _clickOverlay, settings.HighlightClicks);
        }

        monitor ??= SourceEnumerator.GetMonitors().FirstOrDefault()
                    ?? throw new InvalidOperationException("Не найден ни один монитор.");

        int cropX = 0, cropY = 0, cropW = monitor.Width, cropH = monitor.Height;
        if (mode == CaptureMode.Region && region is not null)
        {
            (cropX, cropY, cropW, cropH) = RegionMath.ToPhysicalCrop(region, monitor.Width, monitor.Height);
        }

        if (settings.CaptureBackend != CaptureBackend.Gdi)
        {
            try
            {
                return new DxgiScreenCapturer(
                    monitor.DeviceName,
                    monitor.Left,
                    monitor.Top,
                    cropX,
                    cropY,
                    cropW,
                    cropH,
                    _logger,
                    _clickOverlay,
                    settings.HighlightClicks);
            }
            catch (Exception ex)
            {
                _logger.Warn("Capture", $"DXGI init failed ({ex.Message}), falling back to GDI.");
                if (settings.CaptureBackend == CaptureBackend.Dxgi)
                {
                    warnings.Add("DXGI недоступен — использован универсальный захват GDI.");
                }
            }
        }

        return new GdiScreenCapturer(monitor.Left + cropX, monitor.Top + cropY, cropW, cropH, _clickOverlay, settings.HighlightClicks);
    }

    private double GetActiveElapsedMs()
    {
        lock (_clockLock)
        {
            if (!_clock.IsRunning) return 0;
            long now = _isPaused ? _pauseStartedMs : _clock.ElapsedMilliseconds;
            return Math.Max(0, now - _accumulatedPausedMs);
        }
    }

    public double GetActiveElapsedSec() => GetActiveElapsedMs() / 1000.0;

    private void SetStatus(RecordingStatus status, string? warning = null, string? error = null)
    {
        lock (_stateLock) Status = status;
        RaiseState(status, warning, error);
    }

    public RecordingStateSnapshot GetCurrentSnapshot()
    {
        RecordingStatus status;
        lock (_stateLock) status = Status;
        return BuildSnapshot(status);
    }

    private void RaiseState(RecordingStatus status, string? warning = null, string? error = null)
    {
        StateChanged?.Invoke(BuildSnapshot(status, warning, error));
    }

    private RecordingStateSnapshot BuildSnapshot(RecordingStatus status, string? warning = null, string? error = null)
    {
        var sess = _session;
        return new RecordingStateSnapshot
        {
            Status = status,
            ElapsedSec = status is RecordingStatus.Recording or RecordingStatus.Paused ? GetActiveElapsedSec() : 0,
            MicMuted = sess?.AudioMixer.IsMicMuted ?? false,
            HasMic = sess?.AudioMixer.HasMic ?? false,
            HasSystemAudio = sess?.AudioMixer.HasSystemAudio ?? false,
            Mode = sess?.Mode ?? CaptureMode.Screen,
            ActiveBackend = sess?.Capturer.BackendName ?? LastCaptureBackend,
            ActiveEncoder = sess?.Encoder.EncoderName ?? LastEncoder,
            Warning = warning,
            Error = error,
        };
    }

    private void CleanupSessionResources(PreparedSession session)
    {
        try { session.AudioMixer.Dispose(); } catch { /* ignore */ }
        try { session.Capturer.Dispose(); } catch { /* ignore */ }
        try { session.Encoder.Dispose(); } catch { /* ignore */ }
        _pumpCts?.Dispose();
        _pumpCts = null;
        _captureThread = null;
        _videoThread = null;
        _audioThread = null;
        _captureBuf = null;
        _sharedBuf = null;
        _encodeBuf = null;
        _hasNewSharedFrame = false;
        _clickOverlay.ClearClicks();
    }

    public void Dispose()
    {
        Abort();
        _clickOverlay.Dispose();
    }
}
