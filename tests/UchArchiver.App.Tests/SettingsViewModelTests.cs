using UchArchiver.App.Services;
using UchArchiver.App.ViewModels;
using UchArchiver.Core.Crypto;
using UchArchiver.Core.Logging;
using UchArchiver.Core.Storage;
using UchArchiver.Core.Tests;

namespace UchArchiver.App.Tests;

public sealed class SettingsViewModelTests : IDisposable
{
    private static readonly string[] Locations = [@"E:\", @"F:\", @"H:\", @"G:\My Drive\ARCHIVES"];

    private readonly TempDir _base = new();
    private readonly AppSession _session;
    private readonly FakeDialogs _dialogs = new();

    public SettingsViewModelTests()
    {
        _session = new AppSession(_base.Path, new ConsoleLog());
        _session.CreateVault("password1", KdfParams.Fast);
        _session.SaveSettings(new VaultSettings { Roots = Locations });
    }

    public void Dispose()
    {
        _session.Dispose();
        _base.Dispose();
    }

    [Fact]
    public void StartsWithCurrentRoots() =>
        Assert.Equal(Locations, new SettingsViewModel(_session, _dialogs).Roots);

    [Fact]
    public void AddRoot_RejectsC()
    {
        var vm = new SettingsViewModel(_session, _dialogs);
        _dialogs.FolderToPick = @"C:\Archives";
        vm.AddRootCommand.Execute(null);
        Assert.Equal("Archive locations cannot be on drive C: or D:.", Assert.Single(_dialogs.Errors));
        Assert.DoesNotContain(@"C:\Archives", vm.Roots);
    }

    [Fact]
    public void AddRoot_IgnoresDuplicate_RemoveRoot()
    {
        var vm = new SettingsViewModel(_session, _dialogs);
        _dialogs.FolderToPick = @"e:\";
        vm.AddRootCommand.Execute(null);
        Assert.Equal(4, vm.Roots.Count);
        vm.RemoveRootCommand.Execute(@"F:\");
        Assert.DoesNotContain(@"F:\", vm.Roots);
    }

    [Fact]
    public async Task Save_Persists()
    {
        var vm = new SettingsViewModel(_session, _dialogs);
        var saved = false;
        vm.Saved += () => saved = true;
        _dialogs.FolderToPick = @"K:\Archive";
        vm.AddRootCommand.Execute(null);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.True(saved);
        Assert.Contains(@"K:\Archive", _session.Settings.Roots);
        Assert.Contains(@"K:\Archive", _session.Vault.LoadSettings()!.Roots);
    }

    [Fact]
    public async Task BackupFolder_ChooseSaveClear()
    {
        using var dest = new TempDir();
        var vm = new SettingsViewModel(_session, _dialogs);
        Assert.Null(vm.BackupFolder);
        _dialogs.FolderToPick = dest.Path;
        vm.ChooseBackupFolderCommand.Execute(null);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(dest.Path, _session.Settings.BackupFolder);
        Assert.Equal(Locations, _session.Settings.Roots);
        // Saving settings also refreshes the backup.
        Assert.True(File.Exists(Path.Combine(dest.Path, AppSession.BackupFileName)));

        var again = new SettingsViewModel(_session, _dialogs);
        Assert.Equal(dest.Path, again.BackupFolder);
        again.ClearBackupFolderCommand.Execute(null);
        await again.SaveCommand.ExecuteAsync(null);
        Assert.Null(_session.Settings.BackupFolder);
    }

    [Fact]
    public async Task BackupNow_SavesAndBacksUp()
    {
        using var dest = new TempDir();
        var vm = new SettingsViewModel(_session, _dialogs) { BackupFolder = dest.Path };
        await vm.BackupNowCommand.ExecuteAsync(null);
        Assert.Equal(dest.Path, _session.Settings.BackupFolder);
        Assert.True(File.Exists(Path.Combine(dest.Path, AppSession.BackupFileName)));
        Assert.Empty(_dialogs.Errors);
    }
}
