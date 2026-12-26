using EkranStudio.Core.Models;
using EkranStudio.Core.Utils;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace EkranStudio.Core.Capture;

/// <summary>
/// Mixes system audio (WASAPI Loopback) and microphone into a continuous 48 kHz stereo 16-bit PCM stream.
/// Uses BufferedWaveProvider(ReadFully = true) + WdlResamplingSampleProvider (zero Media Foundation dependency)
/// so audio remains rock-solid even on silent desktops, muted mics, or Windows N editions.
/// </summary>
public sealed class WasapiAudioMixer : IDisposable
{
    public const int TargetSampleRate = 48000;
    public const int TargetChannels = 2;

    private readonly AppLogger? _logger;
    private WasapiLoopbackCapture? _loopback;
    private WasapiCapture? _micCapture;
    private BufferedWaveProvider? _loopbackBuffer;
    private BufferedWaveProvider? _micBuffer;
    private VolumeSampleProvider? _micVolume;
    private MixingSampleProvider? _mixer;
    private IWaveProvider? _output16;
    private bool _disposed;

    public bool HasSystemAudio { get; private set; }
    public bool HasMic { get; private set; }
    public bool IsMicMuted { get; private set; }
    public List<string> Warnings { get; } = [];

    public WasapiAudioMixer(
        bool recordSystemAudio,
        bool recordMic,
        string micDeviceId,
        AppLogger? logger = null,
        bool micNoiseGate = true)
    {
        _logger = logger;
        var inputs = new List<ISampleProvider>();

        if (recordSystemAudio)
        {
            var sysProvider = TryInitLoopback();
            if (sysProvider is not null)
            {
                inputs.Add(sysProvider);
                HasSystemAudio = true;
            }
            else
            {
                Warnings.Add("Системный звук недоступен — запись идёт без звука ПК.");
            }
        }

        if (recordMic)
        {
            var micProvider = TryInitMic(micDeviceId);
            if (micProvider is not null)
            {
                ISampleProvider micChain = micNoiseGate
                    ? new NoiseGateSampleProvider(micProvider)
                    : micProvider;
                _micVolume = new VolumeSampleProvider(micChain) { Volume = 1.0f };
                inputs.Add(_micVolume);
                HasMic = true;
            }
            else
            {
                Warnings.Add("Микрофон недоступен или доступ запрещён в Windows — запись идёт без микрофона.");
            }
        }

        if (inputs.Count > 0)
        {
            var targetFormat = WaveFormat.CreateIeeeFloatWaveFormat(TargetSampleRate, TargetChannels);
            _mixer = new MixingSampleProvider(targetFormat) { ReadFully = true };
            foreach (var input in inputs)
            {
                _mixer.AddMixerInput(input);
            }
            _output16 = new SampleToWaveProvider16(_mixer);
        }
    }

    public bool HasAnyAudio => _output16 is not null;

    public void Start()
    {
        try { _loopback?.StartRecording(); }
        catch (Exception ex)
        {
            _logger?.Warn("Audio", $"Loopback StartRecording failed: {ex.Message}");
        }

        try { _micCapture?.StartRecording(); }
        catch (Exception ex)
        {
            _logger?.Warn("Audio", $"Mic StartRecording failed: {ex.Message}");
        }
    }

    public void SetMicMuted(bool muted)
    {
        IsMicMuted = muted;
        if (_micVolume is not null)
        {
            _micVolume.Volume = muted ? 0.0f : 1.0f;
        }
    }

    public void ClearBuffers()
    {
        try { _loopbackBuffer?.ClearBuffer(); } catch { /* ignore */ }
        try { _micBuffer?.ClearBuffer(); } catch { /* ignore */ }
    }

    public int ReadPcm16(byte[] buffer, int offset, int count)
    {
        if (_output16 is null) return 0;
        return _output16.Read(buffer, offset, count);
    }

    private ISampleProvider? TryInitLoopback()
    {
        try
        {
            var loopback = new WasapiLoopbackCapture();
            var buffered = new BufferedWaveProvider(loopback.WaveFormat)
            {
                BufferDuration = TimeSpan.FromSeconds(2),
                ReadFully = true,
                DiscardOnBufferOverflow = true,
            };
            loopback.DataAvailable += (_, e) =>
            {
                if (e.BytesRecorded > 0)
                {
                    buffered.AddSamples(e.Buffer, 0, e.BytesRecorded);
                }
            };
            loopback.RecordingStopped += (_, e) =>
            {
                if (e.Exception is not null)
                    _logger?.Warn("Audio", $"Loopback stopped with error: {e.Exception.Message}");
            };
            _loopback = loopback;
            _loopbackBuffer = buffered;
            return AdaptToTargetFormat(buffered);
        }
        catch (Exception ex)
        {
            _logger?.Warn("Audio", $"Loopback init failed: {ex.Message}");
            return null;
        }
    }

