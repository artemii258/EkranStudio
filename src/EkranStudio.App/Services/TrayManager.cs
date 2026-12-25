using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using EkranStudio.Core.Models;

namespace EkranStudio.App.Services;

public sealed class TrayManager : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly Icon _normalIcon;
    private readonly Icon _recordingIcon;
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
        _normalIcon = LoadIcon("tray.ico") ?? SystemIcons.Application;
        _recordingIcon = LoadIcon("tray-recording.ico") ?? SystemIcons.Exclamation;

        var menu = new ContextMenuStrip();
        _updateItem = new ToolStripMenuItem("Доступно обновление", null, (_, _) => UpdateRequested?.Invoke())
        {
            Visible = false,
            Font = new Font(menu.Font, FontStyle.Bold),
        };
        menu.Items.Add(_updateItem);
        menu.Items.Add("Открыть ЭкранСтудио", null, (_, _) => ShowRequested?.Invoke());
        menu.Items.Add(new ToolStripSeparator());
        _recItem = new ToolStripMenuItem("Начать запись", null, (_, _) => ToggleRecordingRequested?.Invoke());
        _pauseItem = new ToolStripMenuItem("Пауза", null, (_, _) => TogglePauseRequested?.Invoke()) { Enabled = false };
        _regionItem = new ToolStripMenuItem("Выбрать область", null, (_, _) => SelectRegionRequested?.Invoke());
        _micItem = new ToolStripMenuItem("Вкл / выкл микрофон", null, (_, _) => ToggleMicRequested?.Invoke()) { Enabled = false };
        menu.Items.Add(_recItem);
        menu.Items.Add(_pauseItem);
        menu.Items.Add(_regionItem);
        menu.Items.Add(_micItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Открыть папку записей", null, (_, _) => OpenFolderRequested?.Invoke());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Выход", null, (_, _) => QuitRequested?.Invoke());

        _notifyIcon = new NotifyIcon
        {
            Icon = _normalIcon,
            Text = "ЭкранСтудио",
            Visible = true,
            ContextMenuStrip = menu,
        };
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) ShowRequested?.Invoke();
        };
    }

    public void SetAvailableUpdate(string? latestVersion)
    {
        if (_disposed) return;
        if (string.IsNullOrWhiteSpace(latestVersion))
        {
            _updateItem.Visible = false;
            return;
        }
        _updateItem.Text = $"Доступно обновление v{latestVersion} · Обновить →";
        _updateItem.Visible = true;
    }

    public void UpdateStatus(RecordingStatus status)
    {
        if (_disposed) return;
        bool active = status is RecordingStatus.Recording or RecordingStatus.Paused or RecordingStatus.Countdown;
        _notifyIcon.Icon = active ? _recordingIcon : _normalIcon;
        _notifyIcon.Text = status switch
        {
            RecordingStatus.Recording => "ЭкранСтудио — идёт запись",
            RecordingStatus.Paused => "ЭкранСтудио — пауза",
            RecordingStatus.Processing => "ЭкранСтудио — сохранение...",
            _ => "ЭкранСтудио",
        };

        bool canPauseOrMic = status is RecordingStatus.Recording or RecordingStatus.Paused;
        _recItem.Text = canPauseOrMic ? "Остановить запись" : "Начать запись";
        _pauseItem.Text = status == RecordingStatus.Paused ? "Продолжить запись" : "Пауза";
        _pauseItem.Enabled = canPauseOrMic;
        _micItem.Enabled = canPauseOrMic;
        _regionItem.Enabled = status == RecordingStatus.Idle;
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
        _notifyIcon.Dispose();
    }
}
