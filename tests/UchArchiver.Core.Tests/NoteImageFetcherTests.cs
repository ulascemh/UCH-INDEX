using System.Net;
using UchArchiver.Core.Archive;
using UchArchiver.Core.Notes;

namespace UchArchiver.Core.Tests;

public sealed class NoteImageFetcherTests : IDisposable
{
    private readonly TempDir _t = new();

    public void Dispose() => _t.Dispose();

    private sealed class Site(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(answer(request));
        }
    }

    private static HttpResponseMessage Ok(byte[] body) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };

    private static NoteImageFetcher Fetcher(Site site, long maxBytes = NoteImageFetcher.MaxBytes) => new(new HttpClient(site), ToolPaths.FfmpegExe(), maxBytes);

    private static NoteImageFetcher Offline() => Fetcher(new Site(_ => throw new InvalidOperationException("must not go online")));

    private byte[] Picture(string name)
    {
        var path = Path.Combine(_t.Path, name);
        MediaFixture.Ffmpeg(["-f", "lavfi", "-i", "color=red:size=64x48", "-frames:v", "1", path]);
        return File.ReadAllBytes(path);
    }

    private static async Task<string> ReasonAsync(Task<byte[]> fetch) => (await Assert.ThrowsAsync<NoteImageException>(() => fetch)).Message;

    [Theory]
    [InlineData("a.png")]
    [InlineData("a.jpg")]
    [InlineData("a.gif")]
    [InlineData("a.bmp")]
    [InlineData("a.tiff")]
    public async Task Web_CommonFormats_KeptAsTheyAre(string name)
    {
        var picture = Picture(name);
        var site = new Site(_ => Ok(picture));
        Assert.Equal(picture, await Fetcher(site).FetchAsync("https://s.com/x?id=1&n=2", CancellationToken.None));
        Assert.Equal("https://s.com/x?id=1&n=2", Assert.Single(site.Requests).RequestUri!.AbsoluteUri);
    }

    [Theory]
    [InlineData("a.webp")]
    [InlineData("a.avif")]
    public async Task OtherFormats_Converted_WithoutChangingSize(string name)
    {
        var picture = Picture(name);
        var stored = await Offline().NormalizeAsync(picture, CancellationToken.None);
        Assert.True(stored[0] is 0xFF or 0x89);
        Assert.Equal((64, 48), MediaFixture.Size(_t.File("out.img", stored)));
    }

    [Fact]
    public async Task Web_LoginPageInsteadOfPicture_Refused()
    {
        var site = new Site(_ => Ok("<!DOCTYPE html><html><body>Log in</body></html>"u8.ToArray()));
        Assert.Equal("The site did not send a picture.", await ReasonAsync(Fetcher(site).FetchAsync("https://s.com/a.png", CancellationToken.None)));
    }

    [Fact]
    public async Task Web_TextThatLooksLikeABitmap_Refused()
    {
        var site = new Site(_ => Ok("BMW error: access denied, please log in first"u8.ToArray()));
        Assert.Equal("The site did not send a picture.", await ReasonAsync(Fetcher(site).FetchAsync("https://s.com/a.png", CancellationToken.None)));
    }

    [Fact]
    public async Task Web_DamagedCompression_IsAMissingPicture()
    {
        var site = new Site(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new System.IO.Compression.GZipStream(new MemoryStream("not gzip at all"u8.ToArray()), System.IO.Compression.CompressionMode.Decompress)),
        });
        Assert.StartsWith("The site sent damaged data", await ReasonAsync(Fetcher(site).FetchAsync("https://s.com/a.png", CancellationToken.None)));
    }

    [Fact]
    public async Task Normalize_TooLarge_Refused() =>
        Assert.Contains("too large", await ReasonAsync(Fetcher(new Site(_ => Ok([])), 100).NormalizeAsync(Picture("a.png"), CancellationToken.None)));

    [Fact]
    public async Task Web_Error_NamesTheStatus()
    {
        var site = new Site(_ => new HttpResponseMessage(HttpStatusCode.Forbidden));
        Assert.Equal("The site refused the download (403).", await ReasonAsync(Fetcher(site).FetchAsync("https://s.com/a.png", CancellationToken.None)));
    }

    [Fact]
    public async Task Web_Unreachable_And_TooLarge()
    {
        var down = new Site(_ => throw new HttpRequestException("no such host"));
        Assert.StartsWith("The site could not be reached", await ReasonAsync(Fetcher(down).FetchAsync("https://s.com/a.png", CancellationToken.None)));
        var big = new Site(_ => Ok(new byte[5000]));
        Assert.Contains("too large", await ReasonAsync(Fetcher(big, 4999).FetchAsync("https://s.com/a.png", CancellationToken.None)));
    }

    [Fact]
    public async Task Cancel_IsNotReportedAsAMissingPicture()
    {
        using var cts = new CancellationTokenSource();
        var site = new Site(_ => { cts.Cancel(); throw new TaskCanceledException(); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Fetcher(site).FetchAsync("https://s.com/a.png", cts.Token));
    }

    [Fact]
    public async Task LocalFile_ByPathOrFileLink()
    {
        var picture = Picture("my pic.png");
        var path = Path.Combine(_t.Path, "my pic.png");
        Assert.Equal(picture, await Offline().FetchAsync(path, CancellationToken.None));
        Assert.Equal(picture, await Offline().FetchAsync(path.Replace('\\', '/').Replace(" ", "%20"), CancellationToken.None));
        Assert.Equal(picture, await Offline().FetchAsync(new Uri(path).AbsoluteUri, CancellationToken.None));
        Assert.Equal("The file was not found.", await ReasonAsync(Offline().FetchAsync(path + "x", CancellationToken.None)));
    }

    [Theory]
    [InlineData(@"\\evil.example\share\a.png")]
    [InlineData("//evil.example/share/a.png")]
    [InlineData("file://evil.example/share/a.png")]
    [InlineData("file:////evil.example/share/a.png")]
    [InlineData(@"\\?\UNC\evil.example\share\a.png")]
    [InlineData("%5C%5Cevil.example%5Cshare%5Ca.png")]
    [InlineData("images/a.png")]
    [InlineData("/images/a.png")]
    [InlineData("ftp://s.com/a.png")]
    [InlineData("javascript:alert(1)")]
    [InlineData("picture-1")]
    public async Task OtherLinks_RefusedWithoutTouchingNetworkOrDisk(string link) =>
        Assert.Equal("The link is not a web address or a file on this computer.", await ReasonAsync(Offline().FetchAsync(link, CancellationToken.None)));
}
