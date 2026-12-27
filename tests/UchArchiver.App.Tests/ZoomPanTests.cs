using UchArchiver.App.ViewModels;

namespace UchArchiver.App.Tests;

public class ZoomPanTests
{
    private static ZoomPan Zoom(double viewW, double viewH, double imageW, double imageH)
    {
        var z = new ZoomPan();
        z.SetViewport(viewW, viewH);
        z.SetImage(imageW, imageH);
        return z;
    }

    [Fact]
    public void SetImage_FitsAndCenters()
    {
        var z = Zoom(1000, 500, 2000, 2000);
        Assert.Equal((0.25, 250, 0), (z.Scale, z.X, z.Y));
    }

    [Fact]
    public void SmallImage_IsEnlargedToFit() => Assert.Equal(2, Zoom(1000, 1000, 500, 500).Scale);

    [Fact]
    public void ZoomAt_KeepsThePointUnderTheCursor()
    {
        var z = Zoom(1000, 1000, 4000, 4000);
        var (ix, iy) = ((600 - z.X) / z.Scale, (300 - z.Y) / z.Scale);
        z.ZoomAt(2, 600, 300);
        Assert.Equal(0.5, z.Scale, 6);
        Assert.Equal(ix, (600 - z.X) / z.Scale, 6);
        Assert.Equal(iy, (300 - z.Y) / z.Scale, 6);
    }

    [Fact]
    public void ZoomAt_StaysBetweenFittedAndEightTimesActual()
    {
        var z = Zoom(1000, 1000, 4000, 4000);
        z.ZoomAt(0.01, 500, 500);
        Assert.Equal((0.25, 0, 0), (z.Scale, z.X, z.Y));
        z.ZoomAt(1000, 500, 500);
        Assert.Equal(8, z.Scale);
    }

    [Fact]
    public void Pan_CannotLoseThePicture()
    {
        var z = Zoom(1000, 1000, 2000, 2000);
        z.ToggleActual(500, 500);
        z.Pan(5000, -5000);
        Assert.Equal((0, -1000), (z.X, z.Y));
    }

    [Fact]
    public void Pan_FittedPicture_StaysCentered()
    {
        var z = Zoom(1000, 500, 2000, 2000);
        z.Pan(40, 40);
        Assert.Equal((250, 0), (z.X, z.Y));
    }

    [Fact]
    public void ToggleActual_SwitchesBetweenFittedAndActualSize()
    {
        var z = Zoom(1000, 1000, 4000, 4000);
        z.ToggleActual(0, 0);
        Assert.Equal((1, 0, 0), (z.Scale, z.X, z.Y));
        z.ToggleActual(0, 0);
        Assert.Equal(0.25, z.Scale);
    }

    [Fact]
    public void ViewportChange_KeepsFit_OrKeepsZoom()
    {
        var z = Zoom(1000, 1000, 4000, 4000);
        z.SetViewport(500, 500);
        Assert.Equal(0.125, z.Scale);
        z.ToggleActual(250, 250);
        z.SetViewport(800, 800);
        Assert.Equal(1, z.Scale);
    }

    [Fact]
    public void NoImageOrViewport_DoesNothing()
    {
        var z = new ZoomPan();
        z.ZoomAt(2, 1, 1);
        z.Pan(1, 1);
        z.ToggleActual(1, 1);
        z.SetImage(100, 100);
        Assert.True(double.IsFinite(z.Scale) && double.IsFinite(z.X) && double.IsFinite(z.Y));
    }
}
