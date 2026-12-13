using UchArchiver.Core.Archive;

namespace UchArchiver.Core.Tests;

public class ToolPathsTests
{
    [Fact]
    public void BundledFfmpeg_Exists()
    {
        Assert.True(File.Exists(ToolPaths.FfmpegExe()));
        Assert.True(File.Exists(ToolPaths.FfprobeExe()));
    }
}
