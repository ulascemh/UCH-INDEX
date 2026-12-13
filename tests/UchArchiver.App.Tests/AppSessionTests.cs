using UchArchiver.App.Services;
using UchArchiver.Core.Crypto;
using UchArchiver.Core.Logging;
using UchArchiver.Core.Storage;
using UchArchiver.Core.Tests;

namespace UchArchiver.App.Tests;

public class AppSessionTests
{
    [Fact]
    public void CreateVault_ThenUnlock_LoadsIndex()
    {
        using var t = new TempDir();
        using (var s = new AppSession(t.Path, new ConsoleLog()))
        {
            Assert.False(s.VaultExists);
            s.CreateVault("password1", KdfParams.Fast);
            Assert.True(s.IsUnlocked);
            Assert.True(File.Exists(Path.Combine(t.Path, "vault.db")));
            s.Repo.AddArchive(new(1, Core.Model.ArchiveType.Other, @"E:\", 1, 1, DateTimeOffset.Now,
                new Core.Model.ArchiveFields { Name = "Forest Pack" }), [new("a.txt", 1, new byte[32])], "pw");
        }
        using var s2 = new AppSession(t.Path, new ConsoleLog());
        Assert.True(s2.VaultExists);
        s2.Unlock("password1");
        Assert.Single(s2.Archives);
        Assert.Single(s2.Index.Search("forest"));
    }

    [Fact]
    public void Unlock_WrongPassword_Throws_SessionStaysLocked()
    {
        using var t = new TempDir();
        using (var s = new AppSession(t.Path, new ConsoleLog())) s.CreateVault("password1", KdfParams.Fast);
        using var s2 = new AppSession(t.Path, new ConsoleLog());
        Assert.Throws<WrongPasswordException>(() => s2.Unlock("nope"));
        Assert.False(s2.IsUnlocked);
        s2.Unlock("password1");
        Assert.True(s2.IsUnlocked);
    }

    [Fact]
    public void Settings_DefaultRoots_UntilSaved()
    {
        using var t = new TempDir();
        using var s = new AppSession(t.Path, new ConsoleLog());
        s.CreateVault("password1", KdfParams.Fast);
        Assert.Equal(VaultSettings.DefaultRoots, s.Settings.Roots);
        s.SaveSettings(new VaultSettings { Roots = [@"F:\"] });
        Assert.Equal([@"F:\"], s.Settings.Roots);
    }

    [Fact]
    public void Unlock_WritesLogFile()
    {
        using var t = new TempDir();
        using (var s = new AppSession(t.Path, new ConsoleLog())) s.CreateVault("password1", KdfParams.Fast);
        var logs = Path.Combine(t.Path, "logs");
        Assert.True(Directory.Exists(logs));
        Assert.Contains("Vault created", File.ReadAllText(Directory.GetFiles(logs).Single()));
    }

    [Fact]
    public void Reload_PicksUpNewArchives()
    {
        using var t = new TempDir();
        using var s = new AppSession(t.Path, new ConsoleLog());
        s.CreateVault("password1", KdfParams.Fast);
        Assert.Empty(s.Archives);
        s.Repo.AddArchive(new(1, Core.Model.ArchiveType.Other, @"E:\", 1, 1, DateTimeOffset.Now,
            new Core.Model.ArchiveFields { Name = "Late" }), [new("a.txt", 1, new byte[32])], "pw");
        s.Reload();
        Assert.Single(s.Archives);
        Assert.Single(s.Index.Search("late"));
    }

    private static AppSession NewSession(TempDir dir)
    {
        var s = new AppSession(dir.Path, new ConsoleLog());
        s.CreateVault("password1", KdfParams.Fast);
        return s;
    }

    [Fact]
    public void Backup_NoFolder_ReturnsFalse()
    {
        using var dir = new TempDir();
        using var s = NewSession(dir);
        Assert.False(s.Backup());
    }

    [Fact]
    public void Backup_MissingFolder_Warns()
    {
        using var dir = new TempDir();
        using var s = NewSession(dir);
        s.SaveSettings(s.Settings with { BackupFolder = Path.Combine(dir.Path, "gone") });
        Assert.False(s.Backup());
        Assert.Contains(s.Log.Snapshot(), e => e.Level == LogLevel.Warn && e.Message.StartsWith("Vault backup failed"));
    }

    [Fact]
    public void Backup_WritesCopy_AndChangePasswordBacksUp()
    {
        using var dir = new TempDir();
        using var dest = new TempDir();
        using var s = NewSession(dir);
        s.SaveSettings(s.Settings with { BackupFolder = dest.Path });
        var file = Path.Combine(dest.Path, AppSession.BackupFileName);
        Assert.True(s.Backup());
        Assert.True(File.Exists(file));
        File.Delete(file);
        s.ChangePassword("password1", "password-2", KdfParams.Fast);
        Assert.True(File.Exists(file));
        Assert.Contains(s.Log.Snapshot(), e => e.Message == $"Vault backed up to {file}");
    }

    [Fact]
    public async Task BackupAsync_RunsOffCallerThread_WritesCopy()
    {
        using var dir = new TempDir();
        using var dest = new TempDir();
        using var s = NewSession(dir);
        s.SaveSettings(s.Settings with { BackupFolder = dest.Path });
        Assert.True(await s.BackupAsync());
        Assert.True(File.Exists(Path.Combine(dest.Path, AppSession.BackupFileName)));
    }
}
