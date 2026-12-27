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
        var sheet = await Thumbnails.VideoSheetAsync(ToolPaths.FfmpegExe(), media.Clip, 10, CancellationToken.None);
        Assert.Equal([0xFF, 0xD8], sheet.Preview[..2]);
        Assert.Equal([0xFF, 0xD8], sheet.Full[..2]);
        Assert.Equal((1280, 1440), MediaFixture.Size(_t.File("preview.jpg", sheet.Preview)));
        // A 320x240 video is not enlarged.
        Assert.Equal((1280, 1440), MediaFixture.Size(_t.File("full.jpg", sheet.Full)));
    }

    [Theory]
    [InlineData(1920, 1080, 1280, 720)]
    [InlineData(1080, 1920, 720, 1280)]
    [InlineData(640, 360, 640, 360)]
    public async Task VideoSheet_FullFrames_AreAtMost1280OnTheLongSide(int w, int h, int frameW, int frameH)
    {
        var clip = Path.Combine(_t.Path, "big.mp4");
        MediaFixture.Ffmpeg(["-f", "lavfi", "-i", $"testsrc=duration=1:size={w}x{h}:rate=25", "-pix_fmt", "yuv420p", clip]);
        var sheet = await Thumbnails.VideoSheetAsync(ToolPaths.FfmpegExe(), clip, 1, CancellationToken.None);
        Assert.Equal((frameW * 4, frameH * 6), MediaFixture.Size(_t.File("full.jpg", sheet.Full)));
        Assert.Equal(1280, MediaFixture.Size(_t.File("preview.jpg", sheet.Preview)).W);
    }

    [Fact]
    public async Task VideoSheet_ResolutionChangesPartway_AllTilesFilled()
    {
        // 5 s of red at 640x360, then 5 s of blue at 1280x720.
        foreach (var (name, color, size) in new[] { ("a", "red", "640x360"), ("b", "blue", "1280x720") })
            MediaFixture.Ffmpeg(["-f", "lavfi", "-i", $"color={color}:duration=5:size={size}:rate=25", "-pix_fmt", "yuv420p", "-c:v", "libx264", "-g", "5", "-bf", "0", Path.Combine(_t.Path, name + ".ts")]);
        var list = _t.File("list.txt", "file 'a.ts'\nfile 'b.ts'\n");
        var clip = Path.Combine(_t.Path, "joined.ts");
        MediaFixture.Ffmpeg(["-f", "concat", "-i", list, "-c", "copy", clip]);

        var sheet = await Thumbnails.VideoSheetAsync(ToolPaths.FfmpegExe(), clip, 10, CancellationToken.None);
        foreach (var jpeg in new[] { sheet.Preview, sheet.Full })
        {
            // The third tile of the fifth row, as one averaged pixel.
            var pixel = Path.Combine(_t.Path, "pixel.rgb");
            MediaFixture.Ffmpeg(["-i", _t.File("sheet.jpg", jpeg), "-vf", "crop=iw/4:ih/6:iw/2:ih*4/6,scale=1:1:flags=area", "-pix_fmt", "rgb24", "-f", "rawvideo", pixel]);
            Assert.True(File.ReadAllBytes(pixel)[2] > 200);
        }
    }

    [Fact]
    public async Task Cover_PreviewIs480Wide_FullKeepsItsSize()
    {
        var cover = await Thumbnails.CoverAsync(ToolPaths.FfmpegExe(), media.Cover, CancellationToken.None);
        Assert.Equal((480, 720), MediaFixture.Size(_t.File("preview.jpg", cover.Preview)));
        Assert.Equal((800, 1200), MediaFixture.Size(_t.File("full.jpg", cover.Full)));
    }

    [Fact]
    public async Task Cover_OddSize_FullKeepsItsSize()
    {
        var odd = Path.Combine(_t.Path, "odd.png");
        MediaFixture.Ffmpeg(["-f", "lavfi", "-i", "testsrc=size=801x1201", "-frames:v", "1", odd]);
        var cover = await Thumbnails.CoverAsync(ToolPaths.FfmpegExe(), odd, CancellationToken.None);
        Assert.Equal((801, 1201), MediaFixture.Size(_t.File("full.jpg", cover.Full)));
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
        var sheet = await Thumbnails.VideoSheetAsync(ToolPaths.FfmpegExe(), media.Anamorphic, 4, CancellationToken.None);
        // 16:9 tiles of 320x180, 4 columns x 6 rows.
        Assert.Equal((1280, 1080), MediaFixture.Size(_t.File("dvd.jpg", sheet.Preview)));
        // 720x480 with SAR 32:27 displays as 852x480.
        Assert.Equal((852 * 4, 480 * 6), MediaFixture.Size(_t.File("dvdfull.jpg", sheet.Full)));
    }

    [Fact]
    public async Task Probe_PrefersVideoStreamDuration()
    {
        var info = await VideoProbe.ProbeAsync(ToolPaths.FfprobeExe(), media.LongAudio, CancellationToken.None);
        Assert.InRange(info!.DurationSeconds, 1.9, 2.2);
    }
}
