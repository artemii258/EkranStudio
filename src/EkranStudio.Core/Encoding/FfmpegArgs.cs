using System.Globalization;
using System.Text.RegularExpressions;
using EkranStudio.Core.Models;
using EkranStudio.Core.Utils;

namespace EkranStudio.Core.Encoding;

public static partial class FfmpegArgs
{
    public static List<string> BuildLivePipeArgs(
        string videoPipePath,
        string? audioPipePath,
        int width,
        int height,
        int fps,
        VideoFormat format,
        VideoQuality quality,
        string encoderName,
        string outputPath,
        string inputPixFmt = "bgra")
    {
        int evenW = RegionMath.MakeEven(width);
        int evenH = RegionMath.MakeEven(height);
        int safeFps = FormatUtils.NormalizeFps(fps);
        var preset = FormatUtils.GetQualityPreset(quality);

        var args = new List<string>
        {
            "-y",
            "-hide_banner",
            "-thread_queue_size", "64",
            "-f", "rawvideo",
            "-pix_fmt", string.IsNullOrWhiteSpace(inputPixFmt) ? "bgra" : inputPixFmt,
            "-video_size", $"{evenW}x{evenH}",
            "-framerate", safeFps.ToString(CultureInfo.InvariantCulture),
            "-i", videoPipePath,
        };

        if (!string.IsNullOrEmpty(audioPipePath))
        {
            args.AddRange([
                "-analyzeduration", "0",
                "-probesize", "32",
                "-thread_queue_size", "512",
                "-f", "s16le",
                "-ar", "48000",
                "-ac", "2",
                "-i", audioPipePath,
                "-map", "0:v:0",
                "-map", "1:a:0",
            ]);
        }
        else
        {
            args.AddRange(["-map", "0:v:0"]);
        }

        if (format == VideoFormat.Mp4)
        {
            AppendMp4VideoArgs(args, encoderName, preset.Crf, preset.VideoKbps, safeFps);
            if (!string.IsNullOrEmpty(audioPipePath))
            {
                args.AddRange(["-c:a", "aac", "-b:a", $"{preset.AudioKbps}k", "-ac", "2", "-ar", "48000"]);
            }
            else
            {
                args.Add("-an");
            }
            args.AddRange(["-movflags", "+faststart", outputPath]);
        }
        else
        {
            args.AddRange([
                "-c:v", "libvpx",
                "-deadline", "realtime",
                "-cpu-used", "5",
                "-crf", preset.Crf.ToString(CultureInfo.InvariantCulture),
                "-b:v", $"{preset.VideoKbps}k",
                "-pix_fmt", "yuv420p",
            ]);
            if (!string.IsNullOrEmpty(audioPipePath))
            {
                args.AddRange(["-c:a", "libopus", "-b:a", "128k"]);
            }
            else
            {
                args.Add("-an");
            }
            args.Add(outputPath);
        }

        return args;
    }

    public static List<string> BuildHardwareProbeArgs(string encoderName)
    {
        var args = new List<string>
        {
            "-hide_banner", "-loglevel", "error",
            "-f", "lavfi", "-i", "color=black:s=256x256:r=60:d=0.1",
        };
        var preset = FormatUtils.GetQualityPreset(VideoQuality.High);
        AppendMp4VideoArgs(args, encoderName, preset.Crf, preset.VideoKbps, 60);
        args.AddRange(["-frames:v", "2", "-f", "null", "-"]);
        return args;
    }

    internal static void AppendMp4VideoArgs(List<string> args, string encoderName, int crf, int videoKbps, int fps)
    {
        int gop = fps;
        switch (encoderName)
        {
            case "h264_nvenc":
                args.AddRange([
                    "-c:v", "h264_nvenc",
                    "-preset", "p4",
                    "-rc", "vbr",
                    "-cq", crf.ToString(CultureInfo.InvariantCulture),
                    "-b:v", $"{videoKbps}k",
                    "-g", gop.ToString(CultureInfo.InvariantCulture),
                    "-pix_fmt", "nv12",
                ]);
                break;
            case "h264_qsv":
                args.AddRange([
                    "-c:v", "h264_qsv",
                    "-preset", "veryfast",
                    "-global_quality", crf.ToString(CultureInfo.InvariantCulture),
                    "-g", gop.ToString(CultureInfo.InvariantCulture),
                    "-pix_fmt", "nv12",
                ]);
                break;
            case "h264_amf":
                args.AddRange([
                    "-c:v", "h264_amf",
                    "-quality", "speed",
                    "-rc", "cqp",
                    "-qp_i", crf.ToString(CultureInfo.InvariantCulture),
                    "-qp_p", crf.ToString(CultureInfo.InvariantCulture),
                    "-g", gop.ToString(CultureInfo.InvariantCulture),
                    "-pix_fmt", "nv12",
                ]);
                break;
            default:
                string preset = fps >= 60 ? "ultrafast" : "superfast";
                int swGop = fps * 2;
                args.AddRange([
                    "-c:v", "libx264",
                    "-preset", preset,
                    "-bf", "0",
                    "-g", swGop.ToString(CultureInfo.InvariantCulture),
                    "-crf", crf.ToString(CultureInfo.InvariantCulture),
                    "-pix_fmt", "yuv420p",
                ]);
                break;
        }
    }

