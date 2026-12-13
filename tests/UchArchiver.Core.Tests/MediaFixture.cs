using System.Diagnostics;
using UchArchiver.Core.Archive;

namespace UchArchiver.Core.Tests;

/// <summary>Generates a 10 s 320x240 25 fps test clip and an 800x1200 cover image once per test class.</summary>
public sealed class MediaFixture : IDisposable
{
    private readonly TempDir _dir = new();

    public MediaFixture()
    {
        Clip = Path.Combine(_dir.Path, "clip.mp4");
        Cover = Path.Combine(_dir.Path, "cover.png");
        Anamorphic = Path.Combine(_dir.Path, "dvd.mp4");
        LongAudio = Path.Combine(_dir.Path, "longaudio.mp4");
        Ffmpeg(["-f", "lavfi", "-i", "testsrc=duration=2:size=160x120:rate=25", "-f", "lavfi", "-i", "sine=duration=6",
            "-pix_fmt", "yuv420p", "-c:a", "aac", LongAudio]);
        Ffmpeg(["-f", "lavfi", "-i", "testsrc=duration=4:size=720x480:rate=25", "-vf", "setsar=32/27", "-pix_fmt", "yuv420p", Anamorphic]);
        Ffmpeg(["-f", "lavfi", "-i", "testsrc=duration=10:size=320x240:rate=25", "-pix_fmt", "yuv420p", Clip]);
        Ffmpeg(["-f", "lavfi", "-i", "color=red:size=800x1200", "-frames:v", "1", Cover]);
    }

    public string Clip { get; }
    public string Cover { get; }

    /// <summary>2 s of video, 6 s of audio.</summary>
    public string LongAudio { get; }

    /// <summary>720x480 with SAR 32:27: displays as 16:9.</summary>
    public string Anamorphic { get; }

    public static void Ffmpeg(IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(ToolPaths.FfmpegExe()) { UseShellExecute = false, RedirectStandardError = true };
        foreach (var a in (string[])["-hide_banner", "-loglevel", "error", "-y", .. args]) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException(err);
    }

    /// <summary>Width and height of an image or video, via ffprobe.</summary>
    public static (int W, int H) Size(string file)
    {
        var psi = new ProcessStartInfo(ToolPaths.FfprobeExe()) { UseShellExecute = false, RedirectStandardOutput = true };
        foreach (var a in (string[])["-v", "error", "-show_entries", "stream=width,height", "-of", "csv=p=0", file]) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var parts = p.StandardOutput.ReadToEnd().Trim().Split(',');
        p.WaitForExit();
        return (int.Parse(parts[0]), int.Parse(parts[1]));
    }

    public void Dispose() => _dir.Dispose();
}
