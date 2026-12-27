using System.Text;
using UchArchiver.Core.Crypto;
using UchArchiver.Core.Model;
using UchArchiver.Core.Storage;

namespace UchArchiver.Core.Tests;

public sealed class FileTagsTests : IDisposable
{
    private readonly TempDir _t = new();
    private readonly Vault _vault;
    private readonly VaultRepository _repo;

    public FileTagsTests()
    {
        _vault = Vault.Create(Path.Combine(_t.Path, "vault.db"), "pw", KdfParams.Fast);
        _repo = new VaultRepository(_vault);
    }

    public void Dispose()
    {
        _vault.Dispose();
        _t.Dispose();
    }

    private static HashedFile F(string path, params string[] tags) => VaultRepositoryTests.File(path, path) with { Tags = tags };

    private long Add(int number, ArchiveFields fields, params HashedFile[] files) =>
        _repo.AddArchive(VaultRepositoryTests.Rec(number, fields) with { Type = ArchiveType.Manga }, files, "pw");

    private MemoryIndex Index() => MemoryIndex.Build(_repo.LoadAll(), _repo.LoadVocab());

    private static readonly ArchiveFields Artist = new() { Name = "Works", Artist = "Mika Rin", Tags = ["favorite"] };

    private long AddSample() => Add(1, Artist,
        F("Summer Days.cbz", "manga", "color"), F("Beach Set.cbz", "photoset"), F("Short Story.cbz", "Doujinshi", "color"), F("Plain.cbz"));

    [Fact]
    public void AddArchive_KeepsFileTags_AndSuggestsThem()
    {
        AddSample();
        Assert.Equal([["manga", "color"], ["photoset"], ["Doujinshi", "color"], []],
            Assert.Single(_repo.LoadAll()).Files.Select(f => f.File.Tags.ToArray()).ToArray());
        Assert.Equal(["Doujinshi"], Index().Suggest(VocabKinds.Tag, "dou"));
    }

    [Fact]
    public void SaveFileTags_ReplacesGivenFiles_KeepsTheRest_AndTheirData()
    {
        var id = AddSample();
        var other = Add(2, Artist, F("Plain.cbz", "untouched"));
        var before = _repo.LoadAll()[0];
        _repo.SaveFileTags(id, new Dictionary<string, IReadOnlyList<string>> { ["Plain.cbz"] = ["artbook"], ["Beach Set.cbz"] = [] });
        var after = _repo.LoadAll();
        Assert.Equal([["manga", "color"], [], ["Doujinshi", "color"], ["artbook"]], after[0].Files.Select(f => f.File.Tags.ToArray()).ToArray());
        Assert.Equal(before.Files.Select(f => (f.Id, f.File.Size, Convert.ToHexString(f.File.Sha3))),
            after[0].Files.Select(f => (f.Id, f.File.Size, Convert.ToHexString(f.File.Sha3))));
        Assert.Equal(["untouched"], after[1].Files[0].File.Tags);
        Assert.Equal(other, after[1].Id);
        Assert.Equal(["artbook"], Index().Suggest(VocabKinds.Tag, "art"));
        Assert.Single(_repo.FindDuplicates([VaultRepositoryTests.File("x", "Beach Set.cbz")]));
    }

    [Fact]
    public void SaveFileTags_UnknownArchive_Throws() =>
        Assert.Throws<KeyNotFoundException>(() => _repo.SaveFileTags(99, new Dictionary<string, IReadOnlyList<string>>()));

    [Fact]
    public void ChangePassword_KeepsFileTags_AndTheyAreEncrypted()
    {
        AddSample();
        _vault.ChangePassword("pw", "next", KdfParams.Fast);
        Assert.Equal(["photoset"], _repo.LoadAll()[0].Files[1].File.Tags);
        using var copy = new TempDir();
        var file = Path.Combine(copy.Path, "b.db");
        _vault.BackupTo(file);
        Assert.Equal(-1, File.ReadAllBytes(file).AsSpan().IndexOf(Encoding.UTF8.GetBytes("photoset")));
    }

    [Fact]
    public void FileSavedByAnOlderVersion_HasNoTags() =>
        Assert.Empty(System.Text.Json.JsonSerializer.Deserialize<HashedFile>("""{"RelativePath":"a.cbz","Size":1,"Sha3":"AA=="}""")!.Tags);

    [Theory]
    [InlineData("doujinshi", "Short Story.cbz")]
    [InlineData("tag:doujinshi", "Short Story.cbz")]
    [InlineData("tag:color", "Summer Days.cbz|Short Story.cbz")]
    [InlineData("color doujinshi", "Short Story.cbz")]
    [InlineData("tag:color tag:manga", "Summer Days.cbz")]
    [InlineData("mika photoset", "Beach Set.cbz")]
    [InlineData("artist:mika tag:favorite tag:photoset", "Beach Set.cbz")]
    [InlineData("beach photoset", "Beach Set.cbz")]
    [InlineData("summer", "Summer Days.cbz")]
    [InlineData("summer beach", "Summer Days.cbz|Beach Set.cbz")] // names of different files: found as before
    [InlineData("tag:favorite", "")] // the whole archive's tag: no particular file
    [InlineData("mika", "")]
    public void Search_FindsArchive_AndTheMatchingFiles(string query, string files)
    {
        AddSample();
        var index = Index();
        var hit = Assert.Single(index.Search(query));
        Assert.Equal(files.Split('|', StringSplitOptions.RemoveEmptyEntries), index.FilesFor(hit, query));
    }

    [Fact]
    public void Search_PlainWordStartingAFieldName_IsOnlyAboutTheText()
    {
        Add(1, Artist, F("A.cbz", "artbook", "film"), F("B.cbz", "manga"));
        var index = Index();
        Assert.Empty(index.Search("art manga")); // not the field "artist"
        Assert.Equal(["A.cbz"], index.FilesFor(Assert.Single(index.Search("fil")), "fil")); // not the field "file"
    }

    [Theory]
    [InlineData("tag:manga tag:photoset")]
    [InlineData("manga photoset")]
    [InlineData("file:beach tag:manga")]
    public void Search_WordsMetOnlyByDifferentFiles_NoHit(string query)
    {
        AddSample();
        Assert.Empty(Index().Search(query));
    }
}