    public static List<string> BuildTrimCopyArgs(string inputPath, string outputPath, double startSec, double endSec, VideoFormat format)
    {
        var args = new List<string>
        {
            "-y",
            "-hide_banner",
            "-ss", Math.Max(0, startSec).ToString("0.###", CultureInfo.InvariantCulture),
            "-to", Math.Max(0.1, endSec).ToString("0.###", CultureInfo.InvariantCulture),
            "-i", inputPath,
            "-c", "copy",
            "-avoid_negative_ts", "make_zero",
        };
        if (format == VideoFormat.Mp4)
        {
            args.AddRange(["-movflags", "+faststart"]);
        }
        args.Add(outputPath);
        return args;
    }

    public static List<string> BuildTrimReencodeArgs(string inputPath, string outputPath, double startSec, double endSec, VideoFormat format)
    {
        var args = new List<string>
        {
            "-y",
            "-hide_banner",
            "-ss", Math.Max(0, startSec).ToString("0.###", CultureInfo.InvariantCulture),
            "-to", Math.Max(0.1, endSec).ToString("0.###", CultureInfo.InvariantCulture),
            "-i", inputPath,
        };
        if (format == VideoFormat.Mp4)
        {
            args.AddRange([
                "-c:v", "libx264",
                "-preset", "veryfast",
                "-crf", "20",
                "-pix_fmt", "yuv420p",
                "-c:a", "aac",
                "-b:a", "192k",
                "-movflags", "+faststart",
            ]);
        }
        else
        {
            args.AddRange([
                "-c:v", "libvpx",
                "-deadline", "realtime",
                "-cpu-used", "5",
                "-crf", "20",
                "-b:v", "4000k",
                "-c:a", "libopus",
                "-b:a", "128k",
            ]);
        }
        args.Add(outputPath);
        return args;
    }

    public static List<string> BuildThumbnailArgs(string inputPath, string outputPath, double seekSec) =>
    [
        "-y",
        "-hide_banner",
        "-ss", Math.Max(0, seekSec).ToString("0.###", CultureInfo.InvariantCulture),
        "-i", inputPath,
        "-vframes", "1",
        "-vf", "scale='min(480,iw)':-1",
        "-q:v", "4",
        outputPath,
    ];

    public static (double DurationSec, int Width, int Height) ParseProbeOutput(string stderr)
    {
        double duration = 0;
        int width = 0, height = 0;

        var durMatch = DurationRegex().Match(stderr);
        if (durMatch.Success)
        {
            duration = double.Parse(durMatch.Groups[1].Value, CultureInfo.InvariantCulture) * 3600 +
                       double.Parse(durMatch.Groups[2].Value, CultureInfo.InvariantCulture) * 60 +
                       double.Parse(durMatch.Groups[3].Value, CultureInfo.InvariantCulture);
            duration = Math.Round(duration, 1, MidpointRounding.AwayFromZero);
        }

        var vidMatch = VideoSizeRegex().Match(stderr);
        if (vidMatch.Success)
        {
            width = int.Parse(vidMatch.Groups[1].Value, CultureInfo.InvariantCulture);
            height = int.Parse(vidMatch.Groups[2].Value, CultureInfo.InvariantCulture);
        }

        return (duration, width, height);
    }

    [GeneratedRegex(@"Duration:\s*(\d{2}):(\d{2}):(\d{2}(?:\.\d+)?)")]
    private static partial Regex DurationRegex();

    [GeneratedRegex(@"Video:[^\n]*?\b(\d{2,5})x(\d{2,5})\b")]
    private static partial Regex VideoSizeRegex();
}
