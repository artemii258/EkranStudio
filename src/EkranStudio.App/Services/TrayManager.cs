using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using EkranStudio.Core.Models;

namespace EkranStudio.App.Services;

public sealed class TrayManager : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private readonly Font _updateFont;
    private readonly Icon _normalIcon;
    private readonly Icon _recordingIcon;
    private Icon? _updateBadgeIcon;
    private readonly bool _ownsNormalIcon;
    private readonly bool _ownsRecordingIcon;
    private string? _availableUpdateVersion;
    private RecordingStatus _lastStatus = RecordingStatus.Idle;
    private readonly ToolStripMenuItem _updateItem;
    private readonly ToolStripMenuItem _recItem;
    private readonly ToolStripMenuItem _pauseItem;
    private readonly ToolStripMenuItem _regionItem;
    private readonly ToolStripMenuItem _micItem;
    private bool _disposed;

    public event Action? ShowRequested;
    public event Action? UpdateRequested;
    public event Action? ToggleRecordingRequested;
    public event Action? TogglePauseRequested;
    public event Action? SelectRegionRequested;
    public event Action? ToggleMicRequested;
    public event Action? OpenFolderRequested;
    public event Action? QuitRequested;

    public TrayManager()
    {
        var loadedNormal = LoadIcon("tray.ico");
        _ownsNormalIcon = loadedNormal is not null;
        _normalIcon = loadedNormal ?? SystemIcons.Application;

        var loadedRecording = LoadIcon("tray-recording.ico");
        _ownsRecordingIcon = loadedRecording is not null;
        _recordingIcon = loadedRecording ?? SystemIcons.Exclamation;

        _menu = new ContextMenuStrip();
        _updateFont = new Font(_menu.Font, FontStyle.Bold);
        _updateItem = new ToolStripMenuItem("Доступно обновление", null, (_, _) => UpdateRequested?.Invoke())
        {
            Visible = false,
            Font = _updateFont,
        };
        _menu.Items.Add(_updateItem);
        _menu.Items.Add("Открыть ЭкранСтудио", null, (_, _) => ShowRequested?.Invoke());
        _menu.Items.Add(new ToolStripSeparator());
        _recItem = new ToolStripMenuItem("Начать запись", null, (_, _) => ToggleRecordingRequested?.Invoke());
        _pauseItem = new ToolStripMenuItem("Пауза", null, (_, _) => TogglePauseRequested?.Invoke()) { Enabled = false };
        _regionItem = new ToolStripMenuItem("Выбрать область", null, (_, _) => SelectRegionRequested?.Invoke());
        _micItem = new ToolStripMenuItem("Вкл / выкл микрофон", null, (_, _) => ToggleMicRequested?.Invoke()) { Enabled = false };
        _menu.Items.Add(_recItem);
        _menu.Items.Add(_pauseItem);
        _menu.Items.Add(_regionItem);
        _menu.Items.Add(_micItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add("Открыть папку записей", null, (_, _) => OpenFolderRequested?.Invoke());
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add("Выход", null, (_, _) => QuitRequested?.Invoke());

        _notifyIcon = new NotifyIcon
        {
            Icon = _normalIcon,
            Text = "ЭкранСтудио",
            Visible = true,
            ContextMenuStrip = _menu,
        };
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) ShowRequested?.Invoke();
        };
    }

    public void SetAvailableUpdate(string? latestVersion)
    {
        if (_disposed) return;
        _availableUpdateVersion = string.IsNullOrWhiteSpace(latestVersion) ? null : latestVersion;
        if (_availableUpdateVersion is null)
        {
            _updateItem.Visible = false;
            ApplyIconAndTooltip(_lastStatus);
            return;
        }
        _updateBadgeIcon ??= CreateUpdateBadgeIcon(_normalIcon);
        _updateItem.Text = $"Доступно обновление v{_availableUpdateVersion} · Обновить →";
        _updateItem.Visible = true;
        ApplyIconAndTooltip(_lastStatus);
    }

    public void UpdateStatus(RecordingStatus status)
    {
        if (_disposed) return;
        _lastStatus = status;
        ApplyIconAndTooltip(status);

        bool canPauseOrMic = status is RecordingStatus.Recording or RecordingStatus.Paused;
        _recItem.Text = status switch
        {
            RecordingStatus.Countdown => "Отменить отсчёт",
            RecordingStatus.Recording or RecordingStatus.Paused => "Остановить запись",
            RecordingStatus.Processing => "Сохранение...",
            _ => "Начать запись",
        };
        _recItem.Enabled = status != RecordingStatus.Processing;
        _pauseItem.Text = status == RecordingStatus.Paused ? "Продолжить запись" : "Пауза";
        _pauseItem.Enabled = canPauseOrMic;
        _micItem.Enabled = canPauseOrMic;
        _regionItem.Enabled = status == RecordingStatus.Idle;
    }

    private void ApplyIconAndTooltip(RecordingStatus status)
    {
        bool active = status is RecordingStatus.Recording or RecordingStatus.Paused or RecordingStatus.Countdown;
        _notifyIcon.Icon = active
            ? _recordingIcon
            : (_availableUpdateVersion is not null && _updateBadgeIcon is not null ? _updateBadgeIcon : _normalIcon);

        _notifyIcon.Text = status switch
        {
            RecordingStatus.Countdown => "ЭкранСтудио — обратный отсчёт",
            RecordingStatus.Recording => "ЭкранСтудио — идёт запись",
            RecordingStatus.Paused => "ЭкранСтудио — пауза",
            RecordingStatus.Processing => "ЭкранСтудио — сохранение...",
            _ when _availableUpdateVersion is not null => $"ЭкранСтудио — обновление v{_availableUpdateVersion}",
            _ => "ЭкранСтудио",
        };
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private static Icon? CreateUpdateBadgeIcon(Icon baseIcon)
    {
        try
        {
            using var bmp = new Bitmap(32, 32, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.DrawIcon(baseIcon, new Rectangle(0, 0, 32, 32));
                using var border = new SolidBrush(Color.White);
                using var dot = new SolidBrush(Color.FromArgb(64, 120, 242));
                g.FillEllipse(border, 18, 2, 12, 12);
                g.FillEllipse(dot, 20, 4, 8, 8);
            }
            IntPtr hIcon = bmp.GetHicon();
            try
            {
                using var temp = Icon.FromHandle(hIcon);
                return (Icon)temp.Clone();
            }
            finally
            {
                DestroyIcon(hIcon);
            }
        }
        catch
        {
            return null;
        }
    }

    private static Icon? LoadIcon(string fileName)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "assets", "icons", fileName);
        if (File.Exists(path))
        {
            try { return new Icon(path); } catch { /* ignore */ }
        }
        return null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _notifyIcon.Visible = false;
        _notifyIcon.ContextMenuStrip = null;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _updateFont.Dispose();
        _updateBadgeIcon?.Dispose();
        if (_ownsNormalIcon) _normalIcon.Dispose();
        if (_ownsRecordingIcon) _recordingIcon.Dispose();
    }
}
