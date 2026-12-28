using System.Globalization;
using EkranStudio.Core.Models;

namespace EkranStudio.Core.Utils;

public static class FormatUtils
{
    private static readonly char[] ForbiddenChars = Path.GetInvalidFileNameChars();

    public static string BuildRecordingFileName(DateTime timestamp, VideoFormat format)
    {
        string ext = format == VideoFormat.Webm ? "webm" : "mp4";
        return $"Запись_{timestamp:yyyy-MM-dd_HH-mm-ss}.{ext}";
    }

    public static string FormatDuration(double seconds)
    {
        int total = Math.Max(0, (int)Math.Floor(seconds));
        int h = total / 3600;
        int m = (total % 3600) / 60;
        int s = total % 60;
        return h > 0 ? $"{h:00}:{m:00}:{s:00}" : $"{m:00}:{s:00}";
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes <= 0) return "0 Б";
        string[] units = ["Б", "КБ", "МБ", "ГБ"];
        double value = bytes;
        int idx = 0;
        while (value >= 1024 && idx < units.Length - 1)
        {
            value /= 1024;
            idx++;
        }
        return value >= 100 || idx == 0
            ? $"{Math.Round(value)} {units[idx]}"
            : $"{value.ToString("0.0", CultureInfo.InvariantCulture)} {units[idx]}";
    }

    public static string SanitizeBaseFileName(string name)
    {
        var chars = name.Select(ch => ForbiddenChars.Contains(ch) ? '_' : ch).ToArray();
        return new string(chars).Trim().TrimEnd('.');
    }

    public static string NormalizeThemeId(string? themeId)
    {
        if (string.IsNullOrWhiteSpace(themeId)) return "tokyo-night";
        return themeId.Trim().ToLowerInvariant() switch
        {
            "tokyo-night" or "obsidian" or "graphite" => "tokyo-night",
            "catppuccin" or "nord" or "amber" => "catppuccin",
            "gruvbox" or "everforest" or "aurora" => "gruvbox",
            "one-light" or "paper" or "light" => "one-light",
            _ => "tokyo-night",
        };
    }

    public static int NormalizeFps(int fps) => fps switch
    {
        <= 24 => 24,
        <= 30 => 30,
        _ => 60,
    };

    public static int NormalizeCountdown(int sec) => sec switch
    {
        0 => 0,
        5 => 5,
        _ => 3,
    };

    public static (int VideoKbps, int AudioKbps, int Crf, string Label, string Hint) GetQualityPreset(VideoQuality quality) =>
        quality switch
        {
            VideoQuality.Standard => (4000, 128, 24, "Стандартное", "CRF 24 · компактный файл"),
            VideoQuality.Max => (14000, 192, 17, "Максимальное", "CRF 17 · чёткий текст"),
            _ => (8000, 192, 20, "Высокое", "CRF 20 · оптимальный баланс"),
        };
}
