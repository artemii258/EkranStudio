using System;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using EkranStudio.Core.Encoding;
using EkranStudio.Core.Models;
using EkranStudio.Core.Utils;
using WpfClipboard = System.Windows.Clipboard;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace EkranStudio.App.Windows;

public partial class VideoPlayerWindow : Window
{
    private readonly RecordingItem _item;
    private readonly bool _openTrimInitially;
    private readonly DispatcherTimer _timer;
    private bool _playing = true;
    private bool _mediaFailed;
    private bool _dragging;
    private double _totalSec;
    private double _trimStart;
    private double _trimEnd;
    private bool _isTrimming;
    private bool _hasTrimMessage;

    public event Action<RecordingItem>? TrimmedClipCreated;

    public VideoPlayerWindow(RecordingItem item, bool openTrimInitially = false)
    {
        InitializeComponent();
        _item = item;
        _openTrimInitially = openTrimInitially;
        _totalSec = Math.Max(0, item.DurationSec);
        _trimStart = 0;
        _trimEnd = _totalSec;

        Title = item.FileName;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _timer.Tick += OnTick;

        Loaded += (_, _) =>
        {
            if (_openTrimInitially)
            {
                TrimToggleBtn.IsChecked = true;
                TrimBar.Visibility = Visibility.Visible;
            }
            SeekSlider.Maximum = Math.Max(0.1, _totalSec);
            UpdateTimeLabel();
            Player.Source = new Uri(item.FilePath);
            Player.Play();
            _timer.Start();
            UpdateTrimUi();
        };
        Closed += (_, _) =>
        {
            _timer.Stop();
            Player.Stop();
        };
    }

    private void OnMediaOpened(object sender, RoutedEventArgs e)
    {
        _mediaFailed = false;
        MediaFallbackOverlay.Visibility = Visibility.Collapsed;
        PlayPauseBtn.IsEnabled = true;
        if (Player.NaturalDuration.HasTimeSpan)
        {
            _totalSec = Player.NaturalDuration.TimeSpan.TotalSeconds;
            SeekSlider.Maximum = Math.Max(0.1, _totalSec);
            if (_trimEnd <= 0 || _trimEnd > _totalSec)
            {
                _trimEnd = _totalSec;
            }
        }
        UpdateTimeLabel();
        UpdateTrimUi();
    }

    private void OnMediaEnded(object sender, RoutedEventArgs e)
    {
        _playing = false;
        PlayPauseBtn.Content = "Смотреть";
        Player.Position = TimeSpan.Zero;
        SeekSlider.Value = 0;
    }

    private void OnMediaFailed(object sender, ExceptionRoutedEventArgs e)
    {
        _mediaFailed = true;
        _playing = false;
        PlayPauseBtn.Content = "Смотреть";
        PlayPauseBtn.IsEnabled = false;
        MediaFallbackOverlay.Visibility = Visibility.Visible;
        Title = $"{_item.FileName} — нет кодека, откройте в плеере Windows";
        TrimStatusText.Text = "Встроенный просмотр недоступен (попробуйте «В плеере Windows»).";
        _hasTrimMessage = true;
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (!_dragging && Player.NaturalDuration.HasTimeSpan)
        {
            SeekSlider.Value = Player.Position.TotalSeconds;
            UpdateTimeLabel();
        }
    }

    private double GetCurrentPositionSec() =>
        Player.NaturalDuration.HasTimeSpan ? Player.Position.TotalSeconds : SeekSlider.Value;

    private void UpdateTimeLabel()
    {
        double cur = GetCurrentPositionSec();
        double total = Player.NaturalDuration.HasTimeSpan ? Player.NaturalDuration.TimeSpan.TotalSeconds : _item.DurationSec;
        TimeText.Text = $"{FormatUtils.FormatDuration(cur)} / {FormatUtils.FormatDuration(total)}";
    }

    private void OnTogglePlay(object sender, RoutedEventArgs e) => TogglePlay();

    private void TogglePlay()
    {
        if (_mediaFailed) return;
        if (_playing)
        {
            Player.Pause();
            _playing = false;
            PlayPauseBtn.Content = "Смотреть";
        }
        else
        {
            Player.Play();
            _playing = true;
            PlayPauseBtn.Content = "Пауза";
        }
    }

