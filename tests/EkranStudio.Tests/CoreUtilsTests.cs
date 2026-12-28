using EkranStudio.Core.Capture;
using EkranStudio.Core.Encoding;
using EkranStudio.Core.Models;
using EkranStudio.Core.Storage;
using EkranStudio.Core.Utils;
using NAudio.Wave;
using Xunit;

namespace EkranStudio.Tests;

public class CoreUtilsTests
{
    [Theory]
    [InlineData(17763, false, false)]
    [InlineData(19041, true, false)]
    [InlineData(19045, true, false)]
    [InlineData(26100, true, true)]
    public void OsCompat_DetectsWin10AndWin11Correctly(int build, bool expectedExclude, bool expectedWin11)
    {
        Assert.Equal(expectedExclude, OsCompat.SupportsExcludeFromCapture(build));
        Assert.Equal(expectedWin11, OsCompat.IsWindows11(build));
    }

    [Fact]
    public void HotkeyUtils_ParsesFormatsAndDetectsConflicts()
    {
        var parsed = HotkeyUtils.Parse("CommandOrControl+Shift+r");
        Assert.NotNull(parsed);
        Assert.Equal("Ctrl+Shift+R", parsed!.Normalized);
        Assert.Equal("Ctrl + Shift + R", HotkeyUtils.FormatDisplay("ctrl+shift+r"));
        Assert.NotNull(HotkeyUtils.Parse("F9"));
        Assert.Null(HotkeyUtils.Parse("Shift"));
        Assert.Null(HotkeyUtils.Parse("R"));

        var defaults = HotkeyConfig.CreateDefault();
        Assert.Equal(HotkeyAction.ToggleRecording, HotkeyUtils.FindConflict(defaults, HotkeyAction.TogglePause, "Ctrl+Shift+R"));
        Assert.Null(HotkeyUtils.FindConflict(defaults, HotkeyAction.TogglePause, "Ctrl+Shift+P"));
        Assert.Null(HotkeyUtils.FindConflict(defaults, HotkeyAction.TogglePause, ""));
    }

    [Fact]
    public void FfmpegArgs_BuildsUniversalMp4AndWebmPipeArgs()
    {
        var mp4Args = FfmpegArgs.BuildLivePipeArgs(
            @"\\.\pipe\v", @"\\.\pipe\a", 1559, 883, 60,
            VideoFormat.Mp4, VideoQuality.High, "libx264", "out.mp4");

        Assert.Contains("1558x882", mp4Args);
        Assert.Contains("libx264", mp4Args);
        Assert.Contains("ultrafast", mp4Args);
        Assert.Contains("yuv420p", mp4Args);
        Assert.Contains("+faststart", mp4Args);
        Assert.Contains("aac", mp4Args);

        var mp4Args30 = FfmpegArgs.BuildLivePipeArgs(
            @"\\.\pipe\v", @"\\.\pipe\a", 1280, 720, 30,
            VideoFormat.Mp4, VideoQuality.High, "libx264", "out30.mp4");
        Assert.Contains("superfast", mp4Args30);

        var webmArgs = FfmpegArgs.BuildLivePipeArgs(
            @"\\.\pipe\v", null, 1280, 720, 30,
            VideoFormat.Webm, VideoQuality.Standard, "libvpx", "out.webm");

        Assert.Contains("libvpx", webmArgs);
        Assert.Contains("-an", webmArgs);
    }

    [Fact]
    public void FfmpegArgs_ParsesProbeOutput()
    {
        var (dur, w, h) = FfmpegArgs.ParseProbeOutput(
            "  Duration: 00:01:23.45, start: 0.000000\n  Stream #0:0: Video: h264, yuv420p, 1920x1080, 60 fps");
        Assert.Equal(83.5, dur);
        Assert.Equal(1920, w);
        Assert.Equal(1080, h);
    }

