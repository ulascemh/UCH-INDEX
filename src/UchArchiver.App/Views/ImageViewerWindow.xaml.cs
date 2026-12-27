using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using UchArchiver.App.ViewModels;

namespace UchArchiver.App.Views;

/// <summary>Shows a stored picture large, with zoom and pan.</summary>
public partial class ImageViewerWindow : Window
{
    private readonly ImageViewerViewModel _vm;
    private Point? _dragFrom;
    private bool _pressedHere;

    public ImageViewerWindow(ImageViewerViewModel vm)
    {
        InitializeComponent();
        DataContext = _vm = vm;
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ImageViewerViewModel.Image)) ShowImage(); };
        Loaded += (_, _) => ShowImage();
    }

    internal ZoomPan Zoom { get; } = new();

    /// <summary>Lays the picture out by its pixels, one per screen pixel at actual size, whatever dpi the file claims.</summary>
    private void ShowImage()
    {
        if (_vm.Image is not { } image) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        Picture.Width = image.PixelWidth / dpi.DpiScaleX;
        Picture.Height = image.PixelHeight / dpi.DpiScaleY;
        Zoom.SetImage(Picture.Width, Picture.Height);
        Place();
    }

    private void Place()
    {
        Picture.RenderTransform = new MatrixTransform(Zoom.Scale, 0, 0, Zoom.Scale, Zoom.X, Zoom.Y);
        // Magnified past actual size, a cheaper filter looks the same and keeps dragging smooth.
        RenderOptions.SetBitmapScalingMode(Picture, Zoom.Scale > 1 ? BitmapScalingMode.Linear : BitmapScalingMode.HighQuality);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        ShowImage();
    }

    private void OnViewportSize(object sender, SizeChangedEventArgs e)
    {
        Zoom.SetViewport(e.NewSize.Width, e.NewSize.Height);
        Place();
    }

    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        var at = e.GetPosition(Viewport);
        Zoom.ZoomAt(Math.Pow(1.25, e.Delta / 120.0), at.X, at.Y);
        Place();
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        var at = e.GetPosition(Viewport);
        // The second click of a double-click on the thumbnail lands here: only count clicks that began in the viewer.
        var pressedBefore = _pressedHere;
        _pressedHere = true;
        if (e.ClickCount == 2 && pressedBefore)
        {
            Zoom.ToggleActual(at.X, at.Y);
            Place();
            return;
        }
        if (!Viewport.CaptureMouse()) return;
        _dragFrom = at;
        Viewport.Cursor = Cursors.SizeAll;
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragFrom is not { } from) return;
        var at = e.GetPosition(Viewport);
        _dragFrom = at;
        Zoom.Pan(at.X - from.X, at.Y - from.Y);
        Place();
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e) => Viewport.ReleaseMouseCapture();

    private void OnLostCapture(object sender, MouseEventArgs e)
    {
        _dragFrom = null;
        Viewport.Cursor = null;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: Close(); break;
            case Key.Right: _vm.NextCommand.Execute(null); break;
            case Key.Left: _vm.PreviousCommand.Execute(null); break;
            default: return;
        }
        e.Handled = true;
    }
}
