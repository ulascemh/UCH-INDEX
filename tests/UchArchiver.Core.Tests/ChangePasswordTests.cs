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

    [Fact]
    public void ChangePassword_LargePictures_ReencryptedInSmallBatches()
    {
        using (var v = Seed())
        {
            var files = Enumerable.Range(0, 5).Select(i => VaultRepositoryTests.File($"f{i}.mp4", "content" + i)).ToList();
            new VaultRepository(v).AddArchive(VaultRepositoryTests.Rec(5), files, "pw5",
                files.ToDictionary(f => f.RelativePath, _ => new byte[] { 1 }),
                files.ToDictionary(f => f.RelativePath, f => Enumerable.Repeat((byte)f.RelativePath[1], 1000).ToArray()));
            v.ReencryptBatchBytes = 1500;
            v.ChangePassword("old-password", "new-password", KdfParams.Fast);
        }
        using var r = Vault.Open(Db, "new-password");
        var repo = new VaultRepository(r);
        foreach (var f in repo.LoadAll().Single(a => a.Record.Number == 5).Files)
        {
            Assert.Equal([1], repo.LoadThumbnail(f.Id));
            Assert.Equal(Enumerable.Repeat((byte)f.File.RelativePath[1], 1000), repo.LoadImage(f.Id)!);
        }
    }

    [Fact]
    public void ChangePassword_ManyRows_AllReencrypted()
    {
        using (var v = Seed())
        {
            var repo = new VaultRepository(v);
            var files = Enumerable.Range(0, 1200).Select(i => VaultRepositoryTests.File($"f{i}.bin", "content" + i)).ToList();
            repo.AddArchive(VaultRepositoryTests.Rec(5), files, "pw5",
                files.Take(700).ToDictionary(f => f.RelativePath, f => new byte[] { 1, 2, 3 }));
            v.ChangePassword("old-password", "new-password", KdfParams.Fast);
        }
        using var r = Vault.Open(Db, "new-password");
        var repo2 = new VaultRepository(r);
        var big = repo2.LoadAll().Single(a => a.Record.Number == 5);
        Assert.Equal(1200, big.Files.Count);
        Assert.Equal(700, big.Files.Count(f => f.HasThumbnail));
        Assert.Equal([1, 2, 3], repo2.LoadThumbnail(big.Files.Last(f => f.HasThumbnail).Id));
        Assert.Single(repo2.FindDuplicates([VaultRepositoryTests.File("again.bin", "content1199")]));
    }
}
