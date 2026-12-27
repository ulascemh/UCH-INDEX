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
    private readonly FakeRecycler _recycler = new();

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

    private NewArchiveViewModel Vm(Func<string, long>? free = null) => new(_session, _dialogs, _recycler, free ?? Free, compressionLevel: 1);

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
    public async Task FileTags_ReachTheArchive_AndSurviveChoosingTheSameFolderAgain()
    {
        _src.File("one.cbz", "1");
        _src.File(Path.Combine("sub", "two.cbz"), "2");
        var vm = Vm();
        _dialogs.FolderToPick = _src.Path;
        await vm.PickFolderCommand.ExecuteAsync(null);
        Assert.False(vm.CanTagFiles); // Resource
        vm.Type = WizardType.Media;
        Assert.True(vm.CanTagFiles);

        async Task TagSecond()
        {
            var editor = vm.CreateFileTagsEditor();
            Assert.Equal(["one.cbz", "sub/two.cbz"], editor.Files.Select(f => f.Path));
            editor.Files[1].IsSelected = true;
            editor.Input = "photoset";
            await editor.SaveCommand.ExecuteAsync(null);
        }
        await TagSecond();
        Assert.Equal("1 of 2 file(s) have their own tags", vm.FileTagsSummary);
        Assert.Equal("photoset", vm.CreateFileTagsEditor().Files[1].TagsText);
        _src.File("three.cbz", "3");
        await vm.PickFolderCommand.ExecuteAsync(null);
        Assert.Equal("1 of 3 file(s) have their own tags", vm.FileTagsSummary);
        Assert.Empty(_dialogs.Confirms);
        await vm.CreateCommand.ExecuteAsync(null);
        Assert.Empty(_dialogs.Errors);
        var tags = Assert.Single(_session.Archives).Files.ToDictionary(f => f.File.RelativePath, f => f.File.Tags);
        Assert.Equal(["photoset"], tags["sub/two.cbz"]);
        Assert.Empty(tags["one.cbz"]);
        Assert.Equal(["photoset"], _session.Index.Suggest(VocabKinds.Tag, "pho"));
    }

    [Fact]
    public async Task FileTags_AnotherFolder_OrClosing_AsksFirst()
    {
        using var other = new TempDir();
        other.File("x.cbz", "x");
        _src.File("one.cbz", "1");
        var vm = Vm();
        vm.Type = WizardType.Media;
        _dialogs.FolderToPick = _src.Path;
        await vm.PickFolderCommand.ExecuteAsync(null);
        Assert.True(vm.CanClose());
        var editor = vm.CreateFileTagsEditor();
        editor.Input = "manga";
        await editor.SaveCommand.ExecuteAsync(null);

        _dialogs.ConfirmAnswer = false;
        _dialogs.FolderToPick = other.Path;
        await vm.PickFolderCommand.ExecuteAsync(null);
        Assert.Equal(_src.Path, vm.SourceFolder);
        Assert.Equal("1 of 1 file(s) have their own tags", vm.FileTagsSummary);
        Assert.False(vm.CanClose());

        _dialogs.ConfirmAnswer = true;
        await vm.PickFolderCommand.ExecuteAsync(null);
        Assert.Equal(other.Path, vm.SourceFolder);
        Assert.Equal("0 of 1 file(s) have their own tags", vm.FileTagsSummary);
        Assert.Equal(3, _dialogs.Confirms.Count);
    }

    [Fact]
    public void Types_AreMediaResourceOther()
    {
        var vm = Vm();
        Assert.Equal([WizardType.Media, WizardType.Resource, WizardType.Other], vm.Types);
        Assert.Equal(WizardType.Resource, vm.Type);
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
        vm.Type = WizardType.Other;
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

    private async Task<NewArchiveViewModel> PickAsync(string folder, WizardType type)
    {
        var vm = Vm();
        vm.Type = type;
        _dialogs.FolderToPick = folder;
        await vm.PickFolderCommand.ExecuteAsync(null);
        return vm;
    }

    [Fact]
    public async Task Media_DetectsVideo_SetsSubtypeAndName()
    {
        using var media = new TempDir();
        media.File("Holiday/clip.MP4", "not really a video");
        var folder = Path.Combine(media.Path, "Holiday");
        var vm = await PickAsync(folder, WizardType.Media);
        Assert.Equal(Core.Media.MediaKind.Video, vm.DetectedMedia);
        Assert.Equal(ArchiveType.Video, vm.MediaSubtype);
        Assert.Equal("Holiday", vm.Name);
        Assert.Equal("Video archive", vm.MediaMessage);
        Assert.True(vm.CreateCommand.CanExecute(null));
    }

    [Fact]
    public async Task Media_Both_CreateDisabledUntilSubtypeChosen()
    {
        using var media = new TempDir();
        media.File("a.mkv", "v");
        media.File("b.cbz", "m");
        var vm = await PickAsync(media.Path, WizardType.Media);
        Assert.Null(vm.MediaSubtype);
        Assert.Equal("This folder has both videos and .cbz files: choose Video or Manga.", vm.MediaMessage);
        Assert.False(vm.CreateCommand.CanExecute(null));
        vm.MediaSubtype = ArchiveType.Manga;
        Assert.True(vm.CreateCommand.CanExecute(null));
    }

    [Fact]
    public async Task Media_None_ShowsMessage_CreateDisabled()
    {
        var vm = await PickAsync(_src.Path, WizardType.Media);
        Assert.Equal("This folder has no video or .cbz files.", vm.MediaMessage);
        Assert.False(vm.CreateCommand.CanExecute(null));
        vm.Type = WizardType.Other;
        Assert.True(vm.CreateCommand.CanExecute(null));
    }

    [Fact]
    public async Task Media_Video_Create_StoresActorsStudioTags()
    {
        using var media = new TempDir();
        media.File("clip.mp4", "not really a video");
        var vm = await PickAsync(media.Path, WizardType.Media);
        vm.Actors.Input = "Çağla Şen, Ann";
        vm.Actors.AddCommand.Execute(null);
        vm.Tags.Input = "beach";   // not added explicitly: Create picks up pending input
        vm.Studio = "Studio X";
        vm.Description = "Summer";

        await vm.CreateCommand.ExecuteAsync(null);

        Assert.Empty(_dialogs.Errors);
        var rec = Assert.Single(_session.Archives).Record;
        Assert.Equal(ArchiveType.Video, rec.Type);
        Assert.Equal(["Çağla Şen", "Ann"], rec.Fields.Actors);
        Assert.Equal(["beach"], rec.Fields.Tags);
        Assert.Equal("Studio X", rec.Fields.Studio);
        Assert.Equal("Summer", rec.Fields.Description);
        Assert.Equal(["Çağla Şen"], _session.Index.Suggest(VocabKinds.Actor, "ça"));
    }

    private async Task ArchiveExistingAsync()
    {
        var vm = await PickAsync(_src.Path, WizardType.Resource);
        await vm.CreateCommand.ExecuteAsync(null);
        Assert.Single(_session.Archives);
    }

    private async Task<(TempDir Dir, NewArchiveViewModel Vm)> PickWithDuplicateAsync()
    {
        await ArchiveExistingAsync();
        var dir = new TempDir();
        dir.File("copy-of-a.txt", "hello");
        dir.File("fresh.txt", "fresh");
        var vm = await PickAsync(dir.Path, WizardType.Resource);
        vm.PreventDuplicates = true;
        return (dir, vm);
    }

    [Fact]
    public async Task Resource_PreventDuplicatesOff_NoDialog()
    {
        await ArchiveExistingAsync();
        using var dir = new TempDir();
        dir.File("copy-of-a.txt", "hello");
        var vm = await PickAsync(dir.Path, WizardType.Resource);
        await vm.CreateCommand.ExecuteAsync(null);
        Assert.Empty(_dialogs.DuplicateDialogs);
        Assert.Equal(2, _session.Archives.Count);
    }

    [Fact]
    public async Task Duplicates_Cancel_NothingCreated()
    {
        var (dir, vm) = await PickWithDuplicateAsync();
        using var _ = dir;
        _dialogs.OnDuplicates = _ => null;
        await vm.CreateCommand.ExecuteAsync(null);
        var shown = Assert.Single(_dialogs.DuplicateDialogs);
        Assert.Equal("copy-of-a.txt", Assert.Single(shown).File.RelativePath);
        Assert.Single(_session.Archives);
        Assert.Empty(_recycler.Recycled);
        Assert.Single(_dialogs.Passwords);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task Duplicates_ExcludeAndRecycle_AfterCommitOnly()
    {
        var (dir, vm) = await PickWithDuplicateAsync();
        using var _ = dir;
        _dialogs.OnDuplicates = d => new DuplicateDecision(d.Select(x => x.File.RelativePath).ToHashSet(), true);
        await vm.CreateCommand.ExecuteAsync(null);
        Assert.Empty(_dialogs.Errors);
        Assert.Equal(2, _session.Archives.Count);
        var newest = _session.Archives.MaxBy(a => a.Record.Number)!;
        Assert.Equal(["fresh.txt"], newest.Files.Select(f => f.File.RelativePath));
        Assert.Equal([Path.Combine(dir.Path, "copy-of-a.txt")], _recycler.Recycled);
    }

    [Fact]
    public async Task Duplicates_FailureAfterDecision_NothingRecycled()
    {
        var (dir, vm) = await PickWithDuplicateAsync();
        using var _ = dir;
        _dialogs.OnDuplicates = d =>
        {
            Directory.Delete(_rootBig.Path, true);
            return new DuplicateDecision(d.Select(x => x.File.RelativePath).ToHashSet(), true);
        };
        await vm.CreateCommand.ExecuteAsync(null);
        Assert.Contains("Target folder not found", Assert.Single(_dialogs.Errors));
        Assert.Empty(_recycler.Recycled);
        Assert.Single(_session.Archives);
    }

    [Fact]
    public async Task Media_NameFollowsLatestFolder()
    {
        using var media = new TempDir();
        media.File("First/a.mp4", "v");
        media.File("Second/b.mp4", "v");
        var vm = Vm();
        vm.Name = "typed while in Resource mode";
        vm.Type = WizardType.Media;
        _dialogs.FolderToPick = Path.Combine(media.Path, "First");
        await vm.PickFolderCommand.ExecuteAsync(null);
        _dialogs.FolderToPick = Path.Combine(media.Path, "Second");
        await vm.PickFolderCommand.ExecuteAsync(null);
        await vm.CreateCommand.ExecuteAsync(null);
        Assert.Equal("Second", Assert.Single(_session.Archives).Record.Fields.Name);
    }

    [Fact]
    public async Task NewArchive_TriggersBackup()
    {
        using var dest = new TempDir();
        _session.SaveSettings(_session.Settings with { BackupFolder = dest.Path });
        var vm = await PickAsync(_src.Path, WizardType.Resource);
        await vm.CreateCommand.ExecuteAsync(null);
        Assert.Empty(_dialogs.Errors);
        Assert.True(File.Exists(Path.Combine(dest.Path, AppSession.BackupFileName)));
    }

    [Fact]
    public async Task Create_StoresNotesWithTheArchive()
    {
        var vm = Vm();
        _dialogs.FolderToPick = _src.Path;
        await vm.PickFolderCommand.ExecuteAsync(null);
        vm.Type = WizardType.Other;
        Assert.Equal("No notes", vm.NoteSummary);

        var editor = vm.CreateNoteEditor();
        editor.Markdown = "Two words " + await editor.AddPictureAsync(f => f.NormalizeAsync(ImageViewerTests.Jpeg(4, 4), CancellationToken.None));
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Equal("2 words, 1 picture(s)", vm.NoteSummary);
        // Reopened before the archive exists: text and picture are still there.
        Assert.NotNull(vm.CreateNoteEditor().Preview.LoadImage("picture-1"));

        await vm.CreateCommand.ExecuteAsync(null);
        var archive = Assert.Single(_session.Archives);
        Assert.StartsWith("Two words", archive.Note);
        Assert.Equal(ImageViewerTests.Jpeg(4, 4), _session.Repo.LoadNoteImage(archive.Id, "picture-1"));
    }
}
