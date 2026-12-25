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
    public string Theme { get; set; } = "graphite";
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
    public string LastNotifiedUpdateVersion { get; set; } = string.Empty;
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
        LastNotifiedUpdateVersion = LastNotifiedUpdateVersion,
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

public sealed class DiagnosticsInfo
{
    public string AppVersion { get; init; } = "1.0.0";
    public string OsName { get; init; } = string.Empty;
    public int OsBuild { get; init; }
    public string DotNetVersion { get; init; } = string.Empty;
    public bool SupportsExcludeFromCapture { get; init; }
    public bool FfmpegAvailable { get; init; }
    public string FfmpegPath { get; init; } = string.Empty;
    public string LogPath { get; init; } = string.Empty;
    public string LastCaptureBackend { get; init; } = "—";
    public string LastEncoder { get; init; } = "—";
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
            Id: "graphite",
            Name: "Графит",
            Description: "Нейтральный матовый тёмный",
            IsLight: false,
            Bg: "#151618",
            BgElevated: "#1A1C20",
            Surface: "#202328",
            SurfaceHover: "#282C33",
            SurfaceActive: "#2E333B",
            Border: "#2D3139",
            BorderStrong: "#404652",
            Text: "#E6E8EC",
            TextMuted: "#9BA2AD",
            TextSubtle: "#6E7581",
            Accent: "#4A80C4",
            AccentHover: "#3F71B0",
            AccentSoft: "#263344",
            AccentText: "#8FB8EB",
            AccentFg: "#FFFFFF",
            Rec: "#CE4D45",
            RecHover: "#B8413A",
            RecSoft: "#3A2423",
            Ok: "#5CA37A",
            Warn: "#D19E4C",
            OverlayBg: "#F21C1E22",
            OverlayBorder: "#3A404B",
            OverlayText: "#EEF0F3"
        ),
        new(
            Id: "paper",
            Name: "Бумага",
            Description: "Тёплый светлый фон",
            IsLight: true,
            Bg: "#F4F3EE",
            BgElevated: "#ECEAE3",
            Surface: "#FFFFFF",
            SurfaceHover: "#F2F0EA",
            SurfaceActive: "#E6EEF7",
            Border: "#DDDBD3",
            BorderStrong: "#C3C0B6",
            Text: "#1F2328",
            TextMuted: "#59606A",
            TextSubtle: "#7A818B",
            Accent: "#2E6DA8",
            AccentHover: "#245A8E",
            AccentSoft: "#E6EFF8",
            AccentText: "#235789",
            AccentFg: "#FFFFFF",
            Rec: "#C9443C",
            RecHover: "#B03831",
            RecSoft: "#FBECEB",
            Ok: "#3A835A",
            Warn: "#B57920",
            OverlayBg: "#F5FFFFFF",
            OverlayBorder: "#CFCBC1",
            OverlayText: "#1F2328"
        ),
        new(
            Id: "everforest",
            Name: "Хвойный вечер",
            Description: "Мягкий серо-зелёный (Everforest)",
            IsLight: false,
            Bg: "#232A2E",
            BgElevated: "#283035",
            Surface: "#2D353B",
            SurfaceHover: "#353F45",
            SurfaceActive: "#3B464B",
            Border: "#3A4449",
            BorderStrong: "#4E5B61",
            Text: "#D8CEB7",
            TextMuted: "#9CA89F",
            TextSubtle: "#788378",
            Accent: "#83A571",
            AccentHover: "#729361",
            AccentSoft: "#334136",
            AccentText: "#A7C080",
            AccentFg: "#1B2218",
            Rec: "#D0665F",
            RecHover: "#BA564F",
            RecSoft: "#443030",
            Ok: "#83A571",
            Warn: "#DBBC7F",
            OverlayBg: "#F2272F34",
            OverlayBorder: "#4A565B",
            OverlayText: "#DFD5BF"
        ),
        new(
            Id: "nord",
            Name: "Север",
            Description: "Спокойный сланцевый (Nord)",
            IsLight: false,
            Bg: "#242933",
            BgElevated: "#2A303C",
            Surface: "#2E3440",
            SurfaceHover: "#373F4D",
            SurfaceActive: "#3E4756",
            Border: "#3B4252",
            BorderStrong: "#4E586B",
            Text: "#E2E7F0",
            TextMuted: "#A2ADC0",
            TextSubtle: "#7A8698",
            Accent: "#74A8BC",
            AccentHover: "#6195A9",
            AccentSoft: "#2E3E4B",
            AccentText: "#97C3D4",
            AccentFg: "#162128",
            Rec: "#BF616A",
            RecHover: "#AA525B",
            RecSoft: "#412E34",
            Ok: "#8EB07C",
            Warn: "#DAB87A",
            OverlayBg: "#F22B313C",
            OverlayBorder: "#4A5466",
            OverlayText: "#E5E9F0"
        ),
    ];

    public static ThemeDefinition GetById(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return All[0];
        return All.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase)) ?? All[0];
    }
}
