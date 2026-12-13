using UchArchiver.Core.Archive;
using UchArchiver.Core.Model;

namespace UchArchiver.Core.Tests;

public class ArchiveLocatorTests
{
    private static StoredArchive Stored(long id, int number, string root) =>
        new(id, VaultRepositoryTests.Rec(number) with { Root = root }, []);

    [Fact]
    public void Locate_OkUnknownMissing()
    {
        using var t = new TempDir();
        t.File("00001.001", "a");
        t.File("00002.001", "b");
        var stored = new[] { Stored(10, 1, t.Path), Stored(11, 3, t.Path) };

        var node = Assert.Single(ArchiveLocator.Locate([t.Path], stored));

        Assert.True(node.Available);
        Assert.Equal([1, 2, 3], node.Archives.Select(a => a.Number));
        Assert.Equal(ArchiveState.Ok, node.Archives[0].State);
        Assert.Equal(10, node.Archives[0].Stored!.Id);
        Assert.Equal(Path.Combine(t.Path, "00001.001"), node.Archives[0].FirstVolumePath);
        Assert.Equal(ArchiveState.Unknown, node.Archives[1].State);
        Assert.Null(node.Archives[1].Stored);
        Assert.Equal(ArchiveState.Missing, node.Archives[2].State);
        Assert.Null(node.Archives[2].FirstVolumePath);
    }

    [Fact]
    public void Locate_UnavailableRoot_ListsVaultArchivesAsMissing()
    {
        var root = Path.Combine(Path.GetTempPath(), "uch-missing-" + Guid.NewGuid());
        var node = Assert.Single(ArchiveLocator.Locate([root], [Stored(1, 5, root)]));
        Assert.False(node.Available);
        Assert.Equal(ArchiveState.Missing, Assert.Single(node.Archives).State);
    }

    [Fact]
    public void Locate_RootComparison_IgnoresCaseAndTrailingSlash()
    {
        using var t = new TempDir();
        t.File("00001.001", "a");
        var recorded = t.Path.ToUpperInvariant() + Path.DirectorySeparatorChar;
        var node = Assert.Single(ArchiveLocator.Locate([t.Path], [Stored(1, 1, recorded)]));
        Assert.Equal(ArchiveState.Ok, Assert.Single(node.Archives).State);
    }

    [Fact]
    public void Locate_RecordUnderUnlistedRoot_AddsExtraNode()
    {
        using var t = new TempDir();
        var other = Path.Combine(Path.GetTempPath(), "uch-other-" + Guid.NewGuid());
        var nodes = ArchiveLocator.Locate([t.Path], [Stored(1, 7, other)]);
        Assert.Equal(2, nodes.Count);
        Assert.Empty(nodes[0].Archives);
        Assert.Equal(other, nodes[1].Root);
        Assert.False(nodes[1].Available);
        Assert.Equal(ArchiveState.Missing, Assert.Single(nodes[1].Archives).State);
    }

    [Fact]
    public void Locate_IgnoresNonFirstVolumesAndOtherFiles()
    {
        using var t = new TempDir();
        t.File("00001.001", "a");
        t.File("00001.002", "a");
        t.File("00002.001.tmp", "a");
        t.File("notes.txt", "a");
        Directory.CreateDirectory(Path.Combine(t.Path, "00003.001"));
        var node = Assert.Single(ArchiveLocator.Locate([t.Path], []));
        Assert.Equal([1], node.Archives.Select(a => a.Number));
    }

    [Fact]
    public void Locate_MovedArchive_MatchedOnOtherRoot()
    {
        using var e = new TempDir();
        using var f = new TempDir();
        f.File("00012.001", "moved here");
        var nodes = ArchiveLocator.Locate([e.Path, f.Path], [Stored(1, 12, e.Path)]);
        Assert.Empty(nodes[0].Archives);
        var moved = Assert.Single(nodes[1].Archives);
        Assert.Equal(ArchiveState.Ok, moved.State);
        Assert.Equal(1, moved.Stored!.Id);
        Assert.Equal(Path.Combine(f.Path, "00012.001"), moved.FirstVolumePath);
    }

    [Fact]
    public void HighestNumber_AcrossAvailableRoots()
    {
        using var e = new TempDir();
        e.File("00007.001", "x");
        e.File("00700.001", "x");
        var nodes = ArchiveLocator.Locate([e.Path, Path.Combine(Path.GetTempPath(), "uch-none-" + Guid.NewGuid())], []);
        Assert.Equal(700, ArchiveLocator.HighestNumberOnDisk(nodes));
    }
}