    [Fact]
    public void FormatUtils_And_AppStore_PersistAndMigrate()
    {
        Assert.Equal("Запись_2026-12-24_09-05-07.mp4",
            FormatUtils.BuildRecordingFileName(new DateTime(2026, 12, 24, 9, 5, 7), VideoFormat.Mp4));
        Assert.Equal("01:01:01", FormatUtils.FormatDuration(3661));
        Assert.Equal("1.0 КБ", FormatUtils.FormatBytes(1024));
        Assert.Equal("tokyo-night", FormatUtils.NormalizeThemeId("obsidian"));
        Assert.Equal("tokyo-night", FormatUtils.NormalizeThemeId("graphite"));
        Assert.Equal("one-light", FormatUtils.NormalizeThemeId("light"));
        Assert.Equal("one-light", FormatUtils.NormalizeThemeId("paper"));
        Assert.Equal("gruvbox", FormatUtils.NormalizeThemeId("everforest"));
        Assert.Equal("catppuccin", FormatUtils.NormalizeThemeId("nord"));

        string tempDir = Path.Combine(Path.GetTempPath(), "EkranStudioTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new AppStore(tempDir, Path.Combine(tempDir, "videos"));
            store.UpdateSettings(s => { s.Theme = "catppuccin"; s.Fps = 60; s.SendErrorReports = false; });
            var reloaded = new AppStore(tempDir, Path.Combine(tempDir, "videos"));
            Assert.Equal("catppuccin", reloaded.GetSettings().Theme);
            Assert.Equal(60, reloaded.GetSettings().Fps);
            Assert.False(reloaded.GetSettings().SendErrorReports);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void FfmpegArgs_SupportsNv12InputAndHardwareEncodersAndTrim()
    {
        var nvencArgs = FfmpegArgs.BuildLivePipeArgs(
            @"\\.\pipe\v", @"\\.\pipe\a", 1920, 1080, 60,
            VideoFormat.Mp4, VideoQuality.High, "h264_nvenc", "nv.mp4", inputPixFmt: "nv12");
        Assert.Equal(2, nvencArgs.Count(a => a == "nv12"));
        Assert.Contains("h264_nvenc", nvencArgs);

        var qsvArgs = FfmpegArgs.BuildLivePipeArgs(
            @"\\.\pipe\v", null, 1280, 720, 60,
            VideoFormat.Mp4, VideoQuality.Standard, "h264_qsv", "qsv.mp4", inputPixFmt: "nv12");
        Assert.Contains("h264_qsv", qsvArgs);
        Assert.Equal(2, qsvArgs.Count(a => a == "nv12"));

        var amfArgs = FfmpegArgs.BuildLivePipeArgs(
            @"\\.\pipe\v", null, 1280, 720, 60,
            VideoFormat.Mp4, VideoQuality.High, "h264_amf", "amf.mp4", inputPixFmt: "nv12");
        Assert.Contains("h264_amf", amfArgs);
        Assert.Contains("speed", amfArgs);
        Assert.Equal(2, amfArgs.Count(a => a == "nv12"));

        var trimArgs = FfmpegArgs.BuildTrimCopyArgs("in.mp4", "out.mp4", 1.25, 4.5, VideoFormat.Mp4);
        Assert.Contains("-c", trimArgs);
        Assert.Contains("copy", trimArgs);
        Assert.Contains("1.25", trimArgs);
        Assert.Contains("4.5", trimArgs);
        Assert.Contains("+faststart", trimArgs);
    }

    [Fact]
    public void KeystrokeFormatter_ShowsChordsAndSpecialKeysButHidesPlainTyping()
    {
        Assert.Equal("Ctrl + C", KeystrokeFormatter.Format('C', ctrl: true, alt: false, shift: false, win: false));
        Assert.Equal("Alt + Tab", KeystrokeFormatter.Format(0x09, ctrl: false, alt: true, shift: false, win: false));
        Assert.Equal("Ctrl + Shift + S", KeystrokeFormatter.Format('S', ctrl: true, alt: false, shift: true, win: false));
        Assert.Equal("F5", KeystrokeFormatter.Format(0x74, ctrl: false, alt: false, shift: false, win: false));
        Assert.Equal("Enter", KeystrokeFormatter.Format(0x0D, ctrl: false, alt: false, shift: false, win: false));
        Assert.Equal("Win + D", KeystrokeFormatter.Format('D', ctrl: false, alt: false, shift: false, win: true));

        // Privacy checks: bare typing & lone modifiers ignored
        Assert.Null(KeystrokeFormatter.Format('A', ctrl: false, alt: false, shift: false, win: false));
        Assert.Null(KeystrokeFormatter.Format('A', ctrl: false, alt: false, shift: true, win: false));
        Assert.Null(KeystrokeFormatter.Format('5', ctrl: false, alt: false, shift: false, win: false));
        Assert.Null(KeystrokeFormatter.Format(0x11, ctrl: true, alt: false, shift: false, win: false));
    }

    [Fact]
    public void NoiseGateSampleProvider_AttenuatesSilenceAndPassesLoudSignal()
    {
        var fmt = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
        var quiet = new float[9600];
        Array.Fill(quiet, 0.002f); // below threshold
        var gateQuiet = new NoiseGateSampleProvider(new ConstantSampleProvider(fmt, quiet));
        var quietOut = new float[quiet.Length];
        gateQuiet.Read(quietOut, 0, quietOut.Length);
        Assert.True(Math.Abs(quietOut[^1]) < 0.0002f);

        var loud = new float[9600];
        for (int i = 0; i < loud.Length; i++) loud[i] = 0.25f * MathF.Sin(i * 0.1f);
        var gateLoud = new NoiseGateSampleProvider(new ConstantSampleProvider(fmt, loud));
        var loudOut = new float[loud.Length];
        gateLoud.Read(loudOut, 0, loudOut.Length);
        float maxPeak = loudOut.Skip(4800).Max(Math.Abs);
        Assert.True(maxPeak > 0.23f);
    }

    [Fact]
    public void CursorAndClickOverlay_BlendRgbIntoNv12_IsBoundsSafeAtCorners()
    {
        const int w = 16, h = 16;
        var nv12 = new byte[w * h * 3 / 2];
        Array.Fill(nv12, (byte)16); // black Y
        for (int i = w * h; i < nv12.Length; i++) nv12[i] = 128; // neutral UV

        // Valid corners
        CursorAndClickOverlay.BlendRgbIntoNv12(nv12, w, h, 0, 0, 255, 255, 255, 255);
        CursorAndClickOverlay.BlendRgbIntoNv12(nv12, w, h, w - 1, h - 1, 75, 139, 245, 180);
        // Out-of-bounds must be ignored safely without throwing
        CursorAndClickOverlay.BlendRgbIntoNv12(nv12, w, h, -1, 0, 255, 0, 0, 255);
        CursorAndClickOverlay.BlendRgbIntoNv12(nv12, w, h, w, h, 255, 0, 0, 255);

        Assert.True(nv12[0] > 200);
        Assert.True(nv12[(h - 1) * w + (w - 1)] > 50);
    }

    [Fact]
    public void DxgiCpuBgraToNv12_ProducesValidBt709Planes()
    {
        const int w = 4, h = 4;
        var bgra = new byte[w * h * 4];
        var nv12 = new byte[w * h * 3 / 2];

        // Fill top-left 2x2 with white, top-right 2x2 with black, bottom-left 2x2 with red, bottom-right 2x2 with blue
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 4;
                if (y < 2 && x < 2) { bgra[i] = 255; bgra[i + 1] = 255; bgra[i + 2] = 255; bgra[i + 3] = 255; }
                else if (y < 2 && x >= 2) { bgra[i + 3] = 255; }
                else if (y >= 2 && x < 2) { bgra[i + 2] = 255; bgra[i + 3] = 255; }
                else { bgra[i] = 255; bgra[i + 3] = 255; }
            }
        }

        DxgiScreenCapturer.ConvertBgraToNv12Cpu(bgra, nv12, w, h);

        Assert.Equal(235, nv12[0]);                // White Y
        Assert.Equal(16, nv12[2]);                 // Black Y
        Assert.Equal(128, nv12[w * h]);            // White U
        Assert.Equal(128, nv12[w * h + 1]);        // White V
        Assert.True(nv12[w * h + w + 1] > 200);    // Red V high
        Assert.True(nv12[w * h + w + 2] > 200);    // Blue U high
    }

