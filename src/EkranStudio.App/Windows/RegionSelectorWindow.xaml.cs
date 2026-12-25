using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using EkranStudio.App.Services;
using EkranStudio.Core.Models;
using EkranStudio.Core.Utils;

namespace EkranStudio.App.Windows;

public partial class RegionSelectorWindow : Window
{
    private readonly MonitorInfoItem _monitor;
    private readonly bool _defaultAutoStart;
    private string _dragMode = string.Empty;
    private Point _dragStart;
    private Rect _originRect;
    private Rect? _selectionDip;
    private double _dpiX = 1.0;
    private double _dpiY = 1.0;

    public event Action<RegionRect, bool>? RegionConfirmed;
    public event Action? Cancelled;

    public RegionSelectorWindow(MonitorInfoItem monitor, RegionRect? initialRegion, bool autoStart)
    {
        InitializeComponent();
        _monitor = monitor;
        _defaultAutoStart = autoStart;

        Loaded += (_, _) =>
        {
            Win32WindowUtils.SetBoundsPhysical(this, monitor.Left, monitor.Top, monitor.Width, monitor.Height);
            var dpi = VisualTreeHelper.GetDpi(this);
            _dpiX = dpi.DpiScaleX;
            _dpiY = dpi.DpiScaleY;

            double logicalW = monitor.Width / _dpiX;
            double logicalH = monitor.Height / _dpiY;
            TopBar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(TopBar, Math.Max(12, (logicalW - TopBar.DesiredSize.Width) / 2));

            if (initialRegion is not null &&
                string.Equals(initialRegion.MonitorId, monitor.DeviceName, StringComparison.OrdinalIgnoreCase))
            {
                _selectionDip = new Rect(
                    initialRegion.X / _dpiX,
                    initialRegion.Y / _dpiY,
                    initialRegion.Width / _dpiX,
                    initialRegion.Height / _dpiY);
            }

            UpdateVisuals();
            Focus();
        };
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        _dpiX = newDpi.DpiScaleX;
        _dpiY = newDpi.DpiScaleY;
        double logicalW = _monitor.Width / _dpiX;
        TopBar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(TopBar, Math.Max(12, (logicalW - TopBar.DesiredSize.Width) / 2));
        UpdateVisuals();
    }

    private void UpdateVisuals()
    {
        double w = _monitor.Width / _dpiX;
        double h = _monitor.Height / _dpiY;

        var outer = new RectangleGeometry(new Rect(0, 0, w, h));
        if (_selectionDip is Rect r)
        {
            var hole = new RectangleGeometry(r);
            MaskPath.Data = new CombinedGeometry(GeometryCombineMode.Exclude, outer, hole);

            SelectionBorder.Visibility = Visibility.Visible;
            Canvas.SetLeft(SelectionBorder, r.X);
            Canvas.SetTop(SelectionBorder, r.Y);
            SelectionBorder.Width = r.Width;
            SelectionBorder.Height = r.Height;

            int physW = RegionMath.MakeEven(r.Width * _dpiX);
            int physH = RegionMath.MakeEven(r.Height * _dpiY);
            SizeText.Text = $"{physW} × {physH} px";
            SizeBadge.Visibility = Visibility.Visible;
            Canvas.SetLeft(SizeBadge, r.X);
            Canvas.SetTop(SizeBadge, r.Y > 28 ? r.Y - 26 : r.Y + 6);

            ActionBar.Visibility = Visibility.Visible;
            ActionBar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double abW = ActionBar.DesiredSize.Width;
            double abH = ActionBar.DesiredSize.Height;
            double abX = Math.Clamp(r.X + (r.Width - abW) / 2, 10, Math.Max(10, w - abW - 10));
            double abY = r.Bottom + abH + 14 < h ? r.Bottom + 10 : Math.Max(10, r.Y - abH - 10);
            Canvas.SetLeft(ActionBar, abX);
            Canvas.SetTop(ActionBar, abY);
        }
        else
        {
            MaskPath.Data = outer;
            SelectionBorder.Visibility = Visibility.Collapsed;
            SizeBadge.Visibility = Visibility.Collapsed;
            ActionBar.Visibility = Visibility.Collapsed;
        }
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragMode = "draw";
        _dragStart = e.GetPosition(OverlayCanvas);
        _originRect = new Rect(_dragStart, new Size(0, 0));
        RootGrid.CaptureMouse();
    }

    private void OnMoveStart(object sender, MouseButtonEventArgs e)
    {
        if (_selectionDip is not Rect r) return;
        e.Handled = true;
        _dragMode = "move";
        _dragStart = e.GetPosition(OverlayCanvas);
        _originRect = r;
        RootGrid.CaptureMouse();
    }

