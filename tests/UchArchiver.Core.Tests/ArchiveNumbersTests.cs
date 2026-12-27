using UchArchiver.Core.Archive;
using UchArchiver.Core.Crypto;
using UchArchiver.Core.Logging;
using UchArchiver.Core.Model;
using UchArchiver.Core.Storage;

namespace UchArchiver.Core.Tests;

public sealed class ArchiveNumbersTests : IDisposable
{
    private readonly TempDir _vaultDir = new();
    private readonly TempDir _e = new();
    private readonly TempDir _f = new();
    private readonly string _offline = Path.Combine(Path.GetTempPath(), "uch-offline-" + Guid.NewGuid());
    private readonly Vault _vault;
    private readonly VaultRepository _repo;
    private readonly ArchiveNumbers _numbers;
    private string _opensWith = "pw-Forest Pack";

    public ArchiveNumbersTests()
    {
        _vault = Vault.Create(Path.Combine(_vaultDir.Path, "vault.db"), "pw", KdfParams.Fast);
        _repo = new VaultRepository(_vault);
        _numbers = new ArchiveNumbers(_repo, new ConsoleLog(), (_, password) => password == _opensWith);
    }

    public void Dispose()
    {
        _vault.Dispose();
        _vaultDir.Dispose();
        _e.Dispose();
        _f.Dispose();
    }

    private string[] Roots => [_e.Path, _f.Path];

    private long Add(int number, string root, string name = "Forest Pack", string content = "c", NoteContent? note = null) =>
        _repo.AddArchive(VaultRepositoryTests.Rec(number, new ArchiveFields { Name = name }) with { Root = root },
            [VaultRepositoryTests.File("a.bin", content)], "pw-" + name,
            new Dictionary<string, byte[]> { ["a.bin"] = [1] }, new Dictionary<string, byte[]> { ["a.bin"] = [2] }, note);

    private static string[] Names(TempDir d) => Directory.GetFiles(d.Path).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray()!;

    private long Count(string table)
    {
        using var cmd = _vault.Connection.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM {table};";
        return (long)cmd.ExecuteScalar()!;
    }

    [Fact]
    public void LowestFree_SkipsVaultEntries_FilesOnAnyRoot_AndLeftoverParts()
    {
        Add(1, _offline);
        _e.File("00002.001", "x");
        _f.File("00003.002", "x");
        _f.File("00004.001.tmp", "x");
        _f.File("00006.001", "x");
        _f.File("00005.txt", "not an archive");
        Assert.Equal(5, _numbers.Usage(Roots).LowestFree());
    }

    [Fact]
    public void LowestFree_NothingUsed_Is1() => Assert.Equal(1, _numbers.Usage(Roots).LowestFree());

    [Fact]
    public void Unavailable_OnlyConfiguredRoots()
    {
        Add(1, _offline + "-old");
        Assert.Equal([_offline], _numbers.Usage([_e.Path, _offline]).Unavailable);
    }

    [Fact]
    public void Remove_DeletesEverythingOfTheEntry_FreesNumber_KeepsOthers()
    {
        var gone = Add(1, _e.Path, "Gone", "gone", new NoteContent("![](a.png)", new Dictionary<string, byte[]> { ["a.png"] = [9] }));
        var kept = Add(2, _e.Path, "Kept", "kept", new NoteContent("![](b.png)", new Dictionary<string, byte[]> { ["b.png"] = [8] }));
        _e.File("00002.001", "x");

        _numbers.Remove(gone, Roots);

        Assert.Equal(kept, Assert.Single(_repo.LoadAll()).Id);
        Assert.Equal((1L, 1L, 2L, 1L, 1L), (Count("archives"), Count("files"), Count("thumbs"), Count("notes"), Count("note_images")));
        Assert.Equal("pw-Kept", _repo.GetPassword(kept));
        Assert.Equal([8], _repo.LoadNoteImage(kept, "b.png"));
        Assert.Empty(_repo.FindDuplicates([VaultRepositoryTests.File("copy.bin", "gone")]));
        Assert.Equal(1, _numbers.Usage(Roots).LowestFree());
        Assert.Equal(["00002.001"], Names(_e));
    }

    [Theory]
    [InlineData("00001.001")]
    [InlineData("00001.002")]
    public void Remove_WhileAnyPartIsOnDisk_Refuses(string part)
    {
        var id = Add(1, _e.Path);
        var path = _f.File(part, "x");
        var ex = Assert.Throws<InvalidOperationException>(() => _numbers.Remove(id, Roots));
        Assert.Contains(path, ex.Message);
        Assert.Single(_repo.LoadAll());
    }

    [Fact]
    public void Remove_ItsLocationNotConnected_Refuses()
    {
        var id = Add(1, _offline);
        var ex = Assert.Throws<InvalidOperationException>(() => _numbers.Remove(id, Roots));
        Assert.Contains(_offline, ex.Message);
        Assert.Single(_repo.LoadAll());
    }

