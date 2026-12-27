using System.Text;
using UchArchiver.Core.Crypto;
using UchArchiver.Core.Hashing;
using UchArchiver.Core.Model;
using UchArchiver.Core.Storage;

namespace UchArchiver.Core.Tests;

public sealed class VaultRepositoryTests : IDisposable
{
    private readonly TempDir _t = new();
    private readonly Vault _vault;
    private readonly VaultRepository _repo;

    public VaultRepositoryTests()
    {
        _vault = Vault.Create(Path.Combine(_t.Path, "vault.db"), "pw", KdfParams.Fast);
        _repo = new VaultRepository(_vault);
    }

    public void Dispose()
    {
        _vault.Dispose();
        _t.Dispose();
    }

    internal static ArchiveRecord Rec(int number, ArchiveFields? fields = null) => new(
        number, ArchiveType.Video, @"F:\", 1234, 1, new DateTimeOffset(2026, 12, 13, 10, 0, 0, TimeSpan.Zero),
        fields ?? new ArchiveFields { Actors = ["Çağla Şen"], Tags = ["Drama", "Holiday"], Studio = "Studio X", Description = "Long text" });

    internal static HashedFile File(string rel, string content) =>
        new(rel, content.Length, Sha3.HashBytes(Encoding.UTF8.GetBytes(content)));

    [Fact]
    public void AddArchive_LoadAll_RoundTripsAllFields()
    {
        var rec = Rec(7);
        var files = new[] { File("holiday_2019.mp4", "v1"), File("sub/clip.mkv", "v2") };
        var id = _repo.AddArchive(rec, files, "pw-hex");

        var stored = Assert.Single(_repo.LoadAll());
        Assert.Equal(id, stored.Id);
        Assert.Equal(rec.Number, stored.Record.Number);
        Assert.Equal(rec.Type, stored.Record.Type);
        Assert.Equal(rec.Root, stored.Record.Root);
        Assert.Equal(rec.TotalBytes, stored.Record.TotalBytes);
        Assert.Equal(rec.Volumes, stored.Record.Volumes);
        Assert.Equal(rec.Created, stored.Record.Created);
        Assert.Equal(rec.Fields.Actors, stored.Record.Fields.Actors);
        Assert.Equal(rec.Fields.Tags, stored.Record.Fields.Tags);
        Assert.Equal(rec.Fields.Studio, stored.Record.Fields.Studio);
        Assert.Equal(rec.Fields.Description, stored.Record.Fields.Description);
        Assert.Equal(files.Select(f => f.RelativePath), stored.Files.Select(f => f.File.RelativePath));
        Assert.Equal(files[1].Sha3, stored.Files[1].File.Sha3);
        Assert.Equal(files[1].Size, stored.Files[1].File.Size);
    }

    [Fact]
    public void GetPassword_ReturnsStoredPassword()
    {
        var id = _repo.AddArchive(Rec(1), [File("a", "a")], "secret-password");
        Assert.Equal("secret-password", _repo.GetPassword(id));
    }

    [Fact]
    public void FindArchiveIdsContaining_FindsBySha3_AndMissesUnknown()
    {
        var f = File("a.mp4", "video");
        var id = _repo.AddArchive(Rec(1), [f], "p");
        Assert.Equal([id], _repo.FindArchiveIdsContaining(f.Sha3));
        Assert.Empty(_repo.FindArchiveIdsContaining(Sha3.HashBytes("other"u8)));
    }