    private ISampleProvider? TryInitMic(string micDeviceId)
    {
        try
        {
            MMDevice? device = null;
            using var enumerator = new MMDeviceEnumerator();
            if (!string.IsNullOrWhiteSpace(micDeviceId) && micDeviceId != "default")
            {
                try { device = enumerator.GetDevice(micDeviceId); }
                catch { device = null; }
            }
            device ??= enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);

            var capture = new WasapiCapture(device);
            var buffered = new BufferedWaveProvider(capture.WaveFormat)
            {
                BufferDuration = TimeSpan.FromSeconds(2),
                ReadFully = true,
                DiscardOnBufferOverflow = true,
            };
            capture.DataAvailable += (_, e) =>
            {
                if (e.BytesRecorded > 0)
                {
                    buffered.AddSamples(e.Buffer, 0, e.BytesRecorded);
                }
            };
            capture.RecordingStopped += (_, e) =>
            {
                if (e.Exception is not null)
                    _logger?.Warn("Audio", $"Mic stopped with error: {e.Exception.Message}");
            };
            _micCapture = capture;
            _micBuffer = buffered;
            return AdaptToTargetFormat(buffered);
        }
        catch (Exception ex)
        {
            _logger?.Warn("Audio", $"Mic init failed: {ex.Message}");
            return null;
        }
    }

    private static ISampleProvider AdaptToTargetFormat(BufferedWaveProvider buffered)
    {
        ISampleProvider sample = buffered.ToSampleProvider();

        // Normalize channel count to stereo
        if (sample.WaveFormat.Channels == 1)
        {
            sample = new MonoToStereoSampleProvider(sample);
        }
        else if (sample.WaveFormat.Channels > 2)
        {
            var multi = new MultiplexingSampleProvider([sample], 2);
            multi.ConnectInputToOutput(0, 0);
            multi.ConnectInputToOutput(1, 1);
            sample = multi;
        }

        // Resample to 48 kHz using WDL cross-platform resampler (no Media Foundation needed)
        if (sample.WaveFormat.SampleRate != TargetSampleRate)
        {
            sample = new WdlResamplingSampleProvider(sample, TargetSampleRate);
        }

        return sample;
    }

    public static List<AudioDeviceItem> GetMicrophones()
    {
        var items = new List<AudioDeviceItem>
        {
            new() { Id = "default", Name = "По умолчанию" },
        };
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            foreach (var dev in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
            {
                items.Add(new AudioDeviceItem { Id = dev.ID, Name = dev.FriendlyName });
            }
        }
        catch
        {
            // Return default-only list if audio service unavailable
        }
        return items;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _loopback?.StopRecording(); } catch { /* ignore */ }
        try { _micCapture?.StopRecording(); } catch { /* ignore */ }
        _loopback?.Dispose();
        _micCapture?.Dispose();
        _loopback = null;
        _micCapture = null;
    }
}

/// <summary>Lightweight live RMS level monitor for the UI microphone meter.</summary>
public sealed class MicLevelMonitor : IDisposable
{
    private WasapiCapture? _capture;
    public event Action<double>? LevelChanged;

    public void Start(string micDeviceId)
    {
        Stop();
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            MMDevice? device = null;
            if (!string.IsNullOrWhiteSpace(micDeviceId) && micDeviceId != "default")
            {
                try { device = enumerator.GetDevice(micDeviceId); } catch { device = null; }
            }
            device ??= enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);

