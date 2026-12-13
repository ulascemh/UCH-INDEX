using UchArchiver.App.Services;
using UchArchiver.App.ViewModels;
using UchArchiver.Core.Crypto;
using UchArchiver.Core.Logging;
using UchArchiver.Core.Model;
using UchArchiver.Core.Storage;
using UchArchiver.Core.Tests;

namespace UchArchiver.App.Tests;

[Collection("SevenZip")]
public sealed class NewArchiveViewModelTests : IDisposable
{
    private readonly TempDir _base = new();
    private readonly TempDir _src = new();
    private readonly TempDir _rootBig = new();
    private readonly TempDir _rootSmall = new();
    private readonly AppSession _session;
    private readonly FakeDialogs _dialogs = new();

    public NewArchiveViewModelTests()
    {
        _session = new AppSession(_base.Path, new ConsoleLog());
        _session.CreateVault("password1", KdfParams.Fast);
        _session.SaveSettings(new VaultSettings { Roots = [_rootBig.Path, _rootSmall.Path, @"Q:\not-mounted"] });
        _src.File("a.txt", "hello");
        _src.File(Path.Combine("sub", "b.txt"), "world");
    }

    public void Dispose()
    {
        _session.Dispose();
        _base.Dispose();
        _src.Dispose();
        _rootBig.Dispose();
        _rootSmall.Dispose();
    }

    private long Free(string root) => root == _rootSmall.Path ? 100 : long.MaxValue / 2;

    private NewArchiveViewModel Vm(Func<string, long>? free = null) => new(_session, _dialogs, free ?? Free, compressionLevel: 1);

    [Fact]
    public async Task Create_DisabledUntilFolderNameAndTarget()
    {
        var vm = Vm();
        Assert.False(vm.CreateCommand.CanExecute(null));
        _dialogs.FolderToPick = _src.Path;
        await vm.PickFolderCommand.ExecuteAsync(null);
        Assert.Equal(_src.Path, vm.SourceFolder);
        Assert.Equal(10, vm.SourceBytes);
        // Picking a folder pre-fills the name and the first target with enough space.
        Assert.Equal(Path.GetFileName(_src.Path), vm.Name);
        Assert.Equal(_rootBig.Path, vm.Target!.Root);
        Assert.True(vm.CreateCommand.CanExecute(null));
        vm.Name = "   ";
        Assert.False(vm.CreateCommand.CanExecute(null));
        vm.Name = "Family photos";
        vm.Target = vm.Targets.First(t => t.Root == _rootSmall.Path);
        Assert.False(vm.CreateCommand.CanExecute(null));
        vm.Target = null;
        Assert.False(vm.CreateCommand.CanExecute(null));
    }

    [Fact]
    public async Task Targets_ExcludeUnavailable_MarkInsufficientSpace()
    {
        var vm = Vm();
        _dialogs.FolderToPick = _src.Path;
        await vm.PickFolderCommand.ExecuteAsync(null);
        Assert.Equal([_rootBig.Path, _rootSmall.Path], vm.Targets.Select(t => t.Root));
        Assert.True(vm.Targets[0].Enough);
        Assert.False(vm.Targets[1].Enough);
        Assert.Contains("not enough space", vm.Targets[1].Label);
    }

    [Fact]
    public void Types_AreResourceAndOther()
    {
        var vm = Vm();
        Assert.Equal([ArchiveType.Resource, ArchiveType.Other], vm.Types);
        Assert.Equal(ArchiveType.Resource, vm.Type);
    }

    [Fact]
    public async Task Create_RunsJob_ShowsPasswordOnce_UpdatesIndex()
    {
        var vm = Vm();
        var completed = false;
        vm.Completed += () => completed = true;
        _dialogs.FolderToPick = _src.Path;
        await vm.PickFolderCommand.ExecuteAsync(null);
        vm.Name = "Forest Pack";
        vm.Category = "Textures";
        vm.Description = "Mossy rocks";
        vm.Type = ArchiveType.Other;
        vm.Target = vm.Targets[0];

        await vm.CreateCommand.ExecuteAsync(null);

        Assert.True(completed);
        Assert.Empty(_dialogs.Errors);
        var (number, password) = Assert.Single(_dialogs.Passwords);
        Assert.Equal(1, number);
        Assert.True(File.Exists(Path.Combine(_rootBig.Path, "00001.001")));
        var stored = Assert.Single(_session.Archives);
        Assert.Equal(ArchiveType.Other, stored.Record.Type);
        Assert.Equal("Textures", stored.Record.Fields.Category);
        Assert.Equal(password, _session.Repo.GetPassword(stored.Id));
        Assert.Single(_session.Index.Search("mossy"));
        Assert.Equal(["Textures"], _session.Index.Suggest(VocabKinds.Category, "tex"));
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task Create_Failure_ShowsError_NoPasswordDialog()
    {
        var vm = Vm();
        _dialogs.FolderToPick = _src.Path;
        await vm.PickFolderCommand.ExecuteAsync(null);
        vm.Name = "X";
        vm.Target = vm.Targets[0];
        Directory.Delete(_src.Path, true);

        await vm.CreateCommand.ExecuteAsync(null);

        Assert.Empty(_dialogs.Passwords);
        Assert.Contains("Source folder not found", Assert.Single(_dialogs.Errors));
        Assert.Empty(_session.Archives);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public void CategorySuggestions_FromVocabulary()
    {
        _session.Repo.AddArchive(new ArchiveRecord(1, ArchiveType.Resource, _rootBig.Path, 1, 1, DateTimeOffset.Now,
            new ArchiveFields { Category = "Textures" }), [new HashedFile("a", 1, new byte[32])], "p");
        _session.Reload();
        var vm = Vm();
        vm.Category = "te";
        Assert.Equal(["Textures"], vm.CategorySuggestions);
    }

    [Fact]
    public async Task Completed_RaisedAfterBusyCleared()
    {
        var vm = Vm();
        bool? busyAtCompleted = null;
        vm.Completed += () => busyAtCompleted = vm.IsBusy;
        _dialogs.FolderToPick = _src.Path;
        await vm.PickFolderCommand.ExecuteAsync(null);
        await vm.CreateCommand.ExecuteAsync(null);
        Assert.False(busyAtCompleted);
    }

    [Fact]
    public async Task FreeSpaceProbeThrows_TargetMarkedNotEnough()
    {
        var vm = Vm(_ => throw new IOException("device not ready"));
        _dialogs.FolderToPick = _src.Path;
        await vm.PickFolderCommand.ExecuteAsync(null);
        Assert.All(vm.Targets, t => Assert.False(t.Enough));
        Assert.False(vm.CreateCommand.CanExecute(null));
    }
}
