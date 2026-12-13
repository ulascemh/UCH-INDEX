using System.Globalization;

namespace UchArchiver.App.ViewModels;

public static class Format
{
    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB"];

    public static string Bytes(long bytes)
    {
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < Units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0 ? $"{bytes} B" : $"{value.ToString("0.##", CultureInfo.InvariantCulture)} {Units[unit]}";
    }

    /// <summary>"hh:mm:ss"; hours may exceed 24.</summary>
    public static string Duration(double seconds)
    {
        var total = (long)Math.Max(0, seconds);
        return $"{total / 3600:00}:{total % 3600 / 60:00}:{total % 60:00}";
    }
}
