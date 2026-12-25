using System;
using System.Windows;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using EkranStudio.App.Services;

namespace EkranStudio.App.Windows;

public partial class KeystrokeHudWindow : Window
{
    private readonly DispatcherTimer _hideTimer;
    private int _areaLeft;
    private int _areaTop;
    private int _areaWidth;
    private int _areaHeight;

    public KeystrokeHudWindow()
    {
        InitializeComponent();
        _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1300) };
        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            FadeTo(0.0, 220);
        };
    }

    public void PositionInArea(int areaLeft, int areaTop, int areaWidth, int areaHeight)
    {
        _areaLeft = areaLeft;
        _areaTop = areaTop;
        _areaWidth = areaWidth;
        _areaHeight = areaHeight;
        KeyText.Text = string.Empty;
        PillBorder.Opacity = 0;

        // Explicitly NOT excluded from capture so pressed shortcuts appear in the recorded video!
        Win32WindowUtils.MakeClickThroughOverlay(this, excludeFromCapture: false);
        if (!IsVisible)
        {
            Show();
        }
        Reposition();
    }

    public void ShowKeystroke(string label)
    {
        if (string.IsNullOrEmpty(label)) return;
        KeyText.Text = label;
        if (!IsVisible)
        {
            Win32WindowUtils.MakeClickThroughOverlay(this, excludeFromCapture: false);
            Show();
        }
        Reposition();

        PillBorder.BeginAnimation(OpacityProperty, null);
        PillBorder.Opacity = 1.0;

        _hideTimer.Stop();
        _hideTimer.Start();
    }

    public void HideHud()
    {
        _hideTimer.Stop();
        PillBorder.BeginAnimation(OpacityProperty, null);
        PillBorder.Opacity = 0;
        Hide();
    }

    private void Reposition()
    {
        // Measure PillBorder directly because Win32 MoveWindow disables automatic SizeToContent updates
        PillBorder.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Size desired = PillBorder.DesiredSize;
        double scale = Win32WindowUtils.GetDpiScaleForPoint(_areaLeft + _areaWidth / 2, _areaTop + _areaHeight / 2);
        int pw = Math.Max((int)Math.Ceiling(44 * scale), (int)Math.Ceiling(desired.Width * scale) + 2);
        int ph = Math.Max((int)Math.Ceiling(32 * scale), (int)Math.Ceiling(desired.Height * scale) + 2);

        int x = _areaLeft + (int)Math.Round(24 * scale);
        int y = _areaTop + _areaHeight - ph - (int)Math.Round(68 * scale);
        Win32WindowUtils.SetBoundsPhysical(this, x, y, pw, ph);
    }

    private void FadeTo(double opacity, int durationMs)
    {
        var anim = new DoubleAnimation(opacity, TimeSpan.FromMilliseconds(durationMs))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        PillBorder.BeginAnimation(OpacityProperty, anim);
    }
}
