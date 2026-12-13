namespace UchArchiver.Core.Archive;

/// <summary>A process to start: executable plus arguments (passed individually, never concatenated).</summary>
public sealed record LaunchSpec(string FileName, IReadOnlyList<string> Arguments);

/// <summary>Builds launch arguments for 7-Zip's GUI tools.</summary>
public static class SevenZipGui
{
    /// <summary>Extract with 7zG: shows 7-Zip's progress window, no password prompt; 7-Zip asks before overwriting.</summary>
    public static LaunchSpec Extract(string gExe, string firstVolume, string password, string outputDir) =>
        new(gExe, ["x", $"-p{password}", $"-o{outputDir}", firstVolume]);

    /// <summary>Open in 7-Zip File Manager (it has no password switch; the caller puts the password on the clipboard).</summary>
    public static LaunchSpec Open(string fmExe, string firstVolume) => new(fmExe, [firstVolume]);
}
