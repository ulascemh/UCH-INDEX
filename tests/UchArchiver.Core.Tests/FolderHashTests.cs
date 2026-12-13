using UchArchiver.Core.Hashing;
using UchArchiver.Core.Model;

namespace UchArchiver.Core.Tests;

public class FolderHashTests
{
    [Fact]
    public async Task HashFolder_UsesForwardSlashes_IncludesNestedFiles()
    {
        using var t = new TempDir();
        t.File("root.txt", "r");
        t.File(Path.Combine("sub", "deep", "x.txt"), "x");
        var files = await FolderHash.HashFolderAsync(t.Path, null, null, CancellationToken.None);
        Assert.Equal(["root.txt", "sub/deep/x.txt"], files.Select(f => f.RelativePath));
        Assert.Equal(1, files[1].Size);
        Assert.Equal(Sha3.HashBytes("x"u8), files[1].Sha3);
    }

    [Fact]
    public async Task HashFolder_UnicodeNames()
    {
        using var t = new TempDir();
        t.File(Path.Combine("Çağrı müzik", "şarkı 1.txt"), "s");
        var files = await FolderHash.HashFolderAsync(t.Path, null, null, CancellationToken.None);
        Assert.Equal("Çağrı müzik/şarkı 1.txt", Assert.Single(files).RelativePath);
    }

    [Fact]
    public async Task HashFolder_RespectsExcludes()
    {
        using var t = new TempDir();
        t.File("keep.txt", "k");
        t.File(Path.Combine("sub", "drop.txt"), "d");
        var files = await FolderHash.HashFolderAsync(t.Path, new HashSet<string> { "sub/drop.txt" }, null, CancellationToken.None);
        Assert.Equal("keep.txt", Assert.Single(files).RelativePath);
    }

    [Fact]
    public async Task HashFolder_ReportsProgress()
    {
        using var t = new TempDir();
        t.File("a.txt", "aa");
        t.File("b.txt", "bbb");
        HashProgress? last = null;
        await FolderHash.HashFolderAsync(t.Path, null, new SyncProgress<HashProgress>(p => last = p), CancellationToken.None);
        Assert.Equal(new HashProgress(2, 2, 5, 5), last);
    }

    [Fact]
    public void ContentHash_SingleFile_EqualsFileHash()
    {
        var f = new HashedFile("a.txt", 1, Sha3.HashBytes("a"u8));
        Assert.Equal(f.Sha3, FolderHash.ContentHash([f]));
    }

    [Fact]
    public void ContentHash_OrderIndependent()
    {
        var a = new HashedFile("a.txt", 1, Sha3.HashBytes("a"u8));
        var b = new HashedFile("b/c.txt", 2, Sha3.HashBytes("bc"u8));
        Assert.Equal(FolderHash.ContentHash([a, b]), FolderHash.ContentHash([b, a]));
    }

    [Fact]
    public void ContentHash_ChangesWhenFileRenamed()
    {
        var a = new HashedFile("a.txt", 1, Sha3.HashBytes("a"u8));
        var b = new HashedFile("b.txt", 1, Sha3.HashBytes("b"u8));
        var renamed = a with { RelativePath = "z.txt" };
        Assert.NotEqual(FolderHash.ContentHash([a, b]), FolderHash.ContentHash([renamed, b]));
    }

    [Fact]
    public void ContentHash_Empty_Throws()
    {
        var ex = Assert.Throws<ArgumentException>(() => FolderHash.ContentHash([]));
        Assert.Contains("The folder contains no files to archive.", ex.Message);
    }

    [Fact]
    public async Task HashFolder_Cancelled_Throws()
    {
        using var t = new TempDir();
        t.File("a.txt", "a");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            FolderHash.HashFolderAsync(t.Path, null, null, cts.Token));
    }

    [Fact]
    public void EmptyDirectories_FindsLeafEmptyFolders()
    {
        using var t = new TempDir();
        t.File("a.txt", "a");
        Directory.CreateDirectory(Path.Combine(t.Path, "logs"));
        Directory.CreateDirectory(Path.Combine(t.Path, "x", "y"));
        Directory.CreateDirectory(Path.Combine(t.Path, "Çağrı boş"));
        Assert.Equal(["logs", "x/y", "Çağrı boş"], FolderHash.EmptyDirectories(t.Path));
    }
}
