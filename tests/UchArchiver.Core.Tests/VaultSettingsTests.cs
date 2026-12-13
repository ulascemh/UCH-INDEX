using System.Text;
using UchArchiver.Core.Crypto;
using UchArchiver.Core.Model;
using UchArchiver.Core.Storage;

namespace UchArchiver.Core.Tests;

public class VaultSettingsTests
{
    private static string DbPath(TempDir t) => Path.Combine(t.Path, "vault.db");

    [Fact]
    public void LoadSettings_Fresh_IsNull()
    {
        using var t = new TempDir();
        using var v = Vault.Create(DbPath(t), "pw", KdfParams.Fast);
        Assert.Null(v.LoadSettings());
    }

    [Fact]
    public void SaveSettings_RoundTrips_AcrossReopen()
    {
        using var t = new TempDir();
        using (var v = Vault.Create(DbPath(t), "pw", KdfParams.Fast))
            v.SaveSettings(new VaultSettings { Roots = [@"E:\", @"G:\My Drive\ARCHIVES"] });
        using var v2 = Vault.Open(DbPath(t), "pw");
        Assert.Equal([@"E:\", @"G:\My Drive\ARCHIVES"], v2.LoadSettings()!.Roots);
    }

    [Fact]
    public void Settings_NotPlaintextInDb()
    {
        using var t = new TempDir();
        using (var v = Vault.Create(DbPath(t), "pw", KdfParams.Fast))
            v.SaveSettings(new VaultSettings { Roots = [@"Q:\SecretRoot"] });
        Assert.True(File.ReadAllBytes(DbPath(t)).AsSpan().IndexOf(Encoding.UTF8.GetBytes("SecretRoot")) < 0);
    }

    [Fact]
    public void DefaultRoots_AreTheFourArchiveLocations() =>
        Assert.Equal([@"E:\", @"F:\", @"H:\", @"G:\My Drive\ARCHIVES"], VaultSettings.DefaultRoots);

    [Theory]
    [InlineData(@"C:\", false)]
    [InlineData(@"c:\x", false)]
    [InlineData(@"D:\Data", false)]
    [InlineData("relative", false)]
    [InlineData("", false)]
    [InlineData(@"E:\", true)]
    [InlineData(@"G:\My Drive\ARCHIVES", true)]
    [InlineData(@"\\localhost\C$\x", false)]
    [InlineData(@"\\server\share", false)]
    [InlineData(@"\\?\C:\x", false)]
    [InlineData(@"\\.\C:\x", false)]
    [InlineData(@"\\?\E:\x", false)]
    public void IsAllowedRoot(string path, bool expected) => Assert.Equal(expected, VaultSettings.IsAllowedRoot(path));

    [Fact]
    public async Task Repository_ConcurrentAddAndRead_NoErrors()
    {
        using var t = new TempDir();
        using var v = Vault.Create(DbPath(t), "pw", KdfParams.Fast);
        var repo = new VaultRepository(v);
        var firstId = repo.AddArchive(VaultRepositoryTests.Rec(1), [VaultRepositoryTests.File("f0", "f0")], "p0");
        using var cts = new CancellationTokenSource();
        var writer = Task.Run(() =>
        {
            for (var i = 2; i <= 201; i++)
            {
                v.ReserveArchiveNumber();
                repo.AddArchive(VaultRepositoryTests.Rec(i), [VaultRepositoryTests.File($"f{i}", $"f{i}")], $"p{i}");
            }
            cts.Cancel();
        });
        var reader = Task.Run(() =>
        {
            while (!cts.IsCancellationRequested)
            {
                _ = repo.LoadAll();
                Assert.Equal("p0", repo.GetPassword(firstId));
                _ = repo.LoadVocab();
                _ = v.LoadSettings();
            }
        });
        await Task.WhenAll(writer, reader);
        Assert.Equal(201, repo.LoadAll().Count);
    }
}
