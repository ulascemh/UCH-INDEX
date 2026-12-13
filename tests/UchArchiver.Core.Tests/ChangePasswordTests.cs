using Microsoft.Data.Sqlite;
using UchArchiver.Core.Crypto;
using UchArchiver.Core.Model;
using UchArchiver.Core.Storage;

namespace UchArchiver.Core.Tests;

public sealed class ChangePasswordTests : IDisposable
{
    private readonly TempDir _t = new();
    private string Db => Path.Combine(_t.Path, "vault.db");

    public void Dispose() => _t.Dispose();

    private Vault Seed()
    {
        var v = Vault.Create(Db, "old-password", KdfParams.Fast);
        var repo = new VaultRepository(v);
        repo.AddArchive(VaultRepositoryTests.Rec(4), [VaultRepositoryTests.File("a.mp4", "A"), VaultRepositoryTests.File("b.txt", "B")],
            "archive-pw-4", new Dictionary<string, byte[]> { ["a.mp4"] = [0xFF, 0xD8, 7] });
        v.SaveSettings(new VaultSettings { Roots = [@"E:\x"] });
        v.EnsureNextArchiveNumberAtLeast(12);
        return v;
    }

    [Fact]
    public void ChangePassword_ReopensWithNewOnly()
    {
        using (var v = Seed()) v.ChangePassword("old-password", "new-password", KdfParams.Fast);
        Assert.Throws<WrongPasswordException>(() => Vault.Open(Db, "old-password"));
        using var reopened = Vault.Open(Db, "new-password");
    }

    [Fact]
    public void ChangePassword_KeepsAllData_AndWorksInSameSession()
    {
        using (var v = Seed())
        {
            v.ChangePassword("old-password", "new-password", KdfParams.Fast);
            // The open vault keeps working with the new key.
            Assert.Equal("archive-pw-4", new VaultRepository(v).GetPassword(1));
        }
        using var r = Vault.Open(Db, "new-password");
        var repo = new VaultRepository(r);
        var a = Assert.Single(repo.LoadAll());
        Assert.Equal(VaultRepositoryTests.Rec(4).Fields.Actors, a.Record.Fields.Actors);
        Assert.Equal("archive-pw-4", repo.GetPassword(a.Id));
        Assert.Equal([0xFF, 0xD8, 7], repo.LoadThumbnail(a.Files.Single(f => f.HasThumbnail).Id));
        Assert.Contains(repo.LoadVocab(), x => x.Value == "Çağla Şen");
        Assert.Equal([@"E:\x"], r.LoadSettings()!.Roots);
        Assert.Equal(12, r.ReserveArchiveNumber());
    }

    [Fact]
    public void ChangePassword_DuplicatesStillFound()
    {
        using (var v = Seed()) v.ChangePassword("old-password", "new-password", KdfParams.Fast);
        using var r = Vault.Open(Db, "new-password");
        var dup = Assert.Single(new VaultRepository(r).FindDuplicates([VaultRepositoryTests.File("copy.mp4", "A")]));
        Assert.Equal([4], dup.ArchiveNumbers);
    }

    [Fact]
    public void ChangePassword_WrongCurrent_NothingChanges()
    {
        using (var v = Seed())
            Assert.Throws<WrongPasswordException>(() => v.ChangePassword("nope", "new-password", KdfParams.Fast));
        using var r = Vault.Open(Db, "old-password");
        Assert.Single(new VaultRepository(r).LoadAll());
    }

    [Fact]
    public void ChangePassword_FailureMidway_RollsBack()
    {
        using (var v = Seed())
        {
            using (var cmd = v.Connection.CreateCommand())
            {
                cmd.CommandText = "UPDATE files SET payload_enc = x'00112233445566778899AABBCCDDEEFF00112233' WHERE id = 2;";
                cmd.ExecuteNonQuery();
            }
            Assert.ThrowsAny<Exception>(() => v.ChangePassword("old-password", "new-password", KdfParams.Fast));
            // Still usable with the old key in this session.
            Assert.Equal("archive-pw-4", new VaultRepository(v).GetPassword(1));
        }
        SqliteConnection.ClearAllPools();
        Assert.Throws<WrongPasswordException>(() => Vault.Open(Db, "new-password"));
        using var r = Vault.Open(Db, "old-password");
    }
}
