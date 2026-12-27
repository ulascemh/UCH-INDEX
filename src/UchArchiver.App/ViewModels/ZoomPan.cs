namespace UchArchiver.App.ViewModels;

/// <summary>
/// Where a picture sits in its viewport. Scale 1 is actual size; X and Y are the viewport position of the picture's
/// top-left corner. The picture can be zoomed from fitted to 8× and never leaves the viewport.
/// </summary>
public sealed class ZoomPan
{
    public const double MaxZoom = 8;

    private double _viewW, _viewH, _imageW, _imageH;
    private bool _fitted = true;

    public double Scale { get; private set; } = 1;
    public double X { get; private set; }
    public double Y { get; private set; }

    private bool Ready => _viewW > 0 && _viewH > 0 && _imageW > 0 && _imageH > 0;
    private double FitScale => Math.Min(_viewW / _imageW, _viewH / _imageH);

    /// <summary>A fitted picture stays fitted; a zoomed one keeps its zoom.</summary>
    public void SetViewport(double width, double height)
    {
        (_viewW, _viewH) = (width, height);
        if (_fitted) Fit(); else Apply(Scale, X, Y);
    }

    /// <summary>Shows a new picture, fitted.</summary>
    public void SetImage(double width, double height)
    {
        (_imageW, _imageH) = (width, height);
        Fit();
    }

    public void Fit()
    {
        _fitted = true;
        if (Ready) Apply(FitScale, 0, 0);
    }

    /// <summary>Zooms while keeping the picture point under (x, y) in place.</summary>
    public void ZoomAt(double factor, double x, double y)
    {
        if (Ready) ScaleAt(Scale * factor, x, y);
    }

    public void Pan(double dx, double dy)
    {
        if (Ready) Apply(Scale, X + dx, Y + dy);
    }

    /// <summary>Switches between fitted and actual size at (x, y).</summary>
    public void ToggleActual(double x, double y)
    {
        if (!Ready) return;
        if (_fitted) ScaleAt(1, x, y); else Fit();
    }

    private void ScaleAt(double scale, double x, double y)
    {
        // Pictures smaller than the viewport are enlarged to fit, so their actual size is the lower limit.
        var min = Math.Min(FitScale, 1);
        scale = Math.Clamp(scale, min, Math.Max(MaxZoom, FitScale));
        var ratio = scale / Scale;
        _fitted = scale == FitScale;
        Apply(scale, x - (x - X) * ratio, y - (y - Y) * ratio);
    }

    private void Apply(double scale, double x, double y)
    {
        Scale = scale;
        X = Place(x, _imageW * scale, _viewW);
        Y = Place(y, _imageH * scale, _viewH);
    }

    /// <summary>Centered when it is smaller than the viewport, else covering it.</summary>
    private static double Place(double offset, double size, double view) =>
        size <= view ? (view - size) / 2 : Math.Clamp(offset, view - size, 0);
}
