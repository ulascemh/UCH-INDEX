using System.Text;
using UchArchiver.Core.Crypto;
using UchArchiver.Core.Storage;

namespace UchArchiver.Core.Tests;

public class VaultTests
{
    private static string DbPath(TempDir t) => Path.Combine(t.Path, "vault.db");

    [Fact]
    public void Create_ThenOpen_WithSamePassword_Succeeds()
    {
        using var t = new TempDir();
        Assert.False(Vault.Exists(DbPath(t)));
        using (Vault.Create(DbPath(t), "pw", KdfParams.Fast)) { }
        Assert.True(Vault.Exists(DbPath(t)));
        using var v = Vault.Open(DbPath(t), "pw");
        Assert.Equal(32, v.Key.EncKey.Length);
    }

    [Fact]
    public void Open_SameKeyAsCreate()
    {
        using var t = new TempDir();
        byte[] enc;
        using (var v1 = Vault.Create(DbPath(t), "pw", KdfParams.Fast)) enc = v1.Key.EncKey.ToArray();
        using var v2 = Vault.Open(DbPath(t), "pw");
        Assert.True(v2.Key.EncKey.SequenceEqual(enc));
    }

    [Fact]
    public void Open_WrongPassword_ThrowsWrongPassword()
    {
        using var t = new TempDir();
        using (Vault.Create(DbPath(t), "pw", KdfParams.Fast)) { }
        Assert.Throws<WrongPasswordException>(() => Vault.Open(DbPath(t), "nope"));
    }

    [Fact]
    public void Create_WhenExists_Throws()
    {
        using var t = new TempDir();
        using (Vault.Create(DbPath(t), "pw", KdfParams.Fast)) { }
        Assert.Throws<IOException>(() => Vault.Create(DbPath(t), "pw", KdfParams.Fast));
    }

    [Fact]
    public void ReserveArchiveNumber_StartsAt1_Increments_PersistsAcrossReopen()
    {
        using var t = new TempDir();
        using (var v = Vault.Create(DbPath(t), "pw", KdfParams.Fast))
        {
            Assert.Equal(1, v.ReserveArchiveNumber());
            Assert.Equal(2, v.ReserveArchiveNumber());
        }
        using var v2 = Vault.Open(DbPath(t), "pw");
        Assert.Equal(3, v2.ReserveArchiveNumber());
    }

    [Fact]
    public void ReserveArchiveNumber_Past99999_Throws()
    {
        using var t = new TempDir();
        using var v = Vault.Create(DbPath(t), "pw", KdfParams.Fast);
        v.SetNextArchiveNumber(99999);
        Assert.Equal(99999, v.ReserveArchiveNumber());
        Assert.Throws<InvalidOperationException>(() => v.ReserveArchiveNumber());
    }

    [Fact]
    public void DbFile_DoesNotContainVerifierPlaintext()
    {
        using var t = new TempDir();
        using (var v = Vault.Create(DbPath(t), "pw", KdfParams.Fast)) v.ReserveArchiveNumber();
        var bytes = File.ReadAllBytes(DbPath(t));
        Assert.Equal(-1, bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes("UCH-ARCHIVER")));
    }

    [Fact]
    public void Dispose_ReleasesFile()
    {
        using var t = new TempDir();
        using (Vault.Create(DbPath(t), "pw", KdfParams.Fast)) { }
        File.Delete(DbPath(t));
        Assert.False(File.Exists(DbPath(t)));
    }

    [Fact]
    public void EnsureNextArchiveNumberAtLeast_OnlyMovesForward()
    {
        using var t = new TempDir();
        using var v = Vault.Create(DbPath(t), "pw", KdfParams.Fast);
        v.EnsureNextArchiveNumberAtLeast(701);
        Assert.Equal(701, v.ReserveArchiveNumber());
        v.EnsureNextArchiveNumberAtLeast(5);
        Assert.Equal(702, v.ReserveArchiveNumber());
    }

    [Fact]
    public void BackupTo_CreatesOpenableCopy_ReplacingOldOne()
    {
        using var t = new TempDir();
        using var dest = new TempDir();
        var backup = Path.Combine(dest.Path, "backup.db");
        File.WriteAllText(backup, "old backup");
        using (var v = Vault.Create(DbPath(t), "pw", KdfParams.Fast))
        {
            new VaultRepository(v).AddArchive(VaultRepositoryTests.Rec(3), [VaultRepositoryTests.File("a.mp4", "a")], "p3");
            v.BackupTo(backup);
        }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Assert.False(File.Exists(backup + ".tmp"));
        using var copy = Vault.Open(backup, "pw");
        Assert.Equal(3, Assert.Single(new VaultRepository(copy).LoadAll()).Record.Number);
    }

    [Fact]
    public void Open_AddsThumbnailIndex()
    {
        using var t = new TempDir();
        using (var v = Vault.Create(DbPath(t), "pw", KdfParams.Fast))
        using (var cmd = v.Connection.CreateCommand())
        {
            cmd.CommandText = "DROP INDEX IF EXISTS ix_thumbs_file;";
            cmd.ExecuteNonQuery();
        }
        using var reopened = Vault.Open(DbPath(t), "pw");
        using var q = reopened.Connection.CreateCommand();
        q.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = 'ix_thumbs_file';";
        Assert.Equal(1L, (long)q.ExecuteScalar()!);
    }
}
