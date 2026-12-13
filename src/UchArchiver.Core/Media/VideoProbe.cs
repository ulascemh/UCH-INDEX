using System.Globalization;
using System.Text.Json;
using UchArchiver.Core.Model;

namespace UchArchiver.Core.Media;

/// <summary>Reads duration, frame rate, size and aspect ratio of a video with ffprobe.</summary>
public static class VideoProbe
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    /// <summary>Returns null when the file has no video stream or cannot be read.</summary>
    public static async Task<VideoInfo?> ProbeAsync(string ffprobeExe, string file, CancellationToken ct)
    {
        byte[] json;
        try
        {
            json = await FfmpegRunner.RunAsync(ffprobeExe,
                ["-v", "error", "-select_streams", "v:0",
                 "-show_entries", "stream=width,height,avg_frame_rate,r_frame_rate,display_aspect_ratio,duration:format=duration",
                 "-of", "json", file], Timeout, ct);
        }
        catch (InvalidOperationException)
        {
            return null;
        }

        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("streams", out var streams) || streams.GetArrayLength() == 0) return null;
        var s = streams[0];
        var width = s.TryGetProperty("width", out var w) ? w.GetInt32() : 0;
        var height = s.TryGetProperty("height", out var h) ? h.GetInt32() : 0;
        if (width <= 0 || height <= 0) return null;

        var fps = ParseRate(Str(s, "avg_frame_rate"));
        if (fps == 0) fps = ParseRate(Str(s, "r_frame_rate"));
        var dar = Str(s, "display_aspect_ratio");
        var aspect = string.IsNullOrEmpty(dar) || dar == "0:1" || dar == "N/A" ? ReduceAspect(width, height) : dar;
        // The video stream's own duration; the container's can be longer (e.g. audio outlasting the picture).
        var duration = double.TryParse(Str(s, "duration"), NumberStyles.Float, CultureInfo.InvariantCulture, out var sd) && sd > 0 ? sd
            : doc.RootElement.TryGetProperty("format", out var fmt)
              && double.TryParse(Str(fmt, "duration"), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0;
        return new VideoInfo(duration, fps, width, height, aspect);
    }

    /// <summary>"30000/1001" → 29.97 (3 decimals); invalid or 0/0 → 0.</summary>
    public static double ParseRate(string? rate)
    {
        if (string.IsNullOrEmpty(rate)) return 0;
        var parts = rate.Split('/');
        if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var num)) return 0;
        var den = 1.0;
        if (parts.Length > 1 && !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out den)) return 0;
        return den == 0 ? 0 : Math.Round(num / den, 3);
    }

    public static string ReduceAspect(int width, int height)
    {
        var g = Gcd(width, height);
        return $"{width / g}:{height / g}";
    }

    private static int Gcd(int a, int b) => b == 0 ? a : Gcd(b, a % b);

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) ? v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString() : null;
}
