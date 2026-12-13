using UchArchiver.Core.Archive;

namespace UchArchiver.Core.Tests;

public class ArchiveNameTests
{
    [Fact] public void Base_PadsTo5() => Assert.Equal("00012", ArchiveName.Base(12));
    [Fact] public void FirstVolume_Appends001() => Assert.Equal("00012.001", ArchiveName.FirstVolume(12));

    [Theory, InlineData(0), InlineData(100000), InlineData(-1)]
    public void Base_OutOfRange_Throws(int n) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => ArchiveName.Base(n));

    [Fact]
    public void TryParse_Accepts_00012_001()
    {
        Assert.True(ArchiveName.TryParseFirstVolume("00012.001", out var n));
        Assert.Equal(12, n);
    }

    [Theory, InlineData("00012.002"), InlineData("0012.001"), InlineData("00012.7z.001"), InlineData("abcde.001"), InlineData("00000.001")]
    public void TryParse_Rejects(string name) => Assert.False(ArchiveName.TryParseFirstVolume(name, out _));

    [Fact]
    public void ExistingVolumes_FindsAllParts()
    {
        using var t = new TempDir();
        t.File("00012.001", "a");
        t.File("00012.002", "b");
        t.File("00013.001", "c");
        t.File("00012.txt", "d");
        var found = ArchiveName.ExistingVolumes(t.Path, 12).Select(Path.GetFileName).Order().ToList();
        Assert.Equal(["00012.001", "00012.002"], found);
    }

    [Fact]
    public void ExistingVolumes_MissingRoot_IsEmpty() =>
        Assert.Empty(ArchiveName.ExistingVolumes(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString()), 1));

    [Fact]
    public void PartialFiles_IncludesVolumesAndTempFiles()
    {
        using var t = new TempDir();
        t.File("00012.001", "a");
        t.File("00012.002.tmp", "b");
        t.File("00013.001.tmp", "c");
        t.File("00012.002.bak", "d");
        var found = ArchiveName.PartialFiles(t.Path, 12).Select(Path.GetFileName).Order().ToList();
        Assert.Equal(["00012.001", "00012.002.tmp"], found);
    }
}
