using System.Runtime.InteropServices;
using System.Text.Json;
using EkranStudio.Core.Models;
using EkranStudio.Core.Utils;

namespace EkranStudio.Core.Storage;

public sealed class AppStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly object _lock = new();
    private readonly string _settingsPath;
    private readonly string _recordingsPath;

    public string UserDataDir { get; }
    public string ThumbnailsDir { get; }
    public string DefaultOutputDir { get; }

    private AppSettings _settings;
    private List<RecordingItem> _recordings;

    public AppStore(string? userDataDirOverride = null, string? outputDirOverride = null)
    {
        UserDataDir = userDataDirOverride ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "EkranStudio");
        ThumbnailsDir = Path.Combine(UserDataDir, "thumbnails");
        DefaultOutputDir = outputDirOverride ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            "ЭкранСтудио");

        Directory.CreateDirectory(UserDataDir);
        Directory.CreateDirectory(ThumbnailsDir);
        Directory.CreateDirectory(DefaultOutputDir);

        _settingsPath = Path.Combine(UserDataDir, "settings.json");
        _recordingsPath = Path.Combine(UserDataDir, "recordings.json");

        _settings = LoadSettings();
        try { Directory.CreateDirectory(_settings.OutputDir); } catch { /* ignore */ }
        _recordings = LoadRecordings();
    }

    public AppSettings GetSettings()
    {
        lock (_lock) return _settings.Clone();
    }

    public AppSettings UpdateSettings(Action<AppSettings> mutate)
    {
        lock (_lock)
        {
            var next = _settings.Clone();
            mutate(next);
            NormalizeSettings(next);
            _settings = next;
            try { Directory.CreateDirectory(_settings.OutputDir); } catch { /* ignore */ }
            SaveJsonAtomic(_settingsPath, _settings);
            return _settings.Clone();
        }
    }

    public AppSettings SaveSettings(AppSettings settings)
    {
        lock (_lock)
        {
            var next = settings.Clone();
            NormalizeSettings(next);
            _settings = next;
            try { Directory.CreateDirectory(_settings.OutputDir); } catch { /* ignore */ }
            SaveJsonAtomic(_settingsPath, _settings);
            return _settings.Clone();
        }
    }

    public IReadOnlyList<RecordingItem> GetRecordings()
    {
        lock (_lock)
        {
            var alive = _recordings.Where(r => !string.IsNullOrEmpty(r.FilePath) && File.Exists(r.FilePath)).ToList();
            if (alive.Count != _recordings.Count)
            {
                _recordings = alive;
                SaveJsonAtomic(_recordingsPath, _recordings);
            }
            return _recordings.Select(CloneItem).ToList();
        }
    }

    public IReadOnlyList<RecordingItem> AddRecording(RecordingItem item)
    {
        lock (_lock)
        {
            _recordings.RemoveAll(r => r.Id == item.Id);
            _recordings.Insert(0, CloneItem(item));
            SaveJsonAtomic(_recordingsPath, _recordings);
            return _recordings.Select(CloneItem).ToList();
        }
    }

    public RecordingItem? RenameRecording(string id, string newBaseName)
    {
        lock (_lock)
        {
            var item = _recordings.FirstOrDefault(r => r.Id == id);
            if (item is null) return null;

            string clean = FormatUtils.SanitizeBaseFileName(newBaseName);
            if (string.IsNullOrEmpty(clean)) return CloneItem(item);

            string dir = Path.GetDirectoryName(item.FilePath) ?? _settings.OutputDir;
            string ext = Path.GetExtension(item.FilePath);
            string newFileName = clean.EndsWith(ext, StringComparison.OrdinalIgnoreCase) ? clean : clean + ext;
            string newPath = Path.Combine(dir, newFileName);

            if (!string.Equals(newPath, item.FilePath, StringComparison.OrdinalIgnoreCase) && File.Exists(newPath))
            {
                throw new IOException("Файл с таким именем уже существует.");
            }

            File.Move(item.FilePath, newPath);
            item.FileName = newFileName;
            item.FilePath = newPath;
            SaveJsonAtomic(_recordingsPath, _recordings);
            return CloneItem(item);
        }
    }

    public IReadOnlyList<RecordingItem> RemoveRecording(string id, bool deleteFile)
    {
        lock (_lock)
        {
            var item = _recordings.FirstOrDefault(r => r.Id == id);
            if (item is not null)
            {
                if (deleteFile)
                {
                    TryDelete(item.FilePath);
                }
                if (!string.IsNullOrEmpty(item.ThumbnailPath))
                {
                    TryDelete(item.ThumbnailPath);
                }
                _recordings.Remove(item);
                SaveJsonAtomic(_recordingsPath, _recordings);
            }
            return _recordings.Select(CloneItem).ToList();
        }
    }

    private AppSettings LoadSettings()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                string json = File.ReadAllText(_settingsPath, System.Text.Encoding.UTF8);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOpts);
                if (loaded is not null)
                {
                    NormalizeSettings(loaded);
                    return loaded;
                }
            }
        }
        catch
        {
            // Fall back to defaults
        }

        var defaults = new AppSettings { OutputDir = DefaultOutputDir };
        SaveJsonAtomic(_settingsPath, defaults);
        return defaults;
    }

    private void NormalizeSettings(AppSettings s)
    {
        s.OutputDir = string.IsNullOrWhiteSpace(s.OutputDir) ? DefaultOutputDir : s.OutputDir.Trim();
        s.Theme = FormatUtils.NormalizeThemeId(s.Theme);
        s.Fps = FormatUtils.NormalizeFps(s.Fps);
        s.CountdownSeconds = FormatUtils.NormalizeCountdown(s.CountdownSeconds);
        s.Hotkeys = HotkeyUtils.Sanitize(s.Hotkeys);
        if (string.IsNullOrWhiteSpace(s.MicDeviceId)) s.MicDeviceId = "default";
    }

    private List<RecordingItem> LoadRecordings()
    {
        try
        {
            if (File.Exists(_recordingsPath))
            {
                string json = File.ReadAllText(_recordingsPath, System.Text.Encoding.UTF8);
                var list = JsonSerializer.Deserialize<List<RecordingItem>>(json, JsonOpts);
                if (list is not null)
                {
                    return list.Where(r => !string.IsNullOrEmpty(r.FilePath) && File.Exists(r.FilePath)).ToList();
                }
            }
        }
        catch
        {
            // ignore corrupt file
        }
        return [];
    }

    private static RecordingItem CloneItem(RecordingItem r) => new()
    {
        Id = r.Id,
        FileName = r.FileName,
        FilePath = r.FilePath,
        ThumbnailPath = r.ThumbnailPath,
        Format = r.Format,
        CreatedAt = r.CreatedAt,
        DurationSec = r.DurationSec,
        Width = r.Width,
        Height = r.Height,
        SizeBytes = r.SizeBytes,
        Mode = r.Mode,
        CaptureBackendUsed = r.CaptureBackendUsed,
    };

    private static void SaveJsonAtomic<T>(string path, T data)
    {
        string tmp = path + ".tmp";
        string json = JsonSerializer.Serialize(data, JsonOpts);
        try
        {
            File.WriteAllText(tmp, json, System.Text.Encoding.UTF8);
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            try { File.WriteAllText(path, json, System.Text.Encoding.UTF8); } catch { /* ignore */ }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            // Prefer Windows Recycle Bin so accidental clicks on "Удалить" are recoverable
            var op = new SHFILEOPSTRUCT
            {
                wFunc = FO_DELETE,
                pFrom = path + "\0\0",
                fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI,
            };
            if (SHFileOperation(ref op) != 0 && File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { /* ignore */ }
        }
    }

    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);
}