    [Fact]
    public void RegionMath_ToBorderBounds_HandlesHiDpiThickness()
    {
        var r = new RegionRect { MonitorLeft = 100, MonitorTop = 200, X = 50, Y = 60, Width = 800, Height = 600 };
        var b3 = RegionMath.ToBorderBounds(r, 3);
        Assert.Equal((147, 257, 806, 606), b3);
        var b5 = RegionMath.ToBorderBounds(r, 5);
        Assert.Equal((145, 255, 810, 610), b5);
        var b6 = RegionMath.ToBorderBounds(r, 6);
        Assert.Equal((144, 254, 812, 612), b6);
    }

    [Fact]
    public void NoiseGate_DefaultThresholds_PassSoftSpeechAndAttenuateHum()
    {
        var fmt = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
        var hum = new float[9600];
        Array.Fill(hum, 0.002f); // ~ -54 dBFS
        var gateHum = new NoiseGateSampleProvider(new ConstantSampleProvider(fmt, hum));
        var humOut = new float[hum.Length];
        gateHum.Read(humOut, 0, humOut.Length);
        Assert.True(Math.Abs(humOut[^1]) < 0.0002f);

        var softVoice = new float[9600];
        for (int i = 0; i < softVoice.Length; i++) softVoice[i] = 0.016f * MathF.Sin(i * 0.1f); // RMS ~0.0113 (~-39 dBFS)
        var gateVoice = new NoiseGateSampleProvider(new ConstantSampleProvider(fmt, softVoice));
        var voiceOut = new float[softVoice.Length];
        gateVoice.Read(voiceOut, 0, voiceOut.Length);
        Assert.True(voiceOut.Skip(4800).Max(Math.Abs) > 0.014f);
    }

