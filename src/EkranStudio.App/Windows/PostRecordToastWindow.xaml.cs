using System;
using System.Collections.Specialized;
using System.IO;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using EkranStudio.App.Services;
using EkranStudio.Core.Models;
using EkranStudio.Core.Utils;
using WpfDataFormats = System.Windows.DataFormats;
using WpfDataObject = System.Windows.DataObject;
using WpfDragDrop = System.Windows.DragDrop;
using WpfDragDropEffects = System.Windows.DragDropEffects;

namespace EkranStudio.App.Windows;

public partial class PostRecordToastWindow : Window
{
    private readonly DispatcherTimer _autoCloseTimer;
    private RecordingItem? _currentItem;
    private Point _dragStartPoint;
    private bool _isDragging;

    public event Action<RecordingItem>? PlayRequested;
    public event Action<RecordingItem>? TrimRequested;
    public event Action<RecordingItem>? CopyRequested;
    public event Action<RecordingItem>? OpenFolderRequested;
    public event Action<RecordingItem>? DeleteRequested;

    public PostRecordToastWindow()
    {
        InitializeComponent();
        _autoCloseTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        _autoCloseTimer.Tick += (_, _) =>
        {
            _autoCloseTimer.Stop();
            Hide();
        };
    }

    public void ShowForRecording(RecordingItem item, bool copiedToClipboard)
    {
        _currentItem = item;
        FileNameText.Text = item.FileName;
        DurationText.Text = FormatUtils.FormatDuration(item.DurationSec);
        MetaText.Text = $"{item.Width}×{item.Height} · {FormatUtils.FormatBytes(item.SizeBytes)}";
        CopiedBadge.Visibility = copiedToClipboard ? Visibility.Visible : Visibility.Collapsed;

        ThumbImage.Source = null;
        if (!string.IsNullOrEmpty(item.ThumbnailPath) && File.Exists(item.ThumbnailPath))
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(item.ThumbnailPath);
                bmp.EndInit();
                bmp.Freeze();
                ThumbImage.Source = bmp;
            }
            catch
            {
                // ignore broken thumbnail
            }
        }

        var work = Screen.PrimaryScreen?.WorkingArea ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);
        double scale = Win32WindowUtils.GetDpiScaleForPoint(work.Right - 10, work.Bottom - 10);
        int pw = (int)Math.Ceiling(316 * scale);
        int ph = (int)Math.Ceiling(170 * scale);
        int margin = (int)Math.Round(16 * scale);
        int x = work.Right - pw - margin;
        int y = work.Bottom - ph - margin;

        Win32WindowUtils.MakeToolOverlay(this, excludeFromCapture: false);
        Win32WindowUtils.SetBoundsPhysical(this, x, y, pw, ph);
        if (!IsVisible)
        {
            Show();
        }
        Win32WindowUtils.SetBoundsPhysical(this, x, y, pw, ph);
        Win32WindowUtils.SetTopMostNoActivate(this);

        _autoCloseTimer.Stop();
        _autoCloseTimer.Start();
    }

    public void MarkCopied()
    {
        CopiedBadge.Visibility = Visibility.Visible;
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

    private void OnThumbMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragStartPoint = e.GetPosition(this);
        _isDragging = false;
    }

    private void OnThumbMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _isDragging || _currentItem is null) return;
        Point cur = e.GetPosition(this);
        if (Math.Abs(cur.X - _dragStartPoint.X) < 6 && Math.Abs(cur.Y - _dragStartPoint.Y) < 6) return;

        if (!File.Exists(_currentItem.FilePath)) return;
        _isDragging = true;
        _autoCloseTimer.Stop();

        try
        {
            var files = new StringCollection { _currentItem.FilePath };
            var data = new WpfDataObject();
            data.SetFileDropList(files);
            WpfDragDrop.DoDragDrop(this, data, WpfDragDropEffects.Copy);
        }
        catch
        {
            // ignore external drag errors
        }
        finally
        {
            _isDragging = false;
        }
    }

    private void OnThumbClick(object sender, MouseButtonEventArgs e)
    {
        if (_isDragging || _currentItem is null) return;
        var item = _currentItem;
        Hide();
        PlayRequested?.Invoke(item);
    }

    private void OnTrimClick(object sender, RoutedEventArgs e)
    {
        if (_currentItem is null) return;
        var item = _currentItem;
        Hide();
        TrimRequested?.Invoke(item);
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        if (_currentItem is null) return;
        CopyRequested?.Invoke(_currentItem);
    }

    private void OnFolderClick(object sender, RoutedEventArgs e)
    {
        if (_currentItem is null) return;
        var item = _currentItem;
        Hide();
        OpenFolderRequested?.Invoke(item);
    }

    private void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (_currentItem is null) return;
        var item = _currentItem;
        Hide();
        DeleteRequested?.Invoke(item);
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _autoCloseTimer.Stop();
        Hide();
    }
}
