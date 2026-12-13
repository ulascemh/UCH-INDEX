namespace UchArchiver.Core.Archive;

/// <summary>Locates the bundled third-party tools in the "tools" folder next to the executable.</summary>
public static class ToolPaths
{
    public static string ToolsDir(string? baseDir = null) =>
        Path.Combine(baseDir ?? AppContext.BaseDirectory, "tools");

    public static string SevenZipExe(string? baseDir = null)
    {
        var path = Path.Combine(ToolsDir(baseDir), "7z.exe");
        return File.Exists(path) ? path : throw new FileNotFoundException($"7-Zip was not found at {path}.", path);
    }
}
