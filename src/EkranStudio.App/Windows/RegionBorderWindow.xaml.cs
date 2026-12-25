using System;
using System.Windows;
using System.Windows.Media;
using EkranStudio.App.Services;
using EkranStudio.Core.Models;
using EkranStudio.Core.Utils;

namespace EkranStudio.App.Windows;

public partial class RegionBorderWindow : Window
{
    public RegionBorderWindow()
    {
        InitializeComponent();
    }

    public void ShowForRegion(RegionRect region, bool paused)
    {
        // Keep physical border strictly outside the recorded crop across all DPI scales (100%..200%+)
        int physThickness = Math.Max(3, (int)Math.Ceiling(3 * Math.Max(1.0, region.ScaleFactor)));
        var (left, top, width, height) = RegionMath.ToBorderBounds(region, physThickness);
        SetPaused(paused);
        Win32WindowUtils.MakeClickThroughOverlay(this, excludeFromCapture: true);
        Win32WindowUtils.SetBoundsPhysical(this, left, top, width, height);
        if (!IsVisible) Show();
        OsCompat.TrySetExcludeFromCapture(Win32WindowUtils.GetHandle(this), true);
        Win32WindowUtils.SetBoundsPhysical(this, left, top, width, height);
        Win32WindowUtils.SetTopMostNoActivate(this);
    }

    public void SetPaused(bool paused)
    {
        var key = paused ? "WarnBrush" : "RecBrush";
        var brush = (Brush)Application.Current.Resources[key];
        FrameBorder.BorderBrush = Brushes.Transparent;
        DashedRect.Stroke = brush;
    }
}