    [Fact]
    public void Vocab_DerivedFromFields_Deduplicated()
    {
        _repo.AddArchive(Rec(1, new ArchiveFields { Tags = ["Drama"], Actors = ["John Doe"], Studio = "S", Artist = "Art", Category = "Cat" }), [File("a", "a")], "p");
        _repo.AddArchive(Rec(2, new ArchiveFields { Tags = ["drama ", "Comedy"] }), [File("b", "b")], "p");
        var vocab = _repo.LoadVocab();
        Assert.Single(vocab, v => v.Kind == VocabKinds.Tag && v.Value.Equals("drama", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(new VocabEntry(VocabKinds.Tag, "Comedy"), vocab);
        Assert.Contains(new VocabEntry(VocabKinds.Actor, "John Doe"), vocab);
        Assert.Contains(new VocabEntry(VocabKinds.Studio, "S"), vocab);
        Assert.Contains(new VocabEntry(VocabKinds.Artist, "Art"), vocab);
        Assert.Contains(new VocabEntry(VocabKinds.Category, "Cat"), vocab);
        Assert.Equal(6, vocab.Count);
    }

    [Fact]
    public void Vocab_SurvivesReopen()
    {
        _repo.AddArchive(Rec(1), [File("a", "a")], "p");
        var path = _vault.Connection.DataSource;
        _vault.Dispose();
        using var v2 = Vault.Open(path, "pw");
        Assert.Contains(new VocabEntry(VocabKinds.Actor, "Çağla Şen"), new VaultRepository(v2).LoadVocab());
    }

    [Fact]
    public void DbFile_ContainsNoPlaintext()
    {
        var f = File("holiday_2019.mp4", "video-bytes");
        _repo.AddArchive(Rec(7), [f], "pw-0123456789abcdef");
        var path = _vault.Connection.DataSource;
        _vault.Dispose();
        var bytes = System.IO.File.ReadAllBytes(path);
        foreach (var s in new[] { "Çağla Şen", "Drama", "holiday_2019", "pw-0123456789abcdef", Convert.ToHexStringLower(f.Sha3), Convert.ToBase64String(f.Sha3), "Studio X", "Long text", "00007" })
            Assert.True(bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(s)) < 0, $"Plaintext found: {s}");
        Assert.True(bytes.AsSpan().IndexOf(f.Sha3) < 0, "Raw SHA3 found");
    }

    [Fact]
    public void AddArchive_Failure_RollsBack()
    {
        var bad = new HashedFile("b", 1, null!);
        Assert.Throws<ArgumentNullException>(() => _repo.AddArchive(Rec(1), [File("a", "a"), bad], "p"));
        Assert.Empty(_repo.LoadAll());
        Assert.Empty(_repo.LoadVocab());
    }

    [Fact]
    public void Vocab_TrimsAndSkipsBlank()
    {
        _repo.AddArchive(Rec(1, new ArchiveFields { Tags = ["  Space  ", " "], Studio = "" }), [File("a", "a")], "p");
        Assert.Equal([new VocabEntry(VocabKinds.Tag, "Space")], _repo.LoadVocab());
    }

    [Fact]
    public void VideoInfo_RoundTrips()
    {
        var info = new VideoInfo(12.5, 29.97, 1920, 1080, "16:9");
        _repo.AddArchive(Rec(1), [File("a.mp4", "v") with { Video = info }, File("b.txt", "t")], "pw");
        var files = Assert.Single(_repo.LoadAll()).Files;
        Assert.Equal(info, files[0].File.Video);
        Assert.Null(files[1].File.Video);
    }

    [Fact]
    public void Thumbnail_StoredEncrypted_LoadedByFileId()
    {
        var thumb = "THUMB-MARKER"u8.ToArray();
        _repo.AddArchive(Rec(1), [File("a.mp4", "v"), File("b.txt", "t")], "pw",
            new Dictionary<string, byte[]> { ["a.mp4"] = thumb });
        var files = Assert.Single(_repo.LoadAll()).Files;
        Assert.True(files[0].HasThumbnail);
        Assert.False(files[1].HasThumbnail);
        Assert.Equal(thumb, _repo.LoadThumbnail(files[0].Id));
        _vault.Dispose();
        var raw = System.IO.File.ReadAllBytes(Path.Combine(_t.Path, "vault.db"));
        Assert.Equal(-1, raw.AsSpan().IndexOf(thumb));
    }

    [Fact]
    public void Image_StoredEncrypted_NextToItsThumbnail()
    {
        var full = "FULL-IMAGE-MARKER"u8.ToArray();
        _repo.AddArchive(Rec(1), [File("a.mp4", "v"), File("b.mp4", "w"), File("c.txt", "t")], "pw",
            new Dictionary<string, byte[]> { ["a.mp4"] = [1], ["b.mp4"] = [2] },
            new Dictionary<string, byte[]> { ["a.mp4"] = full });
        var files = Assert.Single(_repo.LoadAll()).Files;
        Assert.Equal([1], _repo.LoadThumbnail(files[0].Id));
        Assert.Equal(full, _repo.LoadImage(files[0].Id));
        // Archives made before full pictures were stored only have the thumbnail.
        Assert.Equal([2], _repo.LoadImage(files[1].Id));
        Assert.Null(_repo.LoadImage(files[2].Id));
        _vault.Dispose();
        var raw = System.IO.File.ReadAllBytes(Path.Combine(_t.Path, "vault.db"));
        Assert.Equal(-1, raw.AsSpan().IndexOf(full));
    }

    [Fact]
    public void LoadThumbnail_None_ReturnsNull()
    {
        _repo.AddArchive(Rec(1), [File("a.mp4", "v")], "pw");
        Assert.Null(_repo.LoadThumbnail(Assert.Single(_repo.LoadAll()).Files[0].Id));
    }

    [Fact]
    public void FindDuplicates_ReturnsArchiveNumbers()
    {
        _repo.AddArchive(Rec(7), [File("x.mp4", "X")], "pw");
        _repo.AddArchive(Rec(3), [File("copy/x.mp4", "X"), File("z.mp4", "Z")], "pw");
        var x = File("new/x.mp4", "X");
        var dup = Assert.Single(_repo.FindDuplicates([x, File("y.mp4", "Y")]));
        Assert.Equal("new/x.mp4", dup.File.RelativePath);
        Assert.Equal([3, 7], dup.ArchiveNumbers);
    }
}