    [Fact]
    public void FfmpegArgs_BuildHardwareProbeArgs_UsesRealEncoderFlagsAndNv12()
    {
        var nvenc = FfmpegArgs.BuildHardwareProbeArgs("h264_nvenc");
        Assert.Contains("h264_nvenc", nvenc);
        Assert.Contains("nv12", nvenc);
        Assert.Contains("p4", nvenc);

        var qsv = FfmpegArgs.BuildHardwareProbeArgs("h264_qsv");
        Assert.Contains("h264_qsv", qsv);
        Assert.Contains("nv12", qsv);

        var amf = FfmpegArgs.BuildHardwareProbeArgs("h264_amf");
        Assert.Contains("h264_amf", amf);
        Assert.Contains("nv12", amf);
        Assert.Contains("speed", amf);
    }

    [Fact]
    public void DxgiClampCopyBox_ClampsSafelyWhenResolutionShrinks()
    {
        // Normal crop fits inside texture
        Assert.Equal((100, 50, 800, 600), DxgiScreenCapturer.ClampCopyBox(100, 50, 800, 600, 1920, 1080));
        // Resolution shrunk below crop size
        Assert.Equal((100, 50, 1180, 670), DxgiScreenCapturer.ClampCopyBox(100, 50, 1920, 1080, 1280, 720));
        // Origin past right/bottom edge clamps safely
        Assert.Equal((1023, 767, 1, 1), DxgiScreenCapturer.ClampCopyBox(1500, 900, 400, 300, 1024, 768));
    }

    [Fact]
    public void FfmpegArgs_BuildTrimReencodeArgs_SupportsMp4AndWebm()
    {
        var mp4 = FfmpegArgs.BuildTrimReencodeArgs("in.mp4", "out.mp4", 0.5, 2.75, VideoFormat.Mp4);
        Assert.Contains("libx264", mp4);
        Assert.Contains("yuv420p", mp4);
        Assert.Contains("+faststart", mp4);
        Assert.Contains("0.5", mp4);
        Assert.Contains("2.75", mp4);

        var webm = FfmpegArgs.BuildTrimReencodeArgs("in.webm", "out.webm", 1.0, 3.0, VideoFormat.Webm);
        Assert.Contains("libvpx", webm);
        Assert.Contains("libopus", webm);
    }

    [Fact]
    public void FfmpegPipeEncoder_SelectEncoder_CompletesCleanlyWithoutDeadlock()
    {
        try
        {
            string ff = FfmpegPipeEncoder.ResolveFfmpegPath();
            string enc = FfmpegPipeEncoder.SelectEncoder(ff, VideoFormat.Mp4, EncoderMode.HardwareAuto);
            Assert.Contains(enc, new[] { "h264_nvenc", "h264_qsv", "h264_amf", "libx264" });
        }
        catch (FileNotFoundException)
        {
            // Skip in environments without bundled ffmpeg.exe
        }
    }

    private sealed class ConstantSampleProvider(WaveFormat format, float[] data) : ISampleProvider
    {
        private int _pos;
        public WaveFormat WaveFormat { get; } = format;

        public int Read(float[] buffer, int offset, int count)
        {
            int avail = Math.Min(count, data.Length - _pos);
            if (avail <= 0) return 0;
            Array.Copy(data, _pos, buffer, offset, avail);
            _pos += avail;
            return avail;
        }
    }
}
