using System.Windows.Media;
using System.Windows.Media.Imaging;
using UchArchiver.App.Services;
using UchArchiver.App.Views;

namespace UchArchiver.App.Tests;

public class ImageAndRecyclerTests
{
    [Fact]
    public void Converter_DecodesAtDisplayWidth()
    {
        var source = BitmapSource.Create(1280, 1440, 96, 96, PixelFormats.Bgr24, null, new byte[1280 * 3 * 1440], 1280 * 3);
        var encoder = new JpegBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        var image = (BitmapSource)new BytesToImageConverter().Convert(ms.ToArray(), typeof(ImageSource), null, null!)!;
        Assert.Equal(BytesToImageConverter.DecodeWidth, image.PixelWidth);
        Assert.Equal(640, BytesToImageConverter.DecodeWidth);
    }

    [Fact]
    public void Recycler_WarnsInsteadOfPermanentDelete()
    {
        // FOF_WANTNUKEWARNING: if a file cannot go to the Recycle Bin, Windows asks instead of deleting it for good.
        Assert.Equal(0x4000, ShellRecycler.Flags & 0x4000);
        Assert.Equal(0x40, ShellRecycler.Flags & 0x40);
    }
}