            var capture = new WasapiCapture(device);
            capture.DataAvailable += (_, e) =>
            {
                if (e.BytesRecorded <= 0) return;
                var fmt = capture.WaveFormat;
                double sumSq = 0;
                int count = 0;
                if (fmt.Encoding == WaveFormatEncoding.IeeeFloat && fmt.BitsPerSample == 32)
                {
                    for (int i = 0; i + 3 < e.BytesRecorded; i += 4)
                    {
                        float s = BitConverter.ToSingle(e.Buffer, i);
                        sumSq += s * s;
                        count++;
                    }
                }
                else if (fmt.BitsPerSample == 16)
                {
                    for (int i = 0; i + 1 < e.BytesRecorded; i += 2)
                    {
                        float s = BitConverter.ToInt16(e.Buffer, i) / 32768f;
                        sumSq += s * s;
                        count++;
                    }
                }
                if (count > 0)
                {
                    double rms = Math.Sqrt(sumSq / count);
                    LevelChanged?.Invoke(Math.Clamp(rms * 3.8, 0.0, 1.0));
                }
            };
            _capture = capture;
            capture.StartRecording();
        }
        catch
        {
            LevelChanged?.Invoke(0);
        }
    }

    public void Stop()
    {
        var cap = _capture;
        _capture = null;
        if (cap is not null)
        {
            try { cap.StopRecording(); } catch { /* ignore */ }
            cap.Dispose();
        }
        LevelChanged?.Invoke(0);
    }

    public void Dispose() => Stop();
}

/// <summary>
/// Smooth RMS noise gate with hysteresis and gentle attenuation floor (-30 dB)
/// to suppress fan/room hiss during silence without clipping speech or dead-air pumping.
/// </summary>
public sealed class NoiseGateSampleProvider : ISampleProvider
{
    private readonly ISampleProvider _source;
    private readonly int _channels;
    private readonly float _openThreshold;
    private readonly float _closeThreshold;
    private readonly float _floorGain;
    private readonly float _attackCoeff;
    private readonly float _releaseCoeff;
    private readonly int _holdSamples;
    private readonly int _blockFrames;

    private float _currentGain;
    private int _holdRemaining;
    private bool _gateOpen;

    public WaveFormat WaveFormat => _source.WaveFormat;

    public NoiseGateSampleProvider(
        ISampleProvider source,
        float openThreshold = 0.008f,
        float closeThreshold = 0.005f,
        float floorGain = 0.03f,
        double attackMs = 8.0,
        double holdMs = 120.0,
        double releaseMs = 180.0)
    {
        _source = source;
        _channels = Math.Max(1, source.WaveFormat.Channels);
        _openThreshold = openThreshold;
        _closeThreshold = Math.Min(closeThreshold, openThreshold);
        _floorGain = Math.Clamp(floorGain, 0f, 1f);
        _currentGain = _floorGain;

        int sr = Math.Max(8000, source.WaveFormat.SampleRate);
        _blockFrames = Math.Max(1, sr / 100); // 10 ms RMS evaluation blocks
        _holdSamples = Math.Max(0, (int)(sr * holdMs / 1000.0));
        _attackCoeff = (float)Math.Exp(-1.0 / Math.Max(1.0, sr * attackMs / 1000.0));
        _releaseCoeff = (float)Math.Exp(-1.0 / Math.Max(1.0, sr * releaseMs / 1000.0));
    }

    public int Read(float[] buffer, int offset, int count)
    {
        int read = _source.Read(buffer, offset, count);
        if (read <= 0) return read;

        int idx = offset;
        int end = offset + read;
        int blockSamples = _blockFrames * _channels;

        while (idx < end)
        {
            int chunkEnd = Math.Min(end, idx + blockSamples);
            int chunkLen = chunkEnd - idx;

            double sumSq = 0;
            for (int i = idx; i < chunkEnd; i++)
            {
                float s = buffer[i];
                sumSq += s * s;
            }
            float rms = (float)Math.Sqrt(sumSq / Math.Max(1, chunkLen));
            int frames = Math.Max(1, chunkLen / _channels);

            if (rms >= _openThreshold)
            {
                _gateOpen = true;
                _holdRemaining = _holdSamples;
            }
            else if (_gateOpen)
            {
                if (rms >= _closeThreshold)
                {
                    _holdRemaining = _holdSamples;
                }
                else
                {
                    _holdRemaining -= frames;
                    if (_holdRemaining <= 0)
                    {
                        _gateOpen = false;
                        _holdRemaining = 0;
                    }
                }
            }

            float target = _gateOpen ? 1.0f : _floorGain;
            float coeff = target > _currentGain ? _attackCoeff : _releaseCoeff;

            for (int i = idx; i < chunkEnd; i += _channels)
            {
                _currentGain = target + coeff * (_currentGain - target);
                for (int c = 0; c < _channels && i + c < chunkEnd; c++)
                {
                    buffer[i + c] *= _currentGain;
                }
            }

            idx = chunkEnd;
        }

        return read;
    }
}
