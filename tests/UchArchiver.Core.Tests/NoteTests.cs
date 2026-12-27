using System.Text;
using UchArchiver.Core.Crypto;
using UchArchiver.Core.Model;
using UchArchiver.Core.Notes;
using UchArchiver.Core.Storage;

namespace UchArchiver.Core.Tests;

public sealed class NoteTests : IDisposable
{
    private readonly TempDir _t = new();
    private readonly Vault _vault;
    private readonly VaultRepository _repo;

    public NoteTests()
    {
        _vault = Vault.Create(Db, "password1", KdfParams.Fast);
        _repo = new VaultRepository(_vault);
    }

    private string Db => Path.Combine(_t.Path, "vault.db");

    public void Dispose() { _vault.Dispose(); _t.Dispose(); }

    private static NoteContent Note(string markdown, params (string Source, byte[] Bytes)[] images) =>
        new(markdown, images.ToDictionary(i => i.Source, i => i.Bytes));

    private long Add(int number = 1, NoteContent? note = null) =>
        _repo.AddArchive(VaultRepositoryTests.Rec(number), [VaultRepositoryTests.File("a.zip", "x" + number)], "pw", note: note);

    private static byte[] ReadShared(string path)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var ms = new MemoryStream();
        f.CopyTo(ms);
        return ms.ToArray();
    }

    [Fact]
    public void ImageSources_FindsMarkdownReferenceLinkedAndHtmlPictures_OnceEach()
    {
        const string md = """
            ![a](https://s.com/a.png "title") and [![b](b.jpg)](https://s.com)

            ![a again](https://s.com/a.png) ![ref][r]

            <p align="center"><img width=5 src="https://s.com/c.webp?x=1&amp;y=2"></p>

            Text <img src='d.gif'/> `![no](code.png)`

            [r]: https://s.com/r.png
            """;
        Assert.Equal(["https://s.com/a.png", "b.jpg", "https://s.com/r.png", "https://s.com/c.webp?x=1&y=2", "d.gif"],
            NoteMarkdown.ImageSources(md));
    }

    [Fact]
    public void ExtractDataUris_MovesThemOutOfTheText()
    {
        var (md, images) = NoteMarkdown.ExtractDataUris($"x ![p](data:image/png;base64,{Convert.ToBase64String([1, 2, 3])}) y", ["picture-1"]);
        Assert.Equal("x ![p](picture-2) y", md);
        Assert.Equal([1, 2, 3], images["picture-2"]);
    }

    [Theory]
    [InlineData("a ![x](bad.png) b", "a  b")]
    [InlineData("![x](bad.png \"title\")\n\n![y](good.png)", "\n\n![y](good.png)")]
    [InlineData("[![x](bad.png)](https://s.com) ![x](bad.png)", "[](https://s.com) ")]
    [InlineData("<p><img width=3 src=\"bad.png\"> text</p>", "<p> text</p>")]
    [InlineData("in <img src='bad.png'/> line", "in  line")]
    [InlineData("İ ş `![x](bad.png)` stays, ![x](bad.png) goes", "İ ş `![x](bad.png)` stays,  goes")]
    public void RemoveImage_TakesOutOnlyThatPicture(string before, string after) =>
        Assert.Equal(after, NoteMarkdown.RemoveImage(before, "bad.png"));

    [Fact]
    public void PlainText_HasWordsWithoutSyntaxOrPictureLinks()
    {
        var text = NoteMarkdown.PlainText("# Big *title*\n\n| a | b |\n|---|---|\n| cell | two |\n\n![shot](https://s.com/secret.png)");
        Assert.Contains("Big title", text);
        Assert.Contains("cell", text);
        Assert.DoesNotContain("secret", text);
        Assert.DoesNotContain("#", text);
    }

    [Fact]
    public void DeeplyNestedMarkdown_DoesNotThrow()
    {
        var hostile = new string('>', 50_000) + " x " + new string('[', 50_000);
        Assert.Empty(NoteMarkdown.ImageSources(hostile));
        _ = NoteMarkdown.PlainText(hostile);
    }

    [Fact]
    public void Note_SavedWithArchive_AndLoaded()
    {
        var id = Add(note: Note("# Site\n![a](u1)", ("u1", [7, 8])));
        var a = Assert.Single(_repo.LoadAll());
        Assert.Equal("# Site\n![a](u1)", a.Note);
        Assert.Equal([7, 8], _repo.LoadNoteImage(id, "u1"));
        Assert.Null(_repo.LoadNoteImage(id, "u2"));
        Assert.Equal(["u1"], _repo.NoteImageSources(id));
    }

    [Fact]
    public void SaveNote_KeepsUsedPictures_ReplacesGiven_DeletesUnused()
    {
        var id = Add();
        var other = Add(2, Note("![o](keep)", ("keep", [9])));
        _repo.SaveNote(id, Note("![a](keep) ![b](drop) ![c](change)", ("keep", [1]), ("drop", [2]), ("change", [3])));
        _repo.SaveNote(id, Note("![a](keep) ![c](change) ![d](new)", ("change", [4]), ("new", [5]), ("unused", [6])));
        Assert.Equal(["change", "keep", "new"], _repo.NoteImageSources(id).Order());
        Assert.Equal([1], _repo.LoadNoteImage(id, "keep"));
        Assert.Equal([4], _repo.LoadNoteImage(id, "change"));
        Assert.Equal([9], _repo.LoadNoteImage(other, "keep"));
    }

    [Fact]
    public void SaveNote_Blank_RemovesEverything()
    {
        var id = Add(note: Note("![a](u1)", ("u1", [7])));
        _repo.SaveNote(id, Note("  \n"));
        Assert.Null(Assert.Single(_repo.LoadAll()).Note);
        Assert.Empty(_repo.NoteImageSources(id));
    }

    [Fact]
    public void SaveNote_UnknownArchive_Throws() =>
        Assert.Throws<KeyNotFoundException>(() => _repo.SaveNote(99, Note("x")));

    [Fact]
    public void Everything_IsGibberishInTheFile()
    {
        var image = Encoding.UTF8.GetBytes("IMAGE-MARKER-1234");
        Add(note: Note("TEXT-MARKER-1234 ![a](LINK-MARKER-1234)", ("LINK-MARKER-1234", image)));
        _vault.Dispose();
        foreach (var file in Directory.GetFiles(_t.Path))
        {
            var raw = ReadShared(file);
            foreach (var marker in new[] { "TEXT-MARKER", "LINK-MARKER", "IMAGE-MARKER" })
                Assert.Equal(-1, raw.AsSpan().IndexOf(Encoding.UTF8.GetBytes(marker)));
        }
    }

    [Fact]
    public void PasswordChange_AndBackup_KeepNotes()
    {
        var id = Add(note: Note("hello ![a](u1)", ("u1", [7, 8])));
        _vault.ChangePassword("password1", "password2", KdfParams.Fast);
        var backup = Path.Combine(_t.Path, "backup.db");
        _vault.BackupTo(backup);
        using var v = Vault.Open(backup, "password2");
        var repo = new VaultRepository(v);
        Assert.Equal("hello ![a](u1)", Assert.Single(repo.LoadAll()).Note);
        Assert.Equal([7, 8], repo.LoadNoteImage(id, "u1"));
    }

    private void Exec(string sql)
    {
        using var cmd = _vault.Connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    [Fact]
    public void OlderVault_GetsNoteTablesOnOpen()
    {
        var id = Add();
        Exec("DROP TABLE notes; DROP TABLE note_images;");
        _vault.Dispose();
        using var v = Vault.Open(Db, "password1");
        var repo = new VaultRepository(v);
        repo.SaveNote(id, Note("new"));
        Assert.Equal("new", Assert.Single(repo.LoadAll()).Note);
    }

    [Fact]
    public void UndecryptableNote_DoesNotBlockTheVault()
    {
        Add(note: Note("hello"));
        Exec("UPDATE notes SET blob_enc = zeroblob(64);");
        Assert.Equal(VaultRepository.UnreadableNote, Assert.Single(_repo.LoadAll()).Note);
    }

    [Fact]
    public void UndecryptableNote_DoesNotBlockPasswordChanges()
    {
        var broken = Add(1, Note("hello ![](p)", ("p", [1])));
        var fine = Add(2, Note("kept ![](p)", ("p", [2])));
        Exec($"UPDATE notes SET blob_enc = zeroblob(64) WHERE archive_id = {broken}; UPDATE note_images SET source_enc = zeroblob(64), blob_enc = zeroblob(64) WHERE archive_id = {broken};");
        _vault.ChangePassword("password1", "password2", KdfParams.Fast);
        Assert.Equal([VaultRepository.UnreadableNote, "kept ![](p)"], _repo.LoadAll().Select(a => a.Note));
        Assert.Equal([2], _repo.LoadNoteImage(fine, "p"));
        _repo.SaveNote(broken, Note("again"));
        Assert.Empty(_repo.NoteImageSources(broken));
    }

    [Fact]
    public void Search_FindsNoteWords_PlainAndByField()
    {
        Add(1, Note("Requires **Unreal** 5.\n\n![x](https://s.com/pic.png)"));
        Add(2);
        var index = MemoryIndex.Build(_repo.LoadAll(), []);
        Assert.Equal(1, Assert.Single(index.Search("unreal")).Record.Number);
        Assert.Equal(1, Assert.Single(index.Search("note:unre")).Record.Number);
        Assert.Empty(index.Search("name:unreal"));
        Assert.Empty(index.Search("pic"));
    }
}
