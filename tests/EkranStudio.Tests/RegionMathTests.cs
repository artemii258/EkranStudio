using EkranStudio.Core.Models;
using EkranStudio.Core.Utils;
using Xunit;

namespace EkranStudio.Tests;

public class RegionMathTests
{
    [Fact]
    public void MakeEven_RoundsOddValuesDownToEven()
    {
        Assert.Equal(1280, RegionMath.MakeEven(1280));
        Assert.Equal(1280, RegionMath.MakeEven(1281));
        Assert.Equal(882, RegionMath.MakeEven(883));
        Assert.Equal(2, RegionMath.MakeEven(1));
    }

    [Fact]
    public void NormalizeRect_HandlesNegativeDragAndClamps()
    {
        var r = RegionMath.NormalizeRect(500, 400, -200, -150, 1920, 1080);
        Assert.Equal((300, 250, 200, 150), r);

        var clamped = RegionMath.NormalizeRect(1910, 1070, 20, 20, 1920, 1080);
        Assert.Equal(64, clamped.Width);
        Assert.Equal(64, clamped.Height);
        Assert.Equal(1920 - 64, clamped.X);
        Assert.Equal(1080 - 64, clamped.Y);
    }

    [Fact]
    public void ToPhysicalCrop_EnforcesEvenDimensionsAndHiDpiMapping()
    {
        var region = new RegionRect
        {
            X = 100,
            Y = 50,
            Width = 641,
            Height = 361,
            MonitorWidth = 1280,
            MonitorHeight = 720,
        };

        var crop = RegionMath.ToPhysicalCrop(region, 1920, 1080);
        Assert.Equal(150, crop.X);
        Assert.Equal(75, crop.Y);
        Assert.Equal(0, crop.Width % 2);
        Assert.Equal(0, crop.Height % 2);
        Assert.Equal(962, crop.Width);
        Assert.Equal(542, crop.Height);
    }

    [Fact]
    public void ResizeAnchoredRect_KeepsOppositeEdgeAnchoredAtMinSize()
    {
        // Drag west edge far past right edge -> width clamps to 48, right edge stays at 300
        var w = RegionMath.ResizeAnchoredRect(100, 100, 200, 150, "w", 500, 0, 1920, 1080, 48);
        Assert.Equal(48, w.Width);
        Assert.Equal(300, w.X + w.Width);
        Assert.Equal(100, w.Y);
        Assert.Equal(150, w.Height);

        // Drag north edge far past bottom edge -> height clamps to 48, bottom edge stays at 250
        var n = RegionMath.ResizeAnchoredRect(100, 100, 200, 150, "n", 0, 500, 1920, 1080, 48);
        Assert.Equal(48, n.Height);
        Assert.Equal(250, n.Y + n.Height);
        Assert.Equal(100, n.X);
        Assert.Equal(200, n.Width);

        // Drag east and south edges inward -> left/top stay anchored at (100, 100)
        var se = RegionMath.ResizeAnchoredRect(100, 100, 200, 150, "se", -500, -500, 1920, 1080, 48);
        Assert.Equal((100.0, 100.0, 48.0, 48.0), se);

        // Drag north-west past (0, 0) -> clamps to (0, 0) without moving right/bottom edges
        var nw = RegionMath.ResizeAnchoredRect(100, 100, 200, 150, "nw", -500, -500, 1920, 1080, 48);
        Assert.Equal(0, nw.X);
        Assert.Equal(0, nw.Y);
        Assert.Equal(300, nw.X + nw.Width);
        Assert.Equal(250, nw.Y + nw.Height);
    }

    [Fact]
    public void ToBorderBounds_ExpandsStrictlyOutsideCapturedRegion()
    {
        var region = new RegionRect
        {
            X = 100, Y = 200, Width = 800, Height = 600,
            MonitorLeft = 1920, MonitorTop = 0,
        };
        Assert.Equal((2018, 198, 804, 604), RegionMath.ToBorderBounds(region, 2));
    }
}
