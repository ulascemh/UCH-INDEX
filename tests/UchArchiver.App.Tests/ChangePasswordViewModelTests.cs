using UchArchiver.App.Services;
using UchArchiver.App.ViewModels;
using UchArchiver.Core.Crypto;
using UchArchiver.Core.Logging;
using UchArchiver.Core.Storage;
using UchArchiver.Core.Tests;

namespace UchArchiver.App.Tests;

public sealed class ChangePasswordViewModelTests : IDisposable
{
    private readonly TempDir _base = new();
    private readonly AppSession _session;

    public ChangePasswordViewModelTests()
    {
        _session = new AppSession(_base.Path, new ConsoleLog());
        _session.CreateVault("password1", KdfParams.Fast);
    }

    public void Dispose()
    {
        _session.Dispose();
        _base.Dispose();
    }

    private ChangePasswordViewModel Vm(string current, string next, string confirm) =>
        new(_session, KdfParams.Fast) { Current = current, New = next, Confirm = confirm };

    [Fact]
    public async Task TooShort()
    {
        var vm = Vm("password1", "short", "short");
        await vm.ChangeCommand.ExecuteAsync(null);
        Assert.Equal("The new password must be at least 8 characters.", vm.Error);
    }

    [Fact]
    public async Task Mismatch()
    {
        var vm = Vm("password1", "password-2", "password-3");
        await vm.ChangeCommand.ExecuteAsync(null);
        Assert.Equal("The new passwords do not match.", vm.Error);
    }

    [Fact]
    public async Task WrongCurrent()
    {
        var vm = Vm("wrong-one", "password-2", "password-2");
        await vm.ChangeCommand.ExecuteAsync(null);
        Assert.Equal("The current password is incorrect.", vm.Error);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task Success_RaisesChanged_VaultUsesNewPassword()
    {
        var vm = Vm("password1", "password-2", "password-2");
        var changed = false;
        vm.Changed += () => changed = true;
        await vm.ChangeCommand.ExecuteAsync(null);
        Assert.Null(vm.Error);
        Assert.True(changed);
        Assert.Contains(_session.Log.Snapshot(), e => e.Message == "Master password changed");
        _session.Dispose();
        using var reopened = new AppSession(_base.Path, new ConsoleLog());
        reopened.Unlock("password-2");
    }

    [Fact]
    public async Task Changed_RaisedAfterBusyCleared()
    {
        var vm = Vm("password1", "password-2", "password-2");
        bool? busyAtChanged = null;
        vm.Changed += () => busyAtChanged = vm.IsBusy;
        await vm.ChangeCommand.ExecuteAsync(null);
        Assert.False(busyAtChanged);
    }

    [Fact]
    public async Task BackupFailsAfterChange_UserIsWarned()
    {
        _session.SaveSettings(_session.Settings with { BackupFolder = Path.Combine(_base.Path, "missing") });
        var vm = Vm("password1", "password-2", "password-2");
        await vm.ChangeCommand.ExecuteAsync(null);
        Assert.Null(vm.Error);
        Assert.Contains("backup", vm.ResultMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("old password", vm.ResultMessage);
    }

    [Fact]
    public async Task NoBackupFolder_PlainSuccessMessage()
    {
        var vm = Vm("password1", "password-2", "password-2");
        await vm.ChangeCommand.ExecuteAsync(null);
        Assert.Equal("The master password was changed.", vm.ResultMessage);
    }
}
