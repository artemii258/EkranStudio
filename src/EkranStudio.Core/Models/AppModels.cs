using System.Text.Json.Serialization;

namespace EkranStudio.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CaptureMode
{
    Screen,
    Region,
    Window,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum VideoFormat
{
    Mp4,
    Webm,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum VideoQuality
{
    Standard,
    High,
    Max,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CaptureBackend
{
    Auto,
    Dxgi,
    Gdi,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum EncoderMode
{
    Universal,
    HardwareAuto,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RecordingStatus
{
    Idle,
    Countdown,
    Recording,
    Paused,
    Processing,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum HotkeyAction
{
    ToggleRecording,
    TogglePause,
    SelectRegion,
    ToggleMic,
}

public sealed class RegionRect
{
    /// <summary>Physical pixel X relative to the owning monitor origin.</summary>
    public int X { get; set; }

    /// <summary>Physical pixel Y relative to the owning monitor origin.</summary>
    public int Y { get; set; }

    /// <summary>Physical pixel width.</summary>
    public int Width { get; set; }

    /// <summary>Physical pixel height.</summary>
    public int Height { get; set; }

    /// <summary>Windows monitor device name (e.g. \\.\DISPLAY1).</summary>
    public string MonitorId { get; set; } = string.Empty;

    /// <summary>Monitor virtual screen left (physical px).</summary>
    public int MonitorLeft { get; set; }

    /// <summary>Monitor virtual screen top (physical px).</summary>
    public int MonitorTop { get; set; }

    /// <summary>Monitor physical width.</summary>
    public int MonitorWidth { get; set; }

    /// <summary>Monitor physical height.</summary>
    public int MonitorHeight { get; set; }

    /// <summary>Monitor DPI scale factor (e.g. 1.0, 1.25, 1.5).</summary>
    public double ScaleFactor { get; set; } = 1.0;

    public RegionRect Clone() => (RegionRect)MemberwiseClone();
}

public sealed class HotkeyConfig
{
    public string ToggleRecording { get; set; } = "Ctrl+Shift+R";
    public string TogglePause { get; set; } = "Ctrl+Shift+P";
    public string SelectRegion { get; set; } = "Ctrl+Shift+A";
    public string ToggleMic { get; set; } = "Ctrl+Shift+M";

    public string Get(HotkeyAction action) => action switch
    {
        HotkeyAction.ToggleRecording => ToggleRecording,
        HotkeyAction.TogglePause => TogglePause,
        HotkeyAction.SelectRegion => SelectRegion,
        HotkeyAction.ToggleMic => ToggleMic,
        _ => string.Empty,
    };

    public void Set(HotkeyAction action, string value)
    {
        switch (action)
        {
            case HotkeyAction.ToggleRecording: ToggleRecording = value; break;
            case HotkeyAction.TogglePause: TogglePause = value; break;
            case HotkeyAction.SelectRegion: SelectRegion = value; break;
            case HotkeyAction.ToggleMic: ToggleMic = value; break;
        }
    }

    public HotkeyConfig Clone() => (HotkeyConfig)MemberwiseClone();

    public static HotkeyConfig CreateDefault() => new();
}

public sealed class AppSettings
{
    public string OutputDir { get; set; } = string.Empty;
    public CaptureMode Mode { get; set; } = CaptureMode.Screen;
    public string SelectedMonitorId { get; set; } = string.Empty;
    public long SelectedWindowHandle { get; set; }
    public RegionRect? LastRegion { get; set; }
    public bool RecordSystemAudio { get; set; } = true;
    public bool RecordMic { get; set; }
    public string MicDeviceId { get; set; } = "default";
    public int Fps { get; set; } = 60;
    public VideoQuality Quality { get; set; } = VideoQuality.High;
    public VideoFormat Format { get; set; } = VideoFormat.Mp4;
    public CaptureBackend CaptureBackend { get; set; } = CaptureBackend.Auto;
    public EncoderMode EncoderMode { get; set; } = EncoderMode.HardwareAuto;
    public int CountdownSeconds { get; set; } = 3;
    public string Theme { get; set; } = "tokyo-night";
    public bool PlaySoundCue { get; set; } = true;
    public bool HideMainWindowOnRecord { get; set; } = true;
    public bool ShowFloatingBar { get; set; } = true;
    public bool HideFloatingBarFromCapture { get; set; } = true;
    public bool ShowRegionBorder { get; set; } = true;
    public bool MinimizeToTrayOnClose { get; set; } = true;
    public bool OpenFolderAfterSave { get; set; }
    public bool AutoCopyToClipboard { get; set; } = true;
    public bool ShowPostRecordToast { get; set; } = true;
    public bool HighlightClicks { get; set; }
    public bool ShowKeystrokeHud { get; set; }
    public bool MicNoiseGate { get; set; } = true;
    public bool AutoCheckUpdates { get; set; } = true;
    public bool AutoInstallUpdates { get; set; } = true;
    public bool SendErrorReports { get; set; } = true;
    public string LastNotifiedUpdateVersion { get; set; } = string.Empty;
    public DateTime? LastUpdateToastUtc { get; set; }
    public DateTime? UpdateSnoozeUntilUtc { get; set; }
    public int UpdateRemindCount { get; set; }
    public HotkeyConfig Hotkeys { get; set; } = HotkeyConfig.CreateDefault();

    public AppSettings Clone() => new()
    {
        OutputDir = OutputDir,
        Mode = Mode,
        SelectedMonitorId = SelectedMonitorId,
        SelectedWindowHandle = SelectedWindowHandle,
        LastRegion = LastRegion?.Clone(),
        RecordSystemAudio = RecordSystemAudio,
        RecordMic = RecordMic,
        MicDeviceId = MicDeviceId,
        Fps = Fps,
        Quality = Quality,
        Format = Format,
        CaptureBackend = CaptureBackend,
        EncoderMode = EncoderMode,
        CountdownSeconds = CountdownSeconds,
        Theme = Theme,
        PlaySoundCue = PlaySoundCue,
        HideMainWindowOnRecord = HideMainWindowOnRecord,
        ShowFloatingBar = ShowFloatingBar,
        HideFloatingBarFromCapture = HideFloatingBarFromCapture,
        ShowRegionBorder = ShowRegionBorder,
        MinimizeToTrayOnClose = MinimizeToTrayOnClose,
        OpenFolderAfterSave = OpenFolderAfterSave,
        AutoCopyToClipboard = AutoCopyToClipboard,
        ShowPostRecordToast = ShowPostRecordToast,
        HighlightClicks = HighlightClicks,
        ShowKeystrokeHud = ShowKeystrokeHud,
        MicNoiseGate = MicNoiseGate,
        AutoCheckUpdates = AutoCheckUpdates,
        AutoInstallUpdates = AutoInstallUpdates,
        SendErrorReports = SendErrorReports,
        LastNotifiedUpdateVersion = LastNotifiedUpdateVersion,
        LastUpdateToastUtc = LastUpdateToastUtc,
        UpdateSnoozeUntilUtc = UpdateSnoozeUntilUtc,
        UpdateRemindCount = UpdateRemindCount,
        Hotkeys = Hotkeys?.Clone() ?? HotkeyConfig.CreateDefault(),
    };
}

public sealed class RecordingItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string FileName { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public string? ThumbnailPath { get; set; }
    public VideoFormat Format { get; set; } = VideoFormat.Mp4;
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public double DurationSec { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public long SizeBytes { get; set; }
    public CaptureMode Mode { get; set; } = CaptureMode.Screen;
    public string CaptureBackendUsed { get; set; } = string.Empty;
}

public sealed class MonitorInfoItem
{
    public string DeviceName { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public int Left { get; set; }
    public int Top { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public double ScaleFactor { get; set; } = 1.0;
    public bool IsPrimary { get; set; }
}

public sealed class WindowInfoItem
{
    public long Handle { get; set; }
    public string Title { get; set; } = string.Empty;
    public string ProcessName { get; set; } = string.Empty;
    public int Width { get; set; }
    public int Height { get; set; }
    public byte[]? IconPng { get; set; }
}

public sealed class AudioDeviceItem
{
    public string Id { get; set; } = "default";
    public string Name { get; set; } = "Микрофон по умолчанию";
}

public sealed class RecordingStateSnapshot
{
    public RecordingStatus Status { get; init; } = RecordingStatus.Idle;
    public double ElapsedSec { get; init; }
    public int CountdownValue { get; init; }
    public bool MicMuted { get; init; }
    public bool HasMic { get; init; }
    public bool HasSystemAudio { get; init; }
    public CaptureMode Mode { get; init; } = CaptureMode.Screen;
    public string ActiveBackend { get; init; } = string.Empty;
    public string ActiveEncoder { get; init; } = string.Empty;
    public string? Error { get; init; }
    public string? Warning { get; init; }
}

public sealed record ThemeDefinition(
    string Id,
    string Name,
    string Description,
    bool IsLight,
    string Bg,
    string BgElevated,
    string Surface,
    string SurfaceHover,
    string SurfaceActive,
    string Border,
    string BorderStrong,
    string Text,
    string TextMuted,
    string TextSubtle,
    string Accent,
    string AccentHover,
    string AccentSoft,
    string AccentText,
    string AccentFg,
    string Rec,
    string RecHover,
    string RecSoft,
    string Ok,
    string Warn,
    string OverlayBg,
    string OverlayBorder,
    string OverlayText
)
{
    public static readonly IReadOnlyList<ThemeDefinition> All =
    [
        new(
            Id: "tokyo-night",
            Name: "Tokyo Night",
            Description: "Глубокий ночной синий",
            IsLight: false,
            Bg: "#1A1B26",
            BgElevated: "#16161E",
            Surface: "#24283B",
            SurfaceHover: "#292E42",
            SurfaceActive: "#343B58",
            Border: "#292E42",
            BorderStrong: "#414868",
            Text: "#C0CAF5",
            TextMuted: "#9AA5CE",
            TextSubtle: "#565F89",
            Accent: "#7AA2F7",
            AccentHover: "#648FE8",
            AccentSoft: "#283457",
            AccentText: "#9ABDF5",
            AccentFg: "#15161E",
            Rec: "#F7768E",
            RecHover: "#E0637B",
            RecSoft: "#3E232D",
            Ok: "#9ECE6A",
            Warn: "#E0AF68",
            OverlayBg: "#F216161E",
            OverlayBorder: "#414868",
            OverlayText: "#C0CAF5"
        ),
        new(
            Id: "catppuccin",
            Name: "Catppuccin",
            Description: "Мягкий пастельный Mocha",
            IsLight: false,
            Bg: "#1E1E2E",
            BgElevated: "#181825",
            Surface: "#313244",
            SurfaceHover: "#3B3D52",
            SurfaceActive: "#45475A",
            Border: "#313244",
            BorderStrong: "#585B70",
            Text: "#CDD6F4",
            TextMuted: "#A6ADC8",
            TextSubtle: "#6C7086",
            Accent: "#89B4FA",
            AccentHover: "#74A4F5",
            AccentSoft: "#2A324B",
            AccentText: "#B4BEFE",
            AccentFg: "#11111B",
            Rec: "#F38BA8",
            RecHover: "#E07595",
            RecSoft: "#3F2633",
            Ok: "#A6E3A1",
            Warn: "#F9E2AF",
            OverlayBg: "#F2181825",
            OverlayBorder: "#45475A",
            OverlayText: "#CDD6F4"
        ),
        new(
            Id: "gruvbox",
            Name: "Gruvbox Material",
            Description: "Тёплая древесная палитра",
            IsLight: false,
            Bg: "#1D2021",
            BgElevated: "#282828",
            Surface: "#32302F",
            SurfaceHover: "#3C3836",
            SurfaceActive: "#504945",
            Border: "#3C3836",
            BorderStrong: "#665C54",
            Text: "#D4BE98",
            TextMuted: "#A89984",
            TextSubtle: "#7C6F64",
            Accent: "#D8A657",
            AccentHover: "#C99646",
            AccentSoft: "#3E3426",
            AccentText: "#E7C27D",
            AccentFg: "#1D2021",
            Rec: "#EA6962",
            RecHover: "#D85852",
            RecSoft: "#422726",
            Ok: "#A9B665",
            Warn: "#E78A4E",
            OverlayBg: "#F2242424",
            OverlayBorder: "#504945",
            OverlayText: "#D4BE98"
        ),
        new(
            Id: "one-light",
            Name: "One Light",
            Description: "Чистый светлый интерфейс",
            IsLight: true,
            Bg: "#FAFAFA",
            BgElevated: "#F0F0F1",
            Surface: "#FFFFFF",
            SurfaceHover: "#EAEAEB",
            SurfaceActive: "#E3EAF8",
            Border: "#DBDBDC",
            BorderStrong: "#B8B9BC",
            Text: "#383A42",
            TextMuted: "#696C77",
            TextSubtle: "#A0A1A7",
            Accent: "#4078F2",
            AccentHover: "#3064DB",
            AccentSoft: "#E6EEFD",
            AccentText: "#2D5EC9",
            AccentFg: "#FFFFFF",
            Rec: "#E45649",
            RecHover: "#CE4538",
            RecSoft: "#FCECEB",
            Ok: "#50A14F",
            Warn: "#C18401",
            OverlayBg: "#F5FFFFFF",
            OverlayBorder: "#CECFD1",
            OverlayText: "#383A42"
        ),
    ];

    public static ThemeDefinition GetById(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return All[0];
        return All.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase)) ?? All[0];
    }
}
