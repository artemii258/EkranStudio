using NAudio.Wave;

namespace EkranStudio.Core.Utils;

/// <summary>
/// Synthesizes soft, crisp studio cues via NAudio without external audio assets.
/// Safe no-op on systems with no audio output device.
/// </summary>
public static class StudioSoundCue
{
    public static void PlayTick() => _ = PlayCoreAsync((520, 0.0, 0.08, 0.06f));

    /// <summary>
    /// Plays the start chime and awaits completion plus a short tail so WASAPI Loopback
    /// never records the chime into the beginning of the video.
    /// </summary>
    public static Task PlayStartAsync() => PlayCoreAsync(
        (660, 0.0, 0.095, 0.08f),
        (880, 0.075, 0.14, 0.08f));

    public static void PlayStop() => _ = PlayCoreAsync(
        (640, 0.0, 0.09, 0.065f),
        (480, 0.075, 0.13, 0.065f));

    private static Task PlayCoreAsync(params (double Freq, double StartSec, double DurationSec, float Peak)[] notes)
    {
        return Task.Run(() =>
        {
            try
            {
                const int sampleRate = 48000;
                double totalSec = notes.Max(n => n.StartSec + n.DurationSec) + 0.04;
                int totalSamples = (int)(totalSec * sampleRate);
                byte[] pcm = new byte[totalSamples * 2];

                foreach (var note in notes)
                {
                    int startIdx = (int)(note.StartSec * sampleRate);
                    int len = (int)(note.DurationSec * sampleRate);
                    for (int i = 0; i < len && startIdx + i < totalSamples; i++)
                    {
                        double t = i / (double)sampleRate;
                        double env = i < 350
                            ? i / 350.0
                            : Math.Max(0.0, 1.0 - (i - 350) / (double)Math.Max(1, len - 350));
                        env *= env;

                        double sample = Math.Sin(2.0 * Math.PI * note.Freq * t) * note.Peak * env;
                        int idx = (startIdx + i) * 2;
                        short existing = BitConverter.ToInt16(pcm, idx);
                        int mixed = Math.Clamp(existing + (int)(sample * short.MaxValue), short.MinValue, short.MaxValue);
                        pcm[idx] = (byte)(mixed & 0xFF);
                        pcm[idx + 1] = (byte)((mixed >> 8) & 0xFF);
                    }
                }

                using var ms = new MemoryStream(pcm);
                using var provider = new RawSourceWaveStream(ms, new WaveFormat(sampleRate, 16, 1));
                using var output = new WaveOutEvent();
                output.Init(provider);
                output.Play();
                while (output.PlaybackState == PlaybackState.Playing)
                {
                    Thread.Sleep(15);
                }
                // Extra 50 ms tail so Windows audio engine drains completely before loopback starts
                Thread.Sleep(50);
            }
            catch
            {
                // No playback device or audio service disabled — ignore cleanly
            }
        });
    }
}
