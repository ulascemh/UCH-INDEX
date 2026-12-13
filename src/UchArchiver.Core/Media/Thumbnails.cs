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

    /// <summary>
    /// 24 frames at even intervals, tiled 4 columns × 6 rows, like Media Player Classic's thumbnails.
    /// Frames are grabbed one at a time (one decoder in memory, even for 4K), corrected for non-square pixels,
    /// then tiled in a second pass. Frames that cannot be grabbed are skipped.
    /// </summary>
    public static async Task<byte[]> VideoSheetAsync(string ffmpegExe, string file, double durationSeconds, CancellationToken ct)
    {
        const int count = Columns * Rows;
        var dir = Directory.CreateTempSubdirectory("uch-thumbs-").FullName;
        try
        {
            var grabbed = 0;
            for (var i = 0; i < count; i++)
            {
                var t = Math.Max(0, durationSeconds) * (i + 0.5) / count;
                try
                {
                    var frame = await FfmpegRunner.RunAsync(ffmpegExe,
                        ["-hide_banner", "-loglevel", "error", "-ss", t.ToString("0.###", CultureInfo.InvariantCulture), "-i", file,
                         "-frames:v", "1", "-an", "-sn",
                         "-vf", $"scale='trunc(iw*sar/2)*2':ih,setsar=1,scale={FrameWidth}:-2",
                         "-c:v", "bmp", "-f", "image2", "pipe:1"], Timeout, ct);
                    if (frame.Length == 0) continue;
                    await File.WriteAllBytesAsync(Path.Combine(dir, $"f{grabbed:00}.bmp"), frame, ct);
                    grabbed++;
                }
                catch (InvalidOperationException)
                {
                    // e.g. a seek past the last frame: leave this tile out.
                }
            }
            if (grabbed == 0) throw new InvalidOperationException("ffmpeg could not read any frame.");

            return await RunJpegAsync(ffmpegExe,
                ["-hide_banner", "-loglevel", "error", "-framerate", "1", "-i", Path.Combine(dir, "f%02d.bmp"),
                 "-vf", $"tile={Columns}x{Rows}", "-frames:v", "1", "-c:v", "mjpeg", "-q:v", "4", "-f", "image2", "pipe:1"], ct);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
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
