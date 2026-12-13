using System.Globalization;
using System.Windows.Data;
using System.Windows.Media.Imaging;

namespace UchArchiver.App.Views;

/// <summary>Turns JPEG/PNG bytes into a frozen bitmap (null for null or unreadable bytes).</summary>
public sealed class BytesToImageConverter : IValueConverter
{
    /// <summary>Thumbnails are shown at most this wide; decoding at this width keeps memory low.</summary>
    public const int DecodeWidth = 640;

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not byte[] { Length: > 0 } bytes) return null;
        try
        {
            var image = new BitmapImage();
            using var stream = new MemoryStream(bytes);
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = DecodeWidth;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is NotSupportedException or IOException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
