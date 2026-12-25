using System.Windows;
using System.Windows.Media;
using EkranStudio.Core.Models;

namespace EkranStudio.App.Themes;

public static class ThemeManager
{
    public static ThemeDefinition Current { get; private set; } = ThemeDefinition.All[0];

    public static void Apply(string? themeId)
    {
        var theme = ThemeDefinition.GetById(themeId);
        Current = theme;

        var res = Application.Current.Resources;
        SetBrush(res, "BgBrush", theme.Bg);
        SetBrush(res, "BgElevatedBrush", theme.BgElevated);
        SetBrush(res, "SurfaceBrush", theme.Surface);
        SetBrush(res, "SurfaceHoverBrush", theme.SurfaceHover);
        SetBrush(res, "SurfaceActiveBrush", theme.SurfaceActive);
        SetBrush(res, "BorderBrush", theme.Border);
        SetBrush(res, "BorderStrongBrush", theme.BorderStrong);
        SetBrush(res, "TextBrush", theme.Text);
        SetBrush(res, "TextMutedBrush", theme.TextMuted);
        SetBrush(res, "TextSubtleBrush", theme.TextSubtle);
        SetBrush(res, "AccentBrush", theme.Accent);
        SetBrush(res, "AccentHoverBrush", theme.AccentHover);
        SetBrush(res, "AccentSoftBrush", theme.AccentSoft);
        SetBrush(res, "AccentTextBrush", theme.AccentText);
        SetBrush(res, "AccentFgBrush", theme.AccentFg);
        SetBrush(res, "RecBrush", theme.Rec);
        SetBrush(res, "RecHoverBrush", theme.RecHover);
        SetBrush(res, "RecSoftBrush", theme.RecSoft);
        SetBrush(res, "OkBrush", theme.Ok);
        SetBrush(res, "WarnBrush", theme.Warn);
        SetBrush(res, "OverlayBgBrush", theme.OverlayBg);
        SetBrush(res, "OverlayBorderBrush", theme.OverlayBorder);
        SetBrush(res, "OverlayTextBrush", theme.OverlayText);

        // Sync raw Color values too (for animations / strokes)
        res["RecColor"] = ParseColor(theme.Rec);
        res["WarnColor"] = ParseColor(theme.Warn);
        res["AccentColor"] = ParseColor(theme.Accent);
    }

    private static void SetBrush(ResourceDictionary res, string key, string hex)
    {
        var brush = new SolidColorBrush(ParseColor(hex));
        brush.Freeze();
        res[key] = brush;
    }

    public static Color ParseColor(string hex) => (Color)ColorConverter.ConvertFromString(hex);
}
