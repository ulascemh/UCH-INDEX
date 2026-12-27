using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using UchArchiver.App.ViewModels;
using UchArchiver.App.Views;

namespace UchArchiver.App.Tests;

public class ImageViewerTests
{
    internal static byte[] Jpeg(int w, int h)
    {
        var pixels = new byte[w * 3 * h];
        for (var i = 0; i < pixels.Length; i++) pixels[i] = (byte)(i / 3 % w * 255 / w);
        var encoder = new JpegBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(w, h, 300, 300, PixelFormats.Bgr24, null, pixels, w * 3)));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    private static ImageViewerViewModel Viewer(int index, Func<long, byte[]?> load) =>
        new([new(1, "a.mp4"), new(2, "b.mp4"), new(3, "c.mp4")], index, load);

    [Fact]
    public async Task ShowsFullResolution()
    {
        var vm = Viewer(1, id => Jpeg(100 * (int)id, 1500));
        Assert.True(vm.IsLoading);
        await vm.Loading;
        Assert.False(vm.IsLoading);
        Assert.Equal((200, 1500), (vm.Image!.PixelWidth, vm.Image.PixelHeight));
        Assert.True(vm.Image.IsFrozen);
        Assert.Equal("b.mp4", vm.Name);
        Assert.Equal("2 / 3", vm.Position);
        Assert.Null(vm.Message);
    }

    [Fact]
    public async Task Navigation_StopsAtBothEnds()
    {
        var vm = Viewer(1, _ => Jpeg(4, 4));
        vm.NextCommand.Execute(null);
        Assert.Equal("c.mp4", vm.Name);
        Assert.False(vm.NextCommand.CanExecute(null));
        vm.NextCommand.Execute(null);
        Assert.Equal("c.mp4", vm.Name);
        vm.PreviousCommand.Execute(null);
        vm.PreviousCommand.Execute(null);
        Assert.Equal("a.mp4", vm.Name);
        Assert.False(vm.PreviousCommand.CanExecute(null));
        await vm.Loading;
    }

    [Fact]
    public async Task SlowEarlierPicture_DoesNotReplaceTheCurrentOne()
    {
        using var gate = new ManualResetEventSlim();
        using var started = new ManualResetEventSlim();
        var vm = Viewer(0, id => { if (id == 1) { started.Set(); gate.Wait(); } return Jpeg((int)id * 10, 10); });
        var first = vm.Loading;
        Assert.True(started.Wait(TimeSpan.FromSeconds(10)));
        vm.NextCommand.Execute(null);
        await vm.Loading;
        gate.Set();
        await first;
        Assert.Equal(20, vm.Image!.PixelWidth);
        Assert.False(vm.IsLoading);
    }

    [Fact]
    public async Task LeavingAndComingBack_OldLoadDoesNotTouchTheNewOne()
    {
        using var gate = new ManualResetEventSlim();
        using var started = new ManualResetEventSlim();
        var calls = 0;
        var vm = Viewer(0, id =>
        {
            if (id != 1 || Interlocked.Increment(ref calls) > 1) return Jpeg(10, 10);
            started.Set();
            gate.Wait();
            return null;
        });
        var first = vm.Loading;
        Assert.True(started.Wait(TimeSpan.FromSeconds(10)));
        vm.NextCommand.Execute(null);
        vm.PreviousCommand.Execute(null);
        await vm.Loading;
        var shown = vm.Image;
        gate.Set();
        await first;
        Assert.NotNull(shown);
        Assert.Same(shown, vm.Image);
        Assert.Null(vm.Message);
    }

    [Fact]
    public async Task UnreadablePicture_ShowsMessage_AndNavigationStillWorks()
    {
        var vm = Viewer(0, id => id switch { 1 => [1, 2, 3], 2 => throw new IOException("disk"), _ => Jpeg(5, 5) });
        await vm.Loading;
        Assert.Null(vm.Image);
        Assert.Equal("This picture could not be opened.", vm.Message);
        vm.NextCommand.Execute(null);
        await vm.Loading;
        Assert.Equal("This picture could not be opened.", vm.Message);
        vm.NextCommand.Execute(null);
        await vm.Loading;
        Assert.NotNull(vm.Image);
        Assert.Null(vm.Message);
    }

    [Fact]
    public void Window_FitsZoomsNavigatesAndCloses() => OnSta(() =>
    {
        var window = new ImageViewerWindow(Viewer(0, id => Jpeg(id == 1 ? 3000 : 1500, 3000)));
        Assert.True(window.ShowInTaskbar);
        window.Show();
        Wait(() => window.Zoom.Scale > 0 && window.Picture.Source is not null);
        // Embedded 300 dpi must not matter: the picture is laid out by its pixels.
        var dpi = VisualTreeHelper.GetDpi(window).DpiScaleX;
        Assert.Equal(3000 / dpi, window.Picture.Width, 3);
        var fitted = window.Zoom.Scale;
        Assert.Equal(Math.Min(window.Viewport.ActualWidth, window.Viewport.ActualHeight) / (3000 / dpi), fitted, 6);

        window.Viewport.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, 120) { RoutedEvent = UIElement.MouseWheelEvent });
        Assert.True(window.Zoom.Scale > fitted);
        Assert.Equal(window.Zoom.Scale, ((MatrixTransform)window.Picture.RenderTransform).Matrix.M11, 6);

        Press(window, Key.Right);
        Wait(() => window.Picture.Source is BitmapSource { PixelWidth: 1500 });
        Assert.Equal(1500 / dpi, window.Picture.Width, 3);

        var closed = false;
        window.Closed += (_, _) => closed = true;
        Press(window, Key.Escape);
        Assert.True(closed);
    });

    internal static void Press(Window w, Key key) =>
        w.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(w)!, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });

    internal static void Wait(Func<bool> until)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!until())
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out");
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Thread.Sleep(5);
        }
    }

    internal static void OnSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            try { action(); } catch (Exception ex) { error = ex; }
            Dispatcher.CurrentDispatcher.InvokeShutdown();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) ExceptionDispatchInfo.Throw(error);
    }
}
