using System;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Input;
using System.Windows.Media;
using EkranStudio.App.Services;
using EkranStudio.Core.Models;
using EkranStudio.Core.Utils;

namespace EkranStudio.App.Windows;

public partial class FloatingBarWindow : Window
{
    private bool _hasCustomPosition;
    private int _savedPhysX;
    private int _savedPhysY;

    public event Action? ToggleMicRequested;
    public event Action? TogglePauseRequested;
    public event Action? StopRequested;

    public FloatingBarWindow()
    {
        InitializeComponent();
    }

    public void ShowNearBottom(bool excludeFromCapture, MonitorInfoItem? targetMonitor = null)
    {
        System.Drawing.Rectangle work;
        if (targetMonitor is not null)
        {
            var monPoint = new System.Drawing.Point(
                targetMonitor.Left + targetMonitor.Width / 2,
                targetMonitor.Top + targetMonitor.Height / 2);
            work = Screen.FromPoint(monPoint).WorkingArea;
        }
        else
        {
            work = Screen.PrimaryScreen?.WorkingArea ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);
        }

        double scale = Win32WindowUtils.GetDpiScaleForPoint(work.Left + work.Width / 2, work.Bottom - 20);
        int pw = (int)Math.Ceiling(316 * scale);
        int ph = (int)Math.Ceiling(46 * scale);
        int margin = (int)Math.Round(18 * scale);
        int x = work.Left + (work.Width - pw) / 2;
        int y = work.Bottom - ph - margin;

        if (_hasCustomPosition)
        {
            var savedCenter = new System.Drawing.Point(_savedPhysX + pw / 2, _savedPhysY + ph / 2);
            Screen? host = null;
            foreach (var scr in Screen.AllScreens)
            {
                if (scr.WorkingArea.Contains(savedCenter) || scr.Bounds.Contains(savedCenter))
                {
                    host = scr;
                    break;
                }
            }

            if (host is not null)
            {
                var hw = host.WorkingArea;
                scale = Win32WindowUtils.GetDpiScaleForPoint(savedCenter.X, savedCenter.Y);
                pw = (int)Math.Ceiling(316 * scale);
                ph = (int)Math.Ceiling(46 * scale);
                int maxX = Math.Max(hw.Left, hw.Right - pw);
                int maxY = Math.Max(hw.Top, hw.Bottom - ph);
                x = Math.Clamp(_savedPhysX, hw.Left, maxX);
                y = Math.Clamp(_savedPhysY, hw.Top, maxY);
            }
        }

        // Apply WDA_EXCLUDEFROMCAPTURE BEFORE Show() so it never flashes in frame 0
        Win32WindowUtils.MakeToolOverlay(this, excludeFromCapture);
        Win32WindowUtils.SetBoundsPhysical(this, x, y, pw, ph);
        if (!IsVisible)
        {
            Show();
        }
        OsCompat.TrySetExcludeFromCapture(Win32WindowUtils.GetHandle(this), excludeFromCapture);
        Win32WindowUtils.SetBoundsPhysical(this, x, y, pw, ph);
        Win32WindowUtils.SetTopMostNoActivate(this);
    }

    public void UpdateProtection(bool excludeFromCapture)
    {
        var hwnd = Win32WindowUtils.GetHandle(this);
        if (hwnd != IntPtr.Zero)
        {
            OsCompat.TrySetExcludeFromCapture(hwnd, excludeFromCapture);
        }
    }

    public void UpdateState(RecordingStateSnapshot state)
    {
        TimerText.Text = FormatUtils.FormatDuration(state.ElapsedSec);

        bool paused = state.Status == RecordingStatus.Paused;
        var res = System.Windows.Application.Current.Resources;
        var colorBrush = (Brush)res[paused ? "WarnBrush" : "RecBrush"];
        StatusDot.Fill = colorBrush;
        StatusLabel.Foreground = colorBrush;
        StatusLabel.Text = paused ? "ПАУЗА" : "REC";

        PausePath.Visibility = paused ? Visibility.Collapsed : Visibility.Visible;
        PlayPath.Visibility = paused ? Visibility.Visible : Visibility.Collapsed;

        MicBtn.IsEnabled = state.HasMic;
        if (!state.HasMic)
        {
            MicPath.Stroke = (Brush)res["TextSubtleBrush"];
            MicSlashPath.Visibility = Visibility.Collapsed;
        }
        else if (state.MicMuted)
        {
            MicPath.Stroke = (Brush)res["RecBrush"];
            MicSlashPath.Visibility = Visibility.Visible;
        }
        else
        {
            MicPath.Stroke = (Brush)res["OkBrush"];
            MicSlashPath.Visibility = Visibility.Collapsed;
        }
    }

    private void OnBarDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
        {
            try
            {
                DragMove();
                if (Win32WindowUtils.GetWindowRectPhysical(this) is { } rect)
                {
                    _savedPhysX = rect.Left;
                    _savedPhysY = rect.Top;
                    _hasCustomPosition = true;
                }
            }
            catch { /* ignore */ }
        }
    }

    private void OnToggleMic(object sender, RoutedEventArgs e) => ToggleMicRequested?.Invoke();
    private void OnTogglePause(object sender, RoutedEventArgs e) => TogglePauseRequested?.Invoke();
    private void OnStop(object sender, RoutedEventArgs e) => StopRequested?.Invoke();
}
