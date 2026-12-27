using UchArchiver.App.Services;
using UchArchiver.App.ViewModels;
using UchArchiver.Core.Crypto;
using UchArchiver.Core.Logging;
using UchArchiver.Core.Storage;
using UchArchiver.Core.Tests;

namespace UchArchiver.App.Tests;

public sealed class UnlockViewModelTests : IDisposable
{
    private readonly TempDir _t = new();
    private readonly AppSession _session;

    public UnlockViewModelTests() => _session = new AppSession(_t.Path, new ConsoleLog());

    public void Dispose()
    {
        _session.Dispose();
        _t.Dispose();
    }

    private UnlockViewModel Vm() => new(_session, KdfParams.Fast);

    [Fact]
    public async Task FirstRun_TooShort_ShowsError()
    {
        var vm = Vm();
        Assert.True(vm.IsFirstRun);
        vm.Password = "short";
        vm.Confirm = "short";
        await vm.SubmitCommand.ExecuteAsync(null);
        Assert.Equal("The master password must be at least 8 characters.", vm.Error);
        Assert.False(_session.IsUnlocked);
    }

    [Fact]
    public async Task FirstRun_Mismatch_ShowsError()
    {
        var vm = Vm();
        vm.Password = "password1";
        vm.Confirm = "password2";
        await vm.SubmitCommand.ExecuteAsync(null);
        Assert.Equal("The passwords do not match.", vm.Error);
        Assert.False(_session.VaultExists);
    }

    [Fact]
    public async Task FirstRun_Valid_CreatesVault_WithoutLocations_RaisesSucceeded()
    {
        var vm = Vm();
        var raised = false;
        vm.Succeeded += () => raised = true;
        vm.Password = "password1";
        vm.Confirm = "password1";
        await vm.SubmitCommand.ExecuteAsync(null);
        Assert.True(raised);
        Assert.Null(vm.Error);
        Assert.True(_session.IsUnlocked);
        // The user picks the locations: nothing is scanned, so numbering starts at 1.
        Assert.Empty(_session.Settings.Roots);
        Assert.Empty(_session.Vault.LoadSettings()!.Roots);
        Assert.Equal(1, _session.Vault.ReserveArchiveNumber());
    }

    [Fact]
    public async Task Unlock_Wrong_ShowsError_ClearsPassword_CanRetry()
    {
        using (var s = new AppSession(_t.Path, new ConsoleLog())) s.CreateVault("password1", KdfParams.Fast);
        var vm = Vm();
        Assert.False(vm.IsFirstRun);
        var raised = 0;
        vm.Succeeded += () => raised++;

        vm.Password = "wrong-one";
        await vm.SubmitCommand.ExecuteAsync(null);
        Assert.Equal("Wrong master password.", vm.Error);
        Assert.Equal("", vm.Password);
        Assert.Equal(0, raised);

        vm.Password = "password1";
        await vm.SubmitCommand.ExecuteAsync(null);
        Assert.Null(vm.Error);
        Assert.Equal(1, raised);
        Assert.True(_session.IsUnlocked);
    }

    [Fact]
    public async Task IsBusy_FalseAfterSubmit()
    {
        var vm = Vm();
        vm.Password = "password1";
        vm.Confirm = "password1";
        await vm.SubmitCommand.ExecuteAsync(null);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public void CanClose_FalseWhileBusy()
    {
        var vm = new UnlockViewModel(_session, KdfParams.Fast);
        Assert.True(vm.CanClose);
        vm.IsBusy = true;
        Assert.False(vm.CanClose);
    }

    [Fact]
    public async Task Succeeded_RaisedWhenWindowMayClose()
    {
        var vm = new UnlockViewModel(_session, KdfParams.Fast) { Password = "password1", Confirm = "password1" };
        bool? canCloseAtSuccess = null;
        vm.Succeeded += () => canCloseAtSuccess = vm.CanClose;
        await vm.SubmitCommand.ExecuteAsync(null);
        Assert.True(canCloseAtSuccess);
    }
}