    [Fact]
    public void Change_RenamesAllParts_UpdatesVault_KeepsTheRest()
    {
        var id = Add(205, _e.Path);
        _e.File("00205.001", "one");
        _e.File("00205.002", "two");
        _e.File("00206.001", "other");

        _numbers.Change(id, 100, Roots);

        Assert.Equal(["00100.001", "00100.002", "00206.001"], Names(_e));
        Assert.Equal("two", File.ReadAllText(Path.Combine(_e.Path, "00100.002")));
        var stored = Assert.Single(_repo.LoadAll());
        Assert.Equal((id, 100, "Forest Pack"), (stored.Id, stored.Record.Number, stored.Record.Fields.Name));
        Assert.Equal("pw-Forest Pack", _repo.GetPassword(id));
    }

    [Fact]
    public void Change_FilesOfAnotherArchiveWithTheSameNumber_Refuses()
    {
        var id = Add(5, _e.Path);
        _f.File("00005.001", "an old archive that is not in the vault");
        _opensWith = "something else";
        Assert.Contains("Nothing was renamed", Assert.Throws<InvalidOperationException>(() => _numbers.Change(id, 1, Roots)).Message);
        Assert.Equal(["00005.001"], Names(_f));
        Assert.Equal(5, Assert.Single(_repo.LoadAll()).Record.Number);
    }

    [Fact]
    public void Remove_LocationSpelledDifferently_StillSeenAsNotConnected()
    {
        var id = Add(1, _offline);
        Assert.Throws<InvalidOperationException>(() => _numbers.Remove(id, [_offline.ToUpperInvariant() + Path.DirectorySeparatorChar]));
        Assert.Single(_repo.LoadAll());
    }

    [Fact]
    public void AddArchive_NumberTakenInVault_Throws()
    {
        Add(5, _e.Path);
        Assert.Throws<InvalidOperationException>(() => Add(5, _f.Path));
        Assert.Single(_repo.LoadAll());
    }

    [Fact]
    public void Change_ArchiveMovedToAnotherRoot_RenamesItThere()
    {
        var id = Add(5, _e.Path);
        _f.File("00005.001", "x");
        _numbers.Change(id, 1, Roots);
        Assert.Equal(["00001.001"], Names(_f));
    }

    [Fact]
    public void Change_ToTakenNumber_NamesTheHolder()
    {
        var id = Add(5, _e.Path);
        Add(1, _e.Path, "Missing One");
        _e.File("00005.001", "x");
        var old = _f.File("00002.001", "old archive");
        Assert.Contains("Missing One", Assert.Throws<InvalidOperationException>(() => _numbers.Change(id, 1, Roots)).Message);
        Assert.Contains(old, Assert.Throws<InvalidOperationException>(() => _numbers.Change(id, 2, Roots)).Message);
        Assert.Throws<InvalidOperationException>(() => _numbers.Change(id, 0, Roots));
        Assert.Throws<InvalidOperationException>(() => _numbers.Change(id, 100000, Roots));
        Assert.Equal(["00005.001"], Names(_e));
    }

    [Fact]
    public void Change_WithALocationNotConnected_Refuses()
    {
        var id = Add(5, _e.Path);
        _e.File("00005.001", "x");
        var ex = Assert.Throws<InvalidOperationException>(() => _numbers.Change(id, 1, [_e.Path, _offline]));
        Assert.Contains(_offline, ex.Message);
        Assert.Equal(["00005.001"], Names(_e));
    }

    [Fact]
    public void Change_MissingArchive_Refuses()
    {
        var id = Add(5, _e.Path);
        Assert.Throws<InvalidOperationException>(() => _numbers.Change(id, 1, Roots));
        Assert.Equal(5, Assert.Single(_repo.LoadAll()).Record.Number);
    }

    [Theory]
    [InlineData("00005.001")]
    [InlineData("00005.002")]
    [InlineData("00005.003")]
    public void Change_PartInUse_PutsEverythingBack(string locked)
    {
        var id = Add(5, _e.Path);
        foreach (var n in new[] { "00005.001", "00005.002", "00005.003" }) _e.File(n, n);
        using (new FileStream(Path.Combine(_e.Path, locked), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsAny<IOException>(() => _numbers.Change(id, 1, Roots));
        Assert.Equal(["00005.001", "00005.002", "00005.003"], Names(_e));
        Assert.Equal(5, Assert.Single(_repo.LoadAll()).Record.Number);
    }

    [Fact]
    public void Change_VaultUpdateFails_PutsFilesBack()
    {
        var id = Add(5, _e.Path);
        _e.File("00005.001", "x");
        using (var cmd = _vault.Connection.CreateCommand())
        {
            cmd.CommandText = "CREATE TRIGGER no_update BEFORE UPDATE ON archives BEGIN SELECT RAISE(ABORT, 'nope'); END;";
            cmd.ExecuteNonQuery();
        }
        Assert.ThrowsAny<Exception>(() => _numbers.Change(id, 1, Roots));
        Assert.Equal(["00005.001"], Names(_e));
    }

    [Fact]
    public void SetArchiveNumber_TakenInVault_Throws()
    {
        var id = Add(5, _e.Path);
        Add(6, _e.Path);
        Assert.Throws<InvalidOperationException>(() => _repo.SetArchiveNumber(id, 6));
    }
}
