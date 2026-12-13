using System.Diagnostics;
using UchArchiver.Core.Archive;
using UchArchiver.Core.Media;

namespace UchArchiver.Core.Tests;

public sealed class MediaTests(MediaFixture media) : IClassFixture<MediaFixture>, IDisposable
{
    private readonly TempDir _t = new();

    public void Dispose() => _t.Dispose();

    [Fact] public void Detect_Video() => Assert.Equal(MediaKind.Video, MediaDetector.Detect(["a.MP4", "x.txt", "sub/b.mkv"]));
    [Fact] public void Detect_Manga() => Assert.Equal(MediaKind.Manga, MediaDetector.Detect(["v1.cbz", "v1.jpg"]));
    [Fact] public void Detect_Both() => Assert.Equal(MediaKind.Both, MediaDetector.Detect(["v1.CBZ", "a.webm"]));
    [Fact] public void Detect_None() => Assert.Equal(MediaKind.None, MediaDetector.Detect(["a.txt", "b.jpg"]));

    [Fact]
    public void FindCovers_MatchesSameBaseNameCaseInsensitive()
    {
        _t.File("sub/Vol 1.CBZ", "z");
        _t.File("sub/vol 1.JPG", "i");
        _t.File("sub/other.png", "o");
        _t.File("Vol 2.cbz", "z");
        var covers = MangaScanner.FindCovers(_t.Path);
        var (cbz, cover) = Assert.Single(covers);
        Assert.Equal("sub/Vol 1.CBZ", cbz);
        Assert.Equal("sub/vol 1.JPG", cover);
    }

    [Fact]
    public async Task Probe_TestClip()
    {
        var info = await VideoProbe.ProbeAsync(ToolPaths.FfprobeExe(), media.Clip, CancellationToken.None);
        Assert.NotNull(info);
        Assert.InRange(info.DurationSeconds, 9.9, 10.1);
        Assert.Equal(25, info.FrameRate);
        Assert.Equal(320, info.Width);
        Assert.Equal(240, info.Height);
        Assert.Equal("4:3", info.AspectRatio);
    }

    [Fact]
    public async Task Probe_NotAVideo_ReturnsNull()
    {
        var fake = _t.File("fake.mp4", "this is not a video");
        Assert.Null(await VideoProbe.ProbeAsync(ToolPaths.FfprobeExe(), fake, CancellationToken.None));
    }

    [Fact]
    public void ParseRate_Fractions()
    {
        Assert.Equal(29.97, VideoProbe.ParseRate("30000/1001"));
        Assert.Equal(0, VideoProbe.ParseRate("0/0"));
        Assert.Equal("16:9", VideoProbe.ReduceAspect(1920, 1080));
    }

    [Fact]
    public async Task VideoSheet_Is4x6Grid()
    {
        var jpeg = await Thumbnails.VideoSheetAsync(ToolPaths.FfmpegExe(), media.Clip, 10, CancellationToken.None);
        Assert.Equal(0xFF, jpeg[0]);
        Assert.Equal(0xD8, jpeg[1]);
        var path = _t.File("sheet.jpg", jpeg);
        Assert.Equal((1280, 1440), MediaFixture.Size(path));
    }

    [Fact]
    public async Task Cover_ScaledTo480Wide()
    {
        var jpeg = await Thumbnails.CoverAsync(ToolPaths.FfmpegExe(), media.Cover, CancellationToken.None);
        Assert.Equal((480, 720), MediaFixture.Size(_t.File("cover.jpg", jpeg)));
    }

    [Fact]
    public async Task Runner_Timeout_KillsAndThrows()
    {
        var sw = Stopwatch.StartNew();
        await Assert.ThrowsAsync<TimeoutException>(() => FfmpegRunner.RunAsync(ToolPaths.FfmpegExe(),
            ["-f", "lavfi", "-i", "testsrc", "-f", "null", "-"], TimeSpan.FromMilliseconds(300), CancellationToken.None));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task VideoSheet_Anamorphic_UsesDisplayAspect()
    {
        var jpeg = await Thumbnails.VideoSheetAsync(ToolPaths.FfmpegExe(), media.Anamorphic, 4, CancellationToken.None);
        // 16:9 tiles of 320x180, 4 columns x 6 rows.
        Assert.Equal((1280, 1080), MediaFixture.Size(_t.File("dvd.jpg", jpeg)));
    }

    [Fact]
    public async Task Probe_PrefersVideoStreamDuration()
    {
        var info = await VideoProbe.ProbeAsync(ToolPaths.FfprobeExe(), media.LongAudio, CancellationToken.None);
        Assert.InRange(info!.DurationSeconds, 1.9, 2.2);
    }
}
