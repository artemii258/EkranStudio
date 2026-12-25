using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using EkranStudio.App.Services;
using EkranStudio.Core.Utils;

namespace EkranStudio.App.Windows;

public partial class CountdownWindow : Window
{
    private readonly DispatcherTimer _ringTimer;
    private readonly Stopwatch _stepSw = new();
    private double _stepDurationMs = 1000;

    public CountdownWindow()
    {
        InitializeComponent();
        _ringTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _ringTimer.Tick += (_, _) => UpdateRing();
    }

    public void PositionCenteredIn(int areaLeft, int areaTop, int areaWidth, int areaHeight)
    {
        double scale = Win32WindowUtils.GetDpiScaleForPoint(areaLeft + areaWidth / 2, areaTop + areaHeight / 2);
        int pw = (int)Math.Ceiling(240 * scale);
        int ph = (int)Math.Ceiling(200 * scale);
        int x = areaLeft + (areaWidth - pw) / 2;
        int y = areaTop + (areaHeight - ph) / 2;

        // Apply click-through + WDA_EXCLUDEFROMCAPTURE BEFORE Show() so it never flashes in capture for 1 frame!
        Win32WindowUtils.MakeClickThroughOverlay(this, excludeFromCapture: true);
        Win32WindowUtils.SetBoundsPhysical(this, x, y, pw, ph);
        if (!IsVisible)
        {
            Show();
        }
        // Re-apply display affinity AFTER Show() so WPF's layered DWM surface honors WDA_EXCLUDEFROMCAPTURE on Win 10
        OsCompat.TrySetExcludeFromCapture(Win32WindowUtils.GetHandle(this), true);
        Win32WindowUtils.SetBoundsPhysical(this, x, y, pw, ph);
        Win32WindowUtils.SetTopMostNoActivate(this);
    }

    public void ShowDigit(int value, int durationMs = 1000)
    {
        CountCard.Visibility = Visibility.Visible;
        StartedPill.Visibility = Visibility.Collapsed;
        DigitText.FontSize = 48;
        DigitText.Text = value.ToString();
        SubtitleText.Text = "Старт через...";
        _stepDurationMs = Math.Max(100, durationMs);
        _stepSw.Restart();
        DrawArc(1.0);
        _ringTimer.Start();
        Win32WindowUtils.SetTopMostNoActivate(this);
    }

    public void ShowPreparing()
    {
        _ringTimer.Stop();
        CountCard.Visibility = Visibility.Visible;
        StartedPill.Visibility = Visibility.Collapsed;
        DigitText.FontSize = 26;
        DigitText.Text = "…";
        SubtitleText.Text = "Подготовка...";
        DrawArc(1.0);
        Win32WindowUtils.SetTopMostNoActivate(this);
    }

    public void CloseSafely()
    {
        _ringTimer.Stop();
        _stepSw.Reset();
        if (IsVisible) Hide();
    }

    private void UpdateRing()
    {
        double elapsed = _stepSw.Elapsed.TotalMilliseconds;
        double fraction = Math.Clamp(1.0 - elapsed / _stepDurationMs, 0.0, 1.0);
        DrawArc(fraction);
        if (fraction <= 0.0) _ringTimer.Stop();
    }

    private void DrawArc(double fraction)
    {
        const double cx = 48.0, cy = 48.0, r = 46.25;
        if (fraction <= 0.002)
        {
            ProgressArc.Data = Geometry.Empty;
            return;
        }
        if (fraction >= 0.999)
        {
            ProgressArc.Data = new EllipseGeometry(new Point(cx, cy), r, r);
            return;
        }

        double angleRad = (fraction * 360.0 - 90.0) * Math.PI / 180.0;
        double startX = cx;
        double startY = cy - r;
        double endX = cx + r * Math.Cos(angleRad);
        double endY = cy + r * Math.Sin(angleRad);
        bool isLargeArc = fraction > 0.5;

        var fig = new PathFigure { StartPoint = new Point(startX, startY), IsClosed = false };
        fig.Segments.Add(new ArcSegment
        {
            Point = new Point(endX, endY),
            Size = new Size(r, r),
            SweepDirection = SweepDirection.Clockwise,
            IsLargeArc = isLargeArc,
        });
        ProgressArc.Data = new PathGeometry([fig]);
    }
}
