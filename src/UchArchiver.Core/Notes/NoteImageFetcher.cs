using System.Net;
using System.Net.Http.Headers;
using UchArchiver.Core.Media;

namespace UchArchiver.Core.Notes;

/// <summary>A picture could not be fetched. The message is the reason, for the user.</summary>
public sealed class NoteImageException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Gets the pictures of a note from the web or this computer, in a format the app can show. Memory only.</summary>
public sealed class NoteImageFetcher(HttpClient http, string ffmpegExe, long maxBytes = NoteImageFetcher.MaxBytes)
{
    public const long MaxBytes = 50 * 1024 * 1024;
    private static readonly TimeSpan ConvertTimeout = TimeSpan.FromSeconds(30);

    /// <summary>A client for picture downloads: nothing in it identifies the user, and it keeps no cookies.</summary>
    public static HttpClient CreateClient()
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(10),
        }) { Timeout = TimeSpan.FromSeconds(30) };
        // Many sites refuse requests without a browser-like agent.
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0");
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("image/*"));
        return client;
    }

    /// <summary>The picture behind a link: http(s), a file: link or a full path on a local drive.</summary>
    /// <exception cref="NoteImageException">It could not be fetched, or it is not a picture.</exception>
    public async Task<byte[]> FetchAsync(string source, CancellationToken ct)
    {
        if (Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            var bytes = await DownloadAsync(uri, ct);
            try { return await NormalizeAsync(bytes, ct); }
            catch (NoteImageException ex) { throw new NoteImageException("The site did not send a picture.", ex); }
        }
        var path = LocalPath(source) ?? throw new NoteImageException("The link is not a web address or a file on this computer.");
        return await NormalizeAsync(await ReadFileAsync(path, ct), ct);
    }

    /// <summary>
    /// A full path on a drive letter, or null. Network paths are refused: merely opening one from pasted text would
    /// send the user's Windows sign-in to that server.
    /// </summary>
    private static string? LocalPath(string source)
    {
        var path = source.StartsWith("file:///", StringComparison.OrdinalIgnoreCase) ? source["file:///".Length..] : source;
        if (!IsDrivePath(path)) return null;
        // Links write spaces as %20, but % is also legal in file names.
        return File.Exists(path) ? path : Uri.UnescapeDataString(path);
    }

    private static bool IsDrivePath(string p) => p.Length > 3 && char.IsAsciiLetter(p[0]) && p[1] == ':' && (p[2] is '/' or '\\');

    /// <summary>Reads a picture file the user chose.</summary>
    public async Task<byte[]> ReadFileAsync(string path, CancellationToken ct)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) throw new NoteImageException("The file was not found.");
            if (info.Length > maxBytes) throw TooLarge();
            return await File.ReadAllBytesAsync(path, ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new NoteImageException("The file could not be read.", ex);
        }
    }

    private async Task<byte[]> DownloadAsync(Uri uri, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            // Picture hosts often only answer requests that come from their own site.
            request.Headers.Referrer = new Uri(uri.GetLeftPart(UriPartial.Authority) + "/");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode) throw new NoteImageException($"The site refused the download ({(int)response.StatusCode}).");
            if (response.Content.Headers.ContentLength > maxBytes) throw TooLarge();
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var body = new MemoryStream();
            var buffer = new byte[81920];
            // The client's own timeout ends with the headers; a stalled body needs one too.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            int read;
            while ((read = await stream.ReadAsync(buffer, timeout.Token)) > 0)
            {
                body.Write(buffer, 0, read);
                if (body.Length > maxBytes) throw TooLarge();
            }
            return body.ToArray();
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new NoteImageException("The site took too long to answer.", ex);
        }
        catch (InvalidDataException ex)
        {
            throw new NoteImageException("The site sent damaged data.", ex);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw new NoteImageException($"The site could not be reached ({ex.Message}).", ex);
        }
    }

    private NoteImageException TooLarge() => new($"The picture is too large (over {maxBytes / 1024 / 1024} MB).");

    /// <summary>"BM" alone also starts ordinary text: the size of the header that follows must be a real one too.</summary>
    private static bool IsBitmap(ReadOnlySpan<byte> b) =>
        b.Length > 26 && b.StartsWith("BM"u8) && (BitConverter.ToInt32(b[14..18]) is 12 or 40 or 52 or 56 or 64 or 108 or 124);

    /// <summary>JPEG, PNG, GIF, BMP and TIFF stay as they are; anything else ffmpeg can read becomes a JPEG or PNG.</summary>
    /// <exception cref="NoteImageException">It is not a picture.</exception>
    public async Task<byte[]> NormalizeAsync(byte[] bytes, CancellationToken ct)
    {
        if (bytes.Length > maxBytes) throw TooLarge();
        ReadOnlySpan<byte> b = bytes;
        if (b.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) || b.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47])
            || b.StartsWith("GIF8"u8) || IsBitmap(b) || b.StartsWith("II*\0"u8) || b.StartsWith("MM\0*"u8)) return bytes;
        // Photo formats without transparency become JPEG: a PNG would be several times larger.
        var photo = b.Length > 16 && (b[..4].SequenceEqual("RIFF"u8) && b[8..16].SequenceEqual("WEBPVP8 "u8) || b[4..12].SequenceEqual("ftypavif"u8));
        string[] encoder = photo ? ["-pix_fmt", "yuvj444p", "-c:v", "mjpeg", "-q:v", "2"] : ["-c:v", "png"];
        try
        {
            var result = await FfmpegRunner.RunAsync(ffmpegExe,
                ["-hide_banner", "-loglevel", "error", "-i", "pipe:0", "-frames:v", "1", .. encoder, "-f", "image2", "pipe:1"], ConvertTimeout, ct, bytes);
            if (result.Length > 0) return result;
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
        {
            throw new NoteImageException("It is not a picture format the app can show.", ex);
        }
        throw new NoteImageException("It is not a picture format the app can show.");
    }
}