    private void OnResizeStart(object sender, MouseButtonEventArgs e)
    {
        if (_selectionDip is not Rect r || sender is not FrameworkElement fe) return;
        e.Handled = true;
        _dragMode = fe.Tag?.ToString() ?? string.Empty;
        _dragStart = e.GetPosition(OverlayCanvas);
        _originRect = r;
        RootGrid.CaptureMouse();
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (string.IsNullOrEmpty(_dragMode)) return;
        Point pt = e.GetPosition(OverlayCanvas);
        double dx = pt.X - _dragStart.X;
        double dy = pt.Y - _dragStart.Y;
        int boundsW = (int)Math.Round(_monitor.Width / _dpiX);
        int boundsH = (int)Math.Round(_monitor.Height / _dpiY);

        if (_dragMode == "draw")
        {
            var (nx, ny, nw, nh) = RegionMath.NormalizeRect(_dragStart.X, _dragStart.Y, dx, dy, boundsW, boundsH, 48);
            _selectionDip = new Rect(nx, ny, nw, nh);
        }
        else if (_dragMode == "move")
        {
            double nx = Math.Clamp(_originRect.X + dx, 0, Math.Max(0, boundsW - _originRect.Width));
            double ny = Math.Clamp(_originRect.Y + dy, 0, Math.Max(0, boundsH - _originRect.Height));
            _selectionDip = new Rect(nx, ny, _originRect.Width, _originRect.Height);
        }
        else
        {
            double x = _originRect.X, y = _originRect.Y, w = _originRect.Width, h = _originRect.Height;
            if (_dragMode.Contains('w')) { x += dx; w -= dx; }
            if (_dragMode.Contains('e')) { w += dx; }
            if (_dragMode.Contains('n')) { y += dy; h -= dy; }
            if (_dragMode.Contains('s')) { h += dy; }
            var (nx, ny, nw, nh) = RegionMath.NormalizeRect(x, y, w, h, boundsW, boundsH, 48);
            _selectionDip = new Rect(nx, ny, nw, nh);
        }

        UpdateVisuals();
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!string.IsNullOrEmpty(_dragMode))
        {
            _dragMode = string.Empty;
            RootGrid.ReleaseMouseCapture();
        }
    }

    private void StopPropagation(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void OnPreset720(object sender, RoutedEventArgs e) => ApplyPhysicalPreset(1280, 720);
    private void OnPreset1080(object sender, RoutedEventArgs e) => ApplyPhysicalPreset(1920, 1080);

    private void OnPresetFull(object sender, RoutedEventArgs e)
    {
        _selectionDip = new Rect(0, 0, _monitor.Width / _dpiX, _monitor.Height / _dpiY);
        UpdateVisuals();
    }

    private void ApplyPhysicalPreset(int physW, int physH)
    {
        double w = Math.Min(physW / _dpiX, _monitor.Width / _dpiX);
        double h = Math.Min(physH / _dpiY, _monitor.Height / _dpiY);
        double monW = _monitor.Width / _dpiX;
        double monH = _monitor.Height / _dpiY;
        _selectionDip = new Rect((monW - w) / 2, (monH - h) / 2, w, h);
        UpdateVisuals();
    }

    private void OnConfirmOnly(object sender, RoutedEventArgs e) => Confirm(false);
    private void OnConfirmAndRecord(object sender, RoutedEventArgs e) => Confirm(true);
    private void OnCancel(object sender, RoutedEventArgs e) => Cancelled?.Invoke();

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Cancelled?.Invoke();
        }
        else if (e.Key == Key.Enter && _selectionDip is not null)
        {
            e.Handled = true;
            Confirm(_defaultAutoStart);
        }
    }

    private void Confirm(bool autoStart)
    {
        if (_selectionDip is not Rect r) return;
        var (px, py, pw, ph) = RegionMath.NormalizeRect(
            r.X * _dpiX, r.Y * _dpiY, r.Width * _dpiX, r.Height * _dpiY,
            _monitor.Width, _monitor.Height, RegionMath.MinRegionSize);

        var region = new RegionRect
        {
            X = px,
            Y = py,
            Width = RegionMath.MakeEven(pw),
            Height = RegionMath.MakeEven(ph),
            MonitorId = _monitor.DeviceName,
            MonitorLeft = _monitor.Left,
            MonitorTop = _monitor.Top,
            MonitorWidth = _monitor.Width,
            MonitorHeight = _monitor.Height,
            ScaleFactor = _monitor.ScaleFactor,
        };
        RegionConfirmed?.Invoke(region, autoStart);
    }
}
