using System.Text.RegularExpressions;

namespace UchArchiver.Core.Archive;

/// <summary>Archive file naming: NNNNN.001, NNNNN.002, ...</summary>
public static partial class ArchiveName
{
    public const int Max = 99999;

    public static string Base(int number)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(number, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(number, Max);
        return number.ToString("D5");
    }

    public static string FirstVolume(int number) => Base(number) + ".001";

    public static bool TryParseFirstVolume(string fileName, out int number)
    {
        number = 0;
        var m = FirstVolumeRegex().Match(fileName);
        if (!m.Success) return false;
        var n = int.Parse(m.Groups[1].Value);
        if (n < 1) return false;
        number = n;
        return true;
    }

    /// <summary>The number of any archive part, also one 7-Zip has not finished ("NNNNN.NNN.tmp").</summary>
    public static bool TryParsePart(string fileName, out int number)
    {
        number = PartialRegex().IsMatch(fileName) ? int.Parse(fileName.AsSpan(0, 5)) : 0;
        return number > 0;
    }

    /// <summary>Full paths of all volumes of the given archive in root (empty if root is missing).</summary>
    public static IEnumerable<string> ExistingVolumes(string root, int number)
    {
        if (!Directory.Exists(root)) return [];
        var prefix = Base(number) + ".";
        return Directory.EnumerateFiles(root, prefix + "???")
            .Where(p => VolumeRegex().IsMatch(Path.GetFileName(p)) && Path.GetFileName(p).StartsWith(prefix, StringComparison.Ordinal))
            .ToList();
    }

    /// <summary>Volumes plus 7-Zip's in-progress "NNNNN.NNN.tmp" files: everything to remove after a failed run.</summary>
    public static IEnumerable<string> PartialFiles(string root, int number)
    {
        if (!Directory.Exists(root)) return [];
        var prefix = Base(number) + ".";
        return Directory.EnumerateFiles(root, prefix + "*")
            .Where(p => PartialRegex().IsMatch(Path.GetFileName(p)) && Path.GetFileName(p).StartsWith(prefix, StringComparison.Ordinal))
            .ToList();
    }

    [GeneratedRegex(@"^\d{5}\.\d{3}(\.tmp)?$")]
    private static partial Regex PartialRegex();

    [GeneratedRegex(@"^(\d{5})\.001$")]
    private static partial Regex FirstVolumeRegex();

    [GeneratedRegex(@"^\d{5}\.\d{3}$")]
    private static partial Regex VolumeRegex();
}
