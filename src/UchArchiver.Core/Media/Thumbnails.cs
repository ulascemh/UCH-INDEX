using System.Globalization;

namespace UchArchiver.Core.Media;

/// <summary>A small picture for lists and the full-quality one for the viewer, both JPEG.</summary>
public sealed record MediaImage(byte[] Preview, byte[] Full);

/// <summary>Builds JPEG thumbnails with ffmpeg: a 4×6 frame sheet for videos, the cover for manga.</summary>
public static class Thumbnails
{
    public const int Columns = 4;
    public const int Rows = 6;
    public const int FrameWidth = 320;

    /// <summary>Frames of the full sheet are at most this long on their longer side; smaller videos are not enlarged.</summary>
    public const int FullFrameMaxSide = 1280;
    public const int CoverMaxWidth = 480;
    private static readonly string FullFrameScale =
        $"'if(gte(iw,ih),trunc(min({FullFrameMaxSide},iw)/2)*2,-2)':'if(gte(iw,ih),-2,trunc(min({FullFrameMaxSide},ih)/2)*2)'";

    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(120);

    /// <summary>
    /// 24 frames at even intervals, tiled 4 columns × 6 rows, like Media Player Classic's thumbnails.
    /// Frames are grabbed one at a time (one decoder in memory, even for 4K), corrected for non-square pixels,
    /// then tiled in a second pass. Frames that cannot be grabbed are skipped.
    /// </summary>
    public static async Task<MediaImage> VideoSheetAsync(string ffmpegExe, string file, double durationSeconds, CancellationToken ct)
    {
        const int count = Columns * Rows;
        var dir = Directory.CreateTempSubdirectory("uch-thumbs-").FullName;
        try
        {
            var grabbed = 0;
            var scale = FullFrameScale;
            for (var i = 0; i < count; i++)
            {
                var t = Math.Max(0, durationSeconds) * (i + 0.5) / count;
                try
                {
                    var frame = await FfmpegRunner.RunAsync(ffmpegExe,
                        ["-hide_banner", "-loglevel", "error", "-ss", t.ToString("0.###", CultureInfo.InvariantCulture), "-i", file,
                         "-frames:v", "1", "-an", "-sn",
                         "-vf", $"scale='trunc(iw*sar/2)*2':ih,setsar=1,scale={scale}",
                         "-c:v", "bmp", "-f", "image2", "pipe:1"], Timeout, ct);
                    if (frame.Length == 0) continue;
                    await File.WriteAllBytesAsync(Path.Combine(dir, $"f{grabbed:00}.bmp"), frame, ct);
                    // All tiles must have one size, even when the video changes resolution partway through.
                    if (grabbed == 0)
                    {
                        var (w, h) = (BitConverter.ToInt32(frame, 18), Math.Abs(BitConverter.ToInt32(frame, 22)));
                        scale = $"{w}:{h}:force_original_aspect_ratio=decrease,pad={w}:{h}:(ow-iw)/2:(oh-ih)/2,setsar=1";
                    }
                    grabbed++;
                }
                catch (InvalidOperationException)
                {
                    // e.g. a seek past the last frame: leave this tile out.
                }
            }
            if (grabbed == 0) throw new InvalidOperationException("ffmpeg could not read any frame.");

            Task<byte[]> Tile(string filter, string quality) => RunJpegAsync(ffmpegExe,
                ["-hide_banner", "-loglevel", "error", "-framerate", "1", "-i", Path.Combine(dir, "f%02d.bmp"),
                 "-vf", filter, "-frames:v", "1", "-c:v", "mjpeg", "-q:v", quality, "-f", "image2", "pipe:1"], ct);
            return new MediaImage(
                await Tile($"scale={FrameWidth}:-2,tile={Columns}x{Rows}", "4"),
                await Tile($"tile={Columns}x{Rows}", "3"));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>The cover image: a preview at most 480 pixels wide, and the full picture at its original size.</summary>
    public static async Task<MediaImage> CoverAsync(string ffmpegExe, string imageFile, CancellationToken ct) => new(
        await RunJpegAsync(ffmpegExe,
            ["-hide_banner", "-loglevel", "error", "-i", imageFile, "-vf", $"scale='min({CoverMaxWidth},iw)':-2",
             "-frames:v", "1", "-c:v", "mjpeg", "-q:v", "4", "-f", "image2", "pipe:1"], ct),
        // Full colour resolution: covers have thin coloured lines and text.
        await RunJpegAsync(ffmpegExe,
            ["-hide_banner", "-loglevel", "error", "-i", imageFile, "-pix_fmt", "yuvj444p",
             "-frames:v", "1", "-c:v", "mjpeg", "-q:v", "2", "-f", "image2", "pipe:1"], ct));

    private static async Task<byte[]> RunJpegAsync(string exe, IReadOnlyList<string> args, CancellationToken ct)
    {
        var bytes = await FfmpegRunner.RunAsync(exe, args, Timeout, ct);
        if (bytes.Length < 2 || bytes[0] != 0xFF || bytes[1] != 0xD8)
            throw new InvalidOperationException("ffmpeg produced no image.");
        return bytes;
    }
}