    private void OnVolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (Player is not null)
        {
            Player.Volume = e.NewValue;
        }
    }

    private void OnPreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key == Key.Space)
        {
            e.Handled = true;
            TogglePlay();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
        else if (e.Key is Key.Left or Key.Right && Player.NaturalDuration.HasTimeSpan)
        {
            e.Handled = true;
            double delta = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 2.0 : 0.5;
            if (e.Key == Key.Left) delta = -delta;
            double next = Math.Clamp(Player.Position.TotalSeconds + delta, 0, Player.NaturalDuration.TimeSpan.TotalSeconds);
            Player.Position = TimeSpan.FromSeconds(next);
            SeekSlider.Value = next;
            UpdateTimeLabel();
        }
    }

    private void OnSeekStart(object sender, DragStartedEventArgs e) => _dragging = true;

    private void OnSeekEnd(object sender, DragCompletedEventArgs e)
    {
        if (!_mediaFailed)
        {
            Player.Position = TimeSpan.FromSeconds(SeekSlider.Value);
        }
        _dragging = false;
        UpdateTimeLabel();
    }

    private void OnSeekClick(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging)
        {
            if (!_mediaFailed && Player.NaturalDuration.HasTimeSpan)
            {
                Player.Position = TimeSpan.FromSeconds(SeekSlider.Value);
            }
            UpdateTimeLabel();
        }
    }

    private void OnToggleTrimBar(object sender, RoutedEventArgs e)
    {
        TrimBar.Visibility = TrimToggleBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        UpdateTrimUi();
    }

    private void OnTrimTrackSizeChanged(object sender, SizeChangedEventArgs e) => UpdateTrimSelectionBar();

    private void OnSetTrimStart(object sender, RoutedEventArgs e)
    {
        double pos = GetCurrentPositionSec();
        _trimStart = Math.Clamp(pos, 0, Math.Max(0, _totalSec - 0.3));
        if (_trimEnd <= _trimStart + 0.3)
        {
            _trimEnd = _totalSec;
        }
        _hasTrimMessage = false;
        UpdateTrimUi();
    }

    private void OnSetTrimEnd(object sender, RoutedEventArgs e)
    {
        double pos = GetCurrentPositionSec();
        _trimEnd = Math.Clamp(pos, Math.Min(_totalSec, 0.3), _totalSec);
        if (_trimEnd <= _trimStart + 0.3)
        {
            _trimStart = 0;
        }
        _hasTrimMessage = false;
        UpdateTrimUi();
    }

    private void OnResetTrim(object sender, RoutedEventArgs e)
    {
        _trimStart = 0;
        _trimEnd = _totalSec;
        _hasTrimMessage = false;
        UpdateTrimUi();
    }

    private void UpdateTrimUi()
    {
        TrimStartText.Text = FormatPrecise(_trimStart);
        TrimEndText.Text = FormatPrecise(_trimEnd);
        double clipLen = Math.Max(0, _trimEnd - _trimStart);
        if (!_isTrimming && !_hasTrimMessage)
        {
            TrimStatusText.Text = $"Длительность: {FormatPrecise(clipLen)}";
        }
        UpdateTrimSelectionBar();
    }

    private void UpdateTrimSelectionBar()
    {
        double trackW = TrimTrack.ActualWidth;
        if (trackW <= 0 || _totalSec <= 0)
        {
            TrimSelectionRect.Width = 0;
            return;
        }
        double left = (_trimStart / _totalSec) * trackW;
        double right = (_trimEnd / _totalSec) * trackW;
        Canvas.SetLeft(TrimSelectionRect, Math.Clamp(left, 0, trackW));
        TrimSelectionRect.Width = Math.Max(4, Math.Clamp(right - left, 0, trackW - left));
    }

    private async void OnSaveTrimClick(object sender, RoutedEventArgs e)
    {
        if (_isTrimming) return;
        double len = _trimEnd - _trimStart;
        if (len < 0.3)
        {
            TrimStatusText.Text = "Минимум 0.3 с для обрезки";
            return;
        }

        _isTrimming = true;
        SaveTrimBtn.IsEnabled = false;
        TrimStatusText.Text = "Обрезка...";

        var sw = Stopwatch.StartNew();
        try
        {
            string dir = Path.GetDirectoryName(_item.FilePath) ?? App.Store.GetSettings().OutputDir;
            string stem = Path.GetFileNameWithoutExtension(_item.FileName);
            string ext = Path.GetExtension(_item.FileName);
            string newFileName = $"{stem}_обрезка{ext}";
            string newPath = Path.Combine(dir, newFileName);
            int counter = 2;
            while (File.Exists(newPath))
            {
                newFileName = $"{stem}_обрезка_{counter}{ext}";
                newPath = Path.Combine(dir, newFileName);
                counter++;
            }

            var (ok, err) = await FfmpegPipeEncoder.TrimVideoAsync(
                App.Orchestrator.FfmpegPath,
                _item.FilePath,
                newPath,
                _trimStart,
                _trimEnd,
                _item.Format,
                App.Logger,
                exactReencode: ExactTrimCheck.IsChecked == true);

            if (!ok)
            {
                TrimStatusText.Text = $"Ошибка: {err}";
                return;
            }

            sw.Stop();
            var probe = await FfmpegPipeEncoder.ProbeMediaAsync(App.Orchestrator.FfmpegPath, newPath);
            double finalDur = probe.DurationSec > 0 ? probe.DurationSec : Math.Round(len, 1);
            string id = Guid.NewGuid().ToString("N");
            string thumbPath = Path.Combine(App.Store.ThumbnailsDir, $"{id}.jpg");
            string? thumb = await FfmpegPipeEncoder.GenerateThumbnailAsync(App.Orchestrator.FfmpegPath, newPath, thumbPath, finalDur);
            long size = new FileInfo(newPath).Length;

            var trimmed = new RecordingItem
            {
                Id = id,
                FileName = newFileName,
                FilePath = newPath,
                ThumbnailPath = thumb,
                Format = _item.Format,
                CreatedAt = DateTime.Now,
                DurationSec = finalDur,
                Width = probe.Width > 0 ? probe.Width : _item.Width,
                Height = probe.Height > 0 ? probe.Height : _item.Height,
                SizeBytes = size,
                Mode = _item.Mode,
                CaptureBackendUsed = _item.CaptureBackendUsed,
            };

            App.Store.AddRecording(trimmed);
            if (App.Store.GetSettings().AutoCopyToClipboard)
            {
                TryCopyFile(newPath);
            }

            TrimStatusText.Text = $"Сохранено за {sw.Elapsed.TotalSeconds:0.0} с: {newFileName}";
            _hasTrimMessage = true;
            TrimmedClipCreated?.Invoke(trimmed);
        }
        catch (Exception ex)
        {
            TrimStatusText.Text = $"Ошибка: {ex.Message}";
        }
        finally
        {
            _isTrimming = false;
            SaveTrimBtn.IsEnabled = true;
        }
    }

    private void OnCopyFile(object sender, RoutedEventArgs e)
    {
        if (TryCopyFile(_item.FilePath))
        {
            CopyBtn.Content = "Скопировано";
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.8) };
            t.Tick += (_, _) =>
            {
                t.Stop();
                CopyBtn.Content = "Копировать";
            };
            t.Start();
        }
    }

    private static bool TryCopyFile(string path)
    {
        if (!File.Exists(path)) return false;
        try
        {
            WpfClipboard.SetFileDropList(new StringCollection { path });
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string FormatPrecise(double sec)
    {
        sec = Math.Max(0, sec);
        int mins = (int)(sec / 60);
        double rem = sec - mins * 60;
        return $"{mins:00}:{rem:00.0}";
    }

    private void OnOpenExternal(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(_item.FilePath) { UseShellExecute = true }); } catch { /* ignore */ }
    }

    private void OnReveal(object sender, RoutedEventArgs e)
    {
        try { Process.Start("explorer.exe", $"/select,\"{_item.FilePath}\""); } catch { /* ignore */ }
    }
}
