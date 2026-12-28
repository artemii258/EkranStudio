using System;
using System.Linq;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Threading;
using EkranStudio.App.Services;
using EkranStudio.Core.Updates;

namespace EkranStudio.App.Windows;

public partial class UpdateToastWindow : Window
{
    private readonly DispatcherTimer _autoCloseTimer;
    private UpdateInfo? _info;

    public event Action<UpdateInfo>? UpdateClicked;
    public event Action<UpdateInfo>? InstallOnExitClicked;
    public event Action? SnoozeClicked;

    public UpdateToastWindow()
    {
        InitializeComponent();
        _autoCloseTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        _autoCloseTimer.Tick += (_, _) =>
        {
            _autoCloseTimer.Stop();
            Hide();
        };
    }

    public void ShowForUpdate(UpdateInfo info, bool isPreDownloaded = false)
    {
        _info = info;
        TitleText.Text = isPreDownloaded
            ? $"Обновление v{info.LatestVersion} готово"
            : $"Доступно обновление v{info.LatestVersion}";

        string summary = ExtractShortNotes(info.ReleaseNotes);
        if (!string.IsNullOrEmpty(summary))
        {
            SubText.Text = summary;
        }
        else if (isPreDownloaded)
        {
            SubText.Text = "Установщик загружен и проверен (SHA-256) — тихая установка без лишних окон.";
        }
        else
        {
            SubText.Text = info.UsedFallback
                ? "Резервная проверка GitHub · тихая установка с проверкой SHA-256."
                : "ЭкранСтудио готов тихо обновиться с проверкой SHA-256.";
        }

        var work = Screen.PrimaryScreen?.WorkingArea ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);
        double scale = Win32WindowUtils.GetDpiScaleForPoint(work.Right - 10, work.Bottom - 10);
        int pw = (int)Math.Ceiling(346 * scale);
        int ph = (int)Math.Ceiling(132 * scale);
        int margin = (int)Math.Round(16 * scale);
        int x = work.Right - pw - margin;
        int y = work.Bottom - ph - margin;

        Win32WindowUtils.MakeToolOverlay(this, excludeFromCapture: false);
        Win32WindowUtils.SetBoundsPhysical(this, x, y, pw, ph);
        if (!IsVisible) Show();
        Win32WindowUtils.SetBoundsPhysical(this, x, y, pw, ph);
        Win32WindowUtils.SetTopMostNoActivate(this);

        _autoCloseTimer.Stop();
        _autoCloseTimer.Start();
    }

    private static string ExtractShortNotes(string? notes)
    {
        if (string.IsNullOrWhiteSpace(notes)) return string.Empty;
        var lines = notes
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim().TrimStart('#', '-', '*', ' '))
            .Where(l => l.Length > 3)
            .Take(2);
        string joined = string.Join(" · ", lines);
        return joined.Length > 130 ? joined[..127] + "…" : joined;
    }

    private void OnMouseEnter(object sender, System.Windows.Input.MouseEventArgs e) => _autoCloseTimer.Stop();

    private void OnMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (IsVisible)
        {
            _autoCloseTimer.Stop();
            _autoCloseTimer.Start();
        }
    }

    private void OnUpdateClick(object sender, RoutedEventArgs e)
    {
        if (_info is null) return;
        var target = _info;
        _autoCloseTimer.Stop();
        Hide();
        UpdateClicked?.Invoke(target);
    }

    private void OnInstallOnExitClick(object sender, RoutedEventArgs e)
    {
        if (_info is null) return;
        var target = _info;
        _autoCloseTimer.Stop();
        Hide();
        InstallOnExitClicked?.Invoke(target);
    }

    private void OnSnoozeClick(object sender, RoutedEventArgs e)
    {
        _autoCloseTimer.Stop();
        Hide();
        SnoozeClicked?.Invoke();
    }
}
