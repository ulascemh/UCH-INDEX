using System.Globalization;

namespace UchArchiver.Core.Media;

/// <summary>Builds JPEG thumbnails with ffmpeg: a 4×6 frame sheet for videos, a scaled cover for manga.</summary>
public static class Thumbnails
{
    public const int Columns = 4;
    public const int Rows = 6;
    public const int FrameWidth = 320;
    public const int CoverMaxWidth = 480;
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(120);

    /// <summary>24 frames at even intervals, tiled 4 columns × 6 rows, like Media Player Classic's thumbnails.</summary>
    public static Task<byte[]> VideoSheetAsync(string ffmpegExe, string file, double durationSeconds, CancellationToken ct)
    {
        const int count = Columns * Rows;
        var args = new List<string> { "-hide_banner", "-loglevel", "error" };
        var filter = new System.Text.StringBuilder();
        for (var i = 0; i < count; i++)
        {
            var t = Math.Max(0, durationSeconds) * (i + 0.5) / count;
            args.AddRange(["-ss", t.ToString("0.###", CultureInfo.InvariantCulture), "-i", file]);
            filter.Append(CultureInfo.InvariantCulture, $"[{i}:v]trim=end_frame=1,setpts=PTS-STARTPTS,scale={FrameWidth}:-2,setsar=1[v{i}];");
        }
        for (var i = 0; i < count; i++) filter.Append(CultureInfo.InvariantCulture, $"[v{i}]");
        filter.Append(CultureInfo.InvariantCulture, $"concat=n={count}:v=1:a=0,tile={Columns}x{Rows}[out]");
        args.AddRange(["-filter_complex", filter.ToString(), "-map", "[out]", "-frames:v", "1",
            "-c:v", "mjpeg", "-q:v", "4", "-f", "image2", "pipe:1"]);
        return RunJpegAsync(ffmpegExe, args, ct);
    }

    /// <summary>The cover image as a JPEG at most 480 pixels wide.</summary>
    public static Task<byte[]> CoverAsync(string ffmpegExe, string imageFile, CancellationToken ct) =>
        RunJpegAsync(ffmpegExe,
            ["-hide_banner", "-loglevel", "error", "-i", imageFile, "-vf", $"scale='min({CoverMaxWidth},iw)':-2",
             "-frames:v", "1", "-c:v", "mjpeg", "-q:v", "4", "-f", "image2", "pipe:1"], ct);

    private static async Task<byte[]> RunJpegAsync(string exe, IReadOnlyList<string> args, CancellationToken ct)
    {
        var bytes = await FfmpegRunner.RunAsync(exe, args, Timeout, ct);
        if (bytes.Length < 2 || bytes[0] != 0xFF || bytes[1] != 0xD8)
            throw new InvalidOperationException("ffmpeg produced no image.");
        return bytes;
    }
}
