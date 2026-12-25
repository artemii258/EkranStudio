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
