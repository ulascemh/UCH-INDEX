namespace UchArchiver.Core.Archive;

/// <summary>Locates the bundled third-party tools in the "tools" folder next to the executable.</summary>
public static class ToolPaths
{
    public static string ToolsDir(string? baseDir = null) =>
        Path.Combine(baseDir ?? AppContext.BaseDirectory, "tools");

    public static string SevenZipExe(string? baseDir = null) => Tool("7z.exe", baseDir);

    /// <summary>7-Zip's GUI extractor (progress window, accepts -p).</summary>
    public static string SevenZipGuiExe(string? baseDir = null) => Tool("7zG.exe", baseDir);

    /// <summary>7-Zip File Manager.</summary>
    public static string SevenZipFmExe(string? baseDir = null) => Tool("7zFM.exe", baseDir);

    public static string FfmpegExe(string? baseDir = null) => Tool("ffmpeg.exe", baseDir);

    public static string FfprobeExe(string? baseDir = null) => Tool("ffprobe.exe", baseDir);

    private static string Tool(string name, string? baseDir)
    {
        var path = Path.Combine(ToolsDir(baseDir), name);
        return File.Exists(path) ? path : throw new FileNotFoundException($"{name} was not found at {path}.", path);
    }
}
