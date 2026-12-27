using UchArchiver.App.Services;
using UchArchiver.App.ViewModels;
using UchArchiver.Core.Crypto;
using UchArchiver.Core.Logging;
using UchArchiver.Core.Archive;
using UchArchiver.Core.Model;
using UchArchiver.Core.Storage;
using UchArchiver.Core.Tests;

namespace UchArchiver.App.Tests;

public sealed class MainViewModelTests : IDisposable
{
    private readonly TempDir _base = new();
    private readonly TempDir _root = new();
    private readonly string _missingRoot = Path.Combine(Path.GetTempPath(), "uch-missing-" + Guid.NewGuid());
    private readonly ConsoleLog _log = new();
    private readonly AppSession _session;
    private readonly FakeDialogs _dialogs = new();
    private readonly FakeClipboard _clipboard = new();
    private readonly FakeLauncher _launcher = new();

    public MainViewModelTests()
    {
        _session = new AppSession(_base.Path, _log);
        _session.CreateVault("password1", KdfParams.Fast);
        _session.SaveSettings(new VaultSettings { Roots = [_root.Path, _missingRoot] });
        AddArchive(1, _root.Path, "Forest Pack", "Textures", "trees/oak.png");
        AddArchive(2, _missingRoot, "Family 2019", null, "beach.jpg");
        _root.File("00001.001", "x");
        _root.File("00009.001", "x");
        _session.Reload();
    }

    public void Dispose()
    {
        _session.Dispose();
        _base.Dispose();
        _root.Dispose();
    }

    private void AddArchive(int number, string root, string name, string? category, string file) =>
        _session.Repo.AddArchive(
            new ArchiveRecord(number, ArchiveType.Resource, root, 2048, 1, new DateTimeOffset(2026, 12, 13, 9, 30, 0, TimeSpan.Zero),
                new ArchiveFields { Name = name, Category = category, Description = "desc " + name }),
            [new HashedFile(file, 2048, new byte[32])], "pw-" + number);

    private MainViewModel Vm() => new(_session, _dialogs, new SecretClipboard(_clipboard), _launcher, new ConsoleViewModel(_log, a => a())) { ArchiveOpens = (_, _) => true };

    [Fact]
    public void Refresh_BuildsRootsFromLocator()
    {
        var vm = Vm();
        Assert.Equal(2, vm.Roots.Count);
        Assert.Equal(_root.Path, vm.Roots[0].Header);
        Assert.Equal(["00001 · Resource · Forest Pack", "00009 · not in vault"], vm.Roots[0].Children.Select(c => c.Header));
    }

    [Fact]
    public void UnavailableRoot_HeaderSaysNotConnected_ArchiveMissing()
    {
        var vm = Vm();
        Assert.Equal(_missingRoot + " (not connected)", vm.Roots[1].Header);
        Assert.Equal("00002 · Resource · Family 2019 (missing)", Assert.Single(vm.Roots[1].Children).Header);
    }

    [Fact]
    public void Select_ShowsDetails()
    {
        var vm = Vm();
        vm.Selected = vm.Roots[0].Children[0];
        var d = vm.Details!;
        Assert.Equal("00001 · Forest Pack", d.Title);
        var lines = d.Lines.ToDictionary(l => l.Key, l => l.Value);
        Assert.Equal("Resource", lines["Type"]);
        Assert.Equal(_root.Path, lines["Location"]);
        Assert.Equal("2 KB", lines["Size"]);
        Assert.Equal("Textures", lines["Category"]);
        Assert.Equal("desc Forest Pack", lines["Description"]);
        Assert.Equal("1", lines["Files"]);
        Assert.Equal(["trees/oak.png"], d.Files);
    }

    [Fact]
    public void Select_UnknownArchive_ShowsNotInVault()
    {
        var vm = Vm();
        vm.Selected = vm.Roots[0].Children[1];
        Assert.Equal("00009 · not in vault", vm.Details!.Title);
        Assert.Empty(vm.Details.Files);
    }

    [Fact]
    public void Search_FiltersResults_EmptyRestores()
    {
        var vm = Vm();
        vm.SearchText = "family";
        Assert.True(vm.IsSearching);
        Assert.Equal(["00002 · Family 2019"], vm.SearchResults.Select(r => r.Details.Title));
        vm.SearchText = "  ";
        Assert.False(vm.IsSearching);
        Assert.Empty(vm.SearchResults);
    }

    [Fact]
    public void Console_ReceivesLogLines_Capped()
    {
        var console = new ConsoleViewModel(_log, a => a());
        _log.Info("hello");
        Assert.Matches(@"^\d{2}:\d{2}:\d{2} INFO  hello$", console.Lines[^1]);
        for (var i = 0; i < 2100; i++) _log.Warn($"w{i}");
        Assert.Equal(ConsoleViewModel.MaxLines, console.Lines.Count);
        Assert.EndsWith("WARN  w2099", console.Lines[^1]);
    }

    [Fact]
    public void FormatBytes_Units()
    {
        Assert.Equal("512 B", Format.Bytes(512));
        Assert.Equal("2 KB", Format.Bytes(2048));
        Assert.Equal("1.5 MB", Format.Bytes(1572864));
        Assert.Equal("9.31 GB", Format.Bytes(10_000_000_000));
    }

    private ArchiveItem Ok(MainViewModel vm) => vm.Roots[0].Children[0];

    [Fact]
    public void Extract_LaunchesWithPasswordAndFolder()
    {
        var vm = Vm();
        _dialogs.FolderToPick = @"Z:\out dir";
        vm.ExtractCommand.Execute(Ok(vm));
        var spec = Assert.Single(_launcher.Started);
        Assert.EndsWith("7zG.exe", spec.FileName);
        Assert.Equal(["x", "-ppw-1", @"-oZ:\out dir", Path.Combine(_root.Path, "00001.001")], spec.Arguments);
        Assert.Contains(_log.Snapshot(), e => e.Message == @"Extracting 00001 to Z:\out dir");
    }

    [Fact]
    public void Extract_Cancelled_NoLaunch()
    {
        var vm = Vm();
        _dialogs.FolderToPick = null;
        vm.ExtractCommand.Execute(Ok(vm));
        Assert.Empty(_launcher.Started);
    }

    [Fact]
    public async Task Open_SetsClipboard_Launches_ClearsAfterDelay()
    {
        var gate = new TaskCompletionSource();
        var vm = Vm();
        vm.ClipboardDelay = _ => gate.Task;
        vm.OpenIn7ZipCommand.Execute(Ok(vm));
        Assert.Equal("pw-1", _clipboard.Text);
        var spec = Assert.Single(_launcher.Started);
        Assert.EndsWith("7zFM.exe", spec.FileName);
        Assert.Equal([Path.Combine(_root.Path, "00001.001")], spec.Arguments);
        gate.SetResult();
        await vm.PendingClipboardClear!;
        Assert.Equal("", _clipboard.Text);
    }

    [Fact]
    public async Task ClipboardGuard_DoesNotClearChangedClipboard()
    {
        var gate = new TaskCompletionSource();
        var clip = new FakeClipboard();
        clip.SetText("secret");
        var pending = ClipboardGuard.ClearLater(clip, "secret", TimeSpan.FromSeconds(60), _ => gate.Task);
        clip.SetText("user copied something else");
        gate.SetResult();
        await pending;
        Assert.Equal("user copied something else", clip.Text);
    }

    [Fact]
    public void CopyPassword_SetsClipboard()
    {
        var vm = Vm();
        vm.ClipboardDelay = _ => new TaskCompletionSource().Task;
        vm.CopyPasswordCommand.Execute(Ok(vm));
        Assert.Equal("pw-1", _clipboard.Text);
    }

    [Fact]
    public void Commands_DisabledForMissingOrUnknownArchive()
    {
        var vm = Vm();
        var missing = vm.Roots[1].Children[0];
        var unknown = vm.Roots[0].Children[1];
        foreach (var item in new[] { missing, unknown })
        {
            Assert.False(vm.ExtractCommand.CanExecute(item));
            Assert.False(vm.OpenIn7ZipCommand.CanExecute(item));
        }
        Assert.False(vm.CopyPasswordCommand.CanExecute(unknown));
        // The password is the user's fail-safe: available whenever the vault knows the archive.
        Assert.True(vm.CopyPasswordCommand.CanExecute(missing));
        Assert.True(vm.ExtractCommand.CanExecute(Ok(vm)));
    }

    [Fact]
    public void Log_NeverContainsPassword()
    {
        var vm = Vm();
        vm.ClipboardDelay = _ => new TaskCompletionSource().Task;
        _dialogs.FolderToPick = @"Z:\out";
        vm.ExtractCommand.Execute(Ok(vm));
        vm.OpenIn7ZipCommand.Execute(Ok(vm));
        vm.CopyPasswordCommand.Execute(Ok(vm));
        Assert.All(_log.Snapshot(), e => Assert.DoesNotContain("pw-1", e.Message));
    }

    [Fact]
    public void CopyPassword_MissingArchive_Works()
    {
        var vm = Vm();
        vm.ClipboardDelay = _ => new TaskCompletionSource().Task;
        vm.CopyPasswordCommand.Execute(vm.Roots[1].Children[0]);
        Assert.Equal("pw-2", _clipboard.Text);
    }

    [Fact]
    public void Secrets_UseHistoryExcludedSetter()
    {
        var vm = Vm();
        vm.ClipboardDelay = _ => new TaskCompletionSource().Task;
        vm.CopyPasswordCommand.Execute(Ok(vm));
        Assert.Equal(1, _clipboard.SecretWrites);
    }

    [Fact]
    public void SecretClipboard_ClearIfStillSecret()
    {
        var clip = new FakeClipboard();
        var secrets = new SecretClipboard(clip) { Delay = _ => new TaskCompletionSource().Task };
        secrets.Copy("s1");
        secrets.ClearIfStillSecret();
        Assert.Equal("", clip.Text);

        secrets.Copy("s2");
        clip.SetText("something else");
        secrets.ClearIfStillSecret();
        Assert.Equal("something else", clip.Text);
    }

    [Fact]
    public void Refresh_LearnsHighestNumberOnDisk()
    {
        _ = Vm();
        // Root holds 00001.001 and 00009.001: with a location unplugged, numbering continues after them.
        Assert.Equal(10, _session.Vault.NextArchiveNumber());
    }

    private long AddManga(int files, Func<int, string[]> tags, Func<int, bool>? cover = null)
    {
        var list = Enumerable.Range(0, files).Select(i => new HashedFile($"book{i:00}.cbz", 1, [(byte)i, .. new byte[31]]) { Tags = tags(i) }).ToList();
        var id = _session.Repo.AddArchive(new ArchiveRecord(8, ArchiveType.Manga, _missingRoot, 1, 1, DateTimeOffset.Now,
            new ArchiveFields { Name = "Works", Artist = "Mika" }), list, "pw",
            list.Where((_, i) => cover?.Invoke(i) ?? true).ToDictionary(f => f.RelativePath, f => new byte[] { 1 }));
        _session.Reload();
        return id;
    }

    [Fact]
    public void Search_FileTag_ShowsOnlyThoseFiles_WithCoversAndTags()
    {
        AddManga(10, i => i is 3 or 7 ? ["doujinshi", "color"] : ["manga"]);
        var vm = Vm();
        vm.SearchText = "doujinshi";
        var r = Assert.Single(vm.SearchResults);
        Assert.Equal(["book03.cbz", "book07.cbz"], r.MatchedFiles);
        Assert.Equal(["book03.cbz", "book07.cbz"], r.Previews.Select(p => p.Name));
        Assert.Equal("doujinshi, color", r.Previews[0].Tags);
        Assert.Null(r.MoreText);
    }

    [Fact]
    public void Search_FileTag_MatchWithoutCover_ShowsNoOtherCover()
    {
        AddManga(5, i => i == 4 ? ["photoset"] : [], cover: i => i != 4);
        var vm = Vm();
        vm.SearchText = "tag:photoset";
        var r = Assert.Single(vm.SearchResults);
        Assert.Equal(["book04.cbz"], r.MatchedFiles);
        Assert.Equal(["book04.cbz  ·  photoset"], r.MatchedLines);
        Assert.Empty(r.Previews);
    }

    [Fact]
    public void Search_FileTag_ManyMatches_SaysHowManyMore()
    {
        AddManga(30, _ => ["manga"]);
        var vm = Vm();
        vm.SearchText = "tag:manga";
        var r = Assert.Single(vm.SearchResults);
        Assert.Equal((20, 20, "…and 10 more file(s)"), (r.MatchedFiles.Count, r.Previews.Count, r.MoreText));
    }

    [Fact]
    public async Task EditFileTags_LocationUnplugged_SavesAndShows()
    {
        AddManga(2, _ => []);
        var vm = Vm();
        vm.Selected = vm.Roots[1].Children.Single(c => c.Archive.Number == 8);
        Assert.True(vm.CanEditFileTags);
        var editor = vm.CreateFileTagsEditor(vm.Selected)!;
        editor.Files[1].IsSelected = true;
        editor.Input = "artbook";
        await editor.SaveCommand.ExecuteAsync(null);
        await vm.FileTagsClosedAsync(editor);
        Assert.Equal([null, "artbook"], vm.Details!.Media.Select(m => m.Tags));
        vm.SearchText = "artbook";
        Assert.Equal(["book01.cbz"], Assert.Single(vm.SearchResults).MatchedFiles);
    }

    [Fact]
    public void EditFileTags_OnlyMediaArchives()
    {
        var vm = Vm();
        Assert.All(vm.Roots.SelectMany(r => r.Children), c => Assert.False(c.CanEditFileTags));
        Assert.Null(vm.CreateFileTagsEditor(Ok(vm)));
    }

    [Fact]
    public void Menu_RemoveOnlyWhenMissingOnAConnectedLocation_ChangeNumberOnlyWhenFound()
    {
        AddArchive(3, _root.Path, "Deleted", null, "a.txt");
        _session.Reload();
        var vm = Vm();
        var items = vm.Roots.SelectMany(r => r.Children).ToDictionary(c => c.Archive.Number);
        Assert.Equal((false, true), (items[1].CanRemoveFromVault, items[1].CanChangeNumber));
        Assert.Equal((false, false), (items[2].CanRemoveFromVault, items[2].CanChangeNumber)); // unplugged
        Assert.Equal((true, false), (items[3].CanRemoveFromVault, items[3].CanChangeNumber));
        Assert.Equal((false, false), (items[9].CanRemoveFromVault, items[9].CanChangeNumber)); // not in vault
    }

    [Fact]
    public async Task RemoveFromVault_AsksNamesUnpluggedLocations_ThenRemoves()
    {
        AddArchive(3, _root.Path, "Deleted", null, "a.txt");
        _session.Reload();
        var vm = Vm();
        var item = vm.Roots[0].Children.Single(c => c.Archive.Number == 3);
        vm.Selected = item;

        _dialogs.ConfirmAnswer = false;
        await vm.RemoveFromVaultAsync(item);
        Assert.Contains("Deleted", _dialogs.Confirms.Single());
        Assert.Contains(_missingRoot, _dialogs.Confirms.Single());
        Assert.Equal(3, _session.Archives.Count);

        _dialogs.ConfirmAnswer = true;
        await vm.RemoveFromVaultAsync(item);
        Assert.Equal([1, 2], _session.Archives.Select(a => a.Record.Number));
        Assert.DoesNotContain(vm.Roots[0].Children, c => c.Archive.Number == 3);
        Assert.Null(vm.Selected);
        Assert.Empty(_dialogs.Errors);
        Assert.False(vm.IsChangingArchive);
    }

    [Fact]
    public async Task RemoveFromVault_FilesCameBack_ShowsError_KeepsEntry()
    {
        AddArchive(3, _root.Path, "Deleted", null, "a.txt");
        _session.Reload();
        var vm = Vm();
        var item = vm.Roots[0].Children.Single(c => c.Archive.Number == 3);
        _root.File("00003.001", "restored");
        await vm.RemoveFromVaultAsync(item);
        Assert.Single(_dialogs.Errors);
        Assert.Equal(3, _session.Archives.Count);
        Assert.True(vm.Roots[0].Children.Single(c => c.Archive.Number == 3).IsOk);
    }

    [Fact]
    public async Task ChangeNumber_SuggestsLowestFree_RenamesAndSelects()
    {
        _session.SaveSettings(new VaultSettings { Roots = [_root.Path] });
        var vm = Vm();
        _dialogs.OnAskNumber = d =>
        {
            Assert.Equal("00003", d.Text); // 2 is in the vault, 1 and 9 are on disk
            Assert.True(d.CanSave);
            d.Text = "2";
            Assert.False(d.CanSave);
            Assert.Contains("Family 2019", d.Problem);
            d.Text = "4";
            return d.Number;
        };
        await vm.ChangeNumberAsync(Ok(vm));
        Assert.Empty(_dialogs.Errors);
        Assert.True(File.Exists(Path.Combine(_root.Path, "00004.001")));
        Assert.False(File.Exists(Path.Combine(_root.Path, "00001.001")));
        Assert.Equal("00004 · Resource · Forest Pack", vm.Selected!.Header);
        Assert.False(vm.IsChangingArchive);
    }

    [Fact]
    public async Task ChangeNumber_LocationNotConnected_ErrorBeforeAsking()
    {
        var vm = Vm();
        _dialogs.OnAskNumber = _ => throw new InvalidOperationException("must not ask");
        await vm.ChangeNumberAsync(Ok(vm));
        Assert.Contains(_missingRoot, Assert.Single(_dialogs.Errors));
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("abc", false)]
    [InlineData("-3", false)]
    [InlineData("0", false)]
    [InlineData("100000", false)]
    [InlineData("99999999999", false)]
    [InlineData("5", false)] // its own number
    [InlineData(" 00100 ", true)]
    public void ChangeNumberDialog_Input(string text, bool ok)
    {
        var usage = NumberUsage.Scan([], []);
        var d = new ChangeNumberViewModel(5, "Forest Pack", usage) { Text = text };
        Assert.Equal(ok, d.CanSave);
        Assert.Equal(ok ? 100 : null, d.Number);
    }

    private void AddVideoArchive(int number)
    {
        var hash = new byte[32];
        hash[0] = (byte)number;
        _session.Repo.AddArchive(
            new ArchiveRecord(number, ArchiveType.Video, _root.Path, 1288490189, 1, DateTimeOffset.Now, new ArchiveFields { Name = "Holiday", Tags = ["seaside"] }),
            [
                new HashedFile("movie.mp4", 1288490189, hash) { Video = new VideoInfo(5530, 29.97, 1920, 1080, "16:9") },
                new HashedFile("readme.txt", 10, new byte[32]),
            ],
            "pw", new Dictionary<string, byte[]> { ["movie.mp4"] = [0xFF, 0xD8, 1] });
        _root.File(ArchiveName.FirstVolume(number), "x");
        _session.Reload();
    }

    [Fact]
    public void Details_VideoArchive_ListsMediaWithInfo()
    {
        AddVideoArchive(3);
        var vm = Vm();
        vm.Selected = vm.Roots[0].Children.Single(c => c.Archive.Number == 3);
        var media = vm.Details!.Media;
        Assert.Equal(["movie.mp4", "readme.txt"], media.Select(m => m.Name));
        Assert.Equal("1.2 GB · 01:32:10 · 1920×1080 · 16:9 · 29.97 fps", media[0].Info);
        Assert.Equal("10 B", media[1].Info);
        Assert.Null(media[1].Thumbnail);
    }

    [Fact]
    public void Details_ResourceArchive_HasNoMedia()
    {
        var vm = Vm();
        vm.Selected = Ok(vm);
        Assert.Empty(vm.Details!.Media);
    }

    [Fact]
    public async Task Details_Thumbnail_LoadedInBackgroundOnce()
    {
        AddVideoArchive(3);
        var stored = _session.Archives.Single(a => a.Record.Number == 3);
        var calls = 0;
        var gate = new ManualResetEventSlim();
        var details = ArchiveDetails.From(stored, null, id => { gate.Wait(); calls++; return [1]; });
        var item = details.Media[0];
        var changed = 0;
        item.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MediaFileItem.Thumbnail)) changed++; };
        Assert.Equal(0, calls);
        // The first read starts loading off the UI thread and returns immediately.
        Assert.Null(item.Thumbnail);
        Assert.Null(item.Thumbnail);
        gate.Set();
        await item.ThumbnailLoad!;
        Assert.Equal([1], item.Thumbnail);
        Assert.Equal(1, calls);
        Assert.Equal(1, changed);
    }

    [Fact]
    public void SearchResults_HaveNoMedia()
    {
        AddVideoArchive(3);
        var vm = Vm();
        vm.SearchText = "holiday";
        Assert.Empty(Assert.Single(vm.SearchResults).Details.Media);
    }

    [Fact]
    public void Format_Duration()
    {
        Assert.Equal("00:00:10", Format.Duration(10));
        Assert.Equal("01:32:10", Format.Duration(5530.4));
        Assert.Equal("26:00:00", Format.Duration(93600));
    }

    [Fact]
    public void Search_ResultCarriesTreeItem_ActionsWork()
    {
        var vm = Vm();
        vm.ClipboardDelay = _ => new TaskCompletionSource().Task;
        vm.SearchText = "family";
        var result = Assert.Single(vm.SearchResults);
        Assert.Equal(2, result.Item.Archive.Number);
        vm.CopyPasswordCommand.Execute(result.Item);
        Assert.Equal("pw-2", _clipboard.Text);
    }

    [Fact]
    public void Search_ShowsMatchedFiles()
    {
        var vm = Vm();
        vm.SearchText = "oak";
        Assert.Equal(["trees/oak.png"], Assert.Single(vm.SearchResults).MatchedFiles);
        vm.SearchText = "name:forest";
        Assert.Empty(Assert.Single(vm.SearchResults).MatchedFiles);
    }

    [Fact]
    public void ShowDetails_ClearsSearch_SelectsItem()
    {
        var vm = Vm();
        vm.SearchText = "forest";
        vm.ShowDetailsCommand.Execute(Assert.Single(vm.SearchResults));
        Assert.False(vm.IsSearching);
        Assert.Equal("", vm.SearchText);
        Assert.Equal(1, vm.Selected!.Archive.Number);
        Assert.NotNull(vm.Details);
    }

    [Fact]
    public void CanCopyPassword_ForMissingArchive()
    {
        var vm = Vm();
        Assert.True(vm.Roots[1].Children[0].CanCopyPassword);
        Assert.False(vm.Roots[0].Children.Single(c => c.Archive.Number == 9).CanCopyPassword);
    }

    [Fact]
    public void Details_ManyMediaFiles_NotesHowManyShown()
    {
        var files = Enumerable.Range(0, 51).Select(i => { var h = new byte[32]; h[0] = (byte)i; h[1] = 9; return new HashedFile($"v{i:00}.mp4", 1, h); }).ToList();
        _session.Repo.AddArchive(new ArchiveRecord(4, ArchiveType.Video, _root.Path, 51, 1, DateTimeOffset.Now, new ArchiveFields { Name = "Many" }), files, "pw");
        _session.Reload();
        var details = ArchiveDetails.From(_session.Archives.Single(a => a.Record.Number == 4), null, _ => null);
        Assert.Equal(50, details.Media.Count);
        Assert.Contains(new KeyValuePair<string, string>("Shown", "First 50 of 51 files"), details.Lines);
    }

    private void AddVideos(int number, string name, int count, int withThumbs)
    {
        var files = Enumerable.Range(0, count).Select(i => { var h = new byte[32]; h[0] = (byte)i; h[1] = (byte)number; return new HashedFile($"clip{i:00}.mp4", 1, h); }).ToList();
        _session.Repo.AddArchive(new ArchiveRecord(number, ArchiveType.Video, _root.Path, count, 1, DateTimeOffset.Now, new ArchiveFields { Name = name, Tags = ["seaside"] }),
            files, "pw", files.Take(withThumbs).ToDictionary(f => f.RelativePath, f => new byte[] { (byte)number }));
        _session.Reload();
    }

    [Fact]
    public async Task Search_MediaResult_ShowsThumbnails()
    {
        AddVideos(5, "Holiday", 6, 6);
        var vm = Vm();
        vm.SearchText = "seaside";
        var result = Assert.Single(vm.SearchResults);
        Assert.Equal(SearchResult.MaxPreviews, result.Previews.Count);
        Assert.Equal("clip00.mp4", result.Previews[0].Name);
        _ = result.Previews[0].Thumbnail;
        await result.Previews[0].ThumbnailLoad!;
        Assert.Equal([5], result.Previews[0].Thumbnail);
    }

    [Fact]
    public async Task Viewer_CoversAllPicturesOfTheSameArchive()
    {
        AddVideos(5, "Other", 2, 2);
        AddVideos(6, "Holiday", 60, 55);
        var vm = Vm();
        vm.SearchText = "clip04";
        var viewer = vm.CreateViewer(Assert.Single(vm.SearchResults).Previews[0])!;
        Assert.Equal("clip04.mp4", viewer.Name);
        // Beyond the 50 files listed in the details, but only files that have a picture.
        Assert.Equal("5 / 55", viewer.Position);
        await viewer.Loading;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MainWindow_ClickingAPicture_OpensTheViewer(bool fromSearch) => ImageViewerTests.OnSta(() =>
    {
        var file = new HashedFile("clip.mp4", 1, new byte[32]);
        _session.Repo.AddArchive(new ArchiveRecord(7, ArchiveType.Video, _root.Path, 1, 1, DateTimeOffset.Now, new ArchiveFields { Name = "Clips" }),
            [file], "pw", new Dictionary<string, byte[]> { ["clip.mp4"] = ImageViewerTests.Jpeg(1280, 1080) },
            new Dictionary<string, byte[]> { ["clip.mp4"] = ImageViewerTests.Jpeg(5120, 4320) });
        _session.Reload();
        var vm = Vm();
        if (fromSearch) vm.SearchText = "clips"; else vm.Selected = vm.Roots[0].Children.Single(c => c.Archive.Number == 7);
        var main = new Views.MainWindow(vm);
        main.Show();
        System.Windows.Controls.Button? picture = null;
        ImageViewerTests.Wait(() => (picture = Descendants(main).OfType<System.Windows.Controls.Button>()
            .FirstOrDefault(b => b.DataContext is MediaFileItem && b.ActualWidth > 100 && b.IsVisible)) is not null);

        if (fromSearch) Assert.StartsWith(((MediaFileItem)picture!.DataContext).Info, (string)picture.ToolTip);
        // Focusing a picture must not scroll the page under it.
        var scrolls = 0;
        main.AddHandler(System.Windows.FrameworkElement.RequestBringIntoViewEvent, new System.Windows.RequestBringIntoViewEventHandler((_, _) => scrolls++));
        picture!.BringIntoView();
        Assert.Equal(0, scrolls);

        // The viewer is modal, so it is checked and closed from inside its message loop.
        var pixels = 0;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        timer.Tick += (_, _) =>
        {
            if (main.OwnedWindows.OfType<Views.ImageViewerWindow>().FirstOrDefault() is not { Picture.Source: System.Windows.Media.Imaging.BitmapSource s } viewer) return;
            timer.Stop();
            pixels = s.PixelWidth;
            ImageViewerTests.Press(viewer, System.Windows.Input.Key.Escape);
        };
        timer.Start();
        picture!.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Assert.Equal(5120, pixels);
        main.Close();
    });

    private static IEnumerable<System.Windows.DependencyObject> Descendants(System.Windows.DependencyObject root)
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var d in Descendants(child)) yield return d;
        }
    }

    [Fact]
    public async Task Notes_AddedToAnOldOfflineArchive_ShownSearchedAndBackedUp()
    {
        _session.SaveSettings(_session.Settings with { BackupFolder = _base.Path });
        var vm = Vm();
        Assert.False(vm.CanEditNotes);
        vm.Selected = Assert.Single(vm.Roots[1].Children);
        Assert.Null(vm.Details!.Note);
        Assert.Equal((true, "Add notes…"), (vm.CanEditNotes, vm.EditNotesText));

        var editor = (await vm.CreateNoteEditorAsync(vm.Selected))!;
        editor.Markdown = "# Zanzibar\n" + await editor.AddPictureAsync(f => f.NormalizeAsync(ImageViewerTests.Jpeg(4, 4), CancellationToken.None));
        await editor.SaveCommand.ExecuteAsync(null);
        await vm.NotesClosedAsync(editor);

        Assert.Equal(2, vm.Selected!.Archive.Number);
        Assert.StartsWith("# Zanzibar", vm.Details!.Note!.Markdown);
        Assert.Equal(ImageViewerTests.Jpeg(4, 4), vm.Details.Note.LoadImage("picture-1"));
        Assert.Equal("Edit notes…", vm.EditNotesText);
        Assert.True(File.Exists(Path.Combine(_base.Path, AppSession.BackupFileName)));
        vm.SearchText = "note:zanz";
        Assert.Null(Assert.Single(vm.SearchResults).Details.Note);
    }

    [Fact]
    public async Task Notes_NotForArchivesOutsideTheVault()
    {
        var vm = Vm();
        Assert.Null(await vm.CreateNoteEditorAsync(vm.Roots[0].Children.Single(c => c.Archive.Number == 9)));
    }

    [Fact]
    public void MainWindow_ShowsNotes() => ImageViewerTests.OnSta(() =>
    {
        var id = _session.Archives.Single(a => a.Record.Number == 1).Id;
        _session.Repo.SaveNote(id, new NoteContent(NoteViewTests.Sample,
            new Dictionary<string, byte[]> { ["https://s.com/cover.png"] = ImageViewerTests.Jpeg(900, 300) }));
        _session.Reload();
        var vm = Vm();
        vm.Selected = vm.Roots[0].Children[0];
        var main = new Views.MainWindow(vm) { Height = 1100 };
        main.Show();
        Views.NoteView? view = null;
        ImageViewerTests.Wait(() => (view = Descendants(main).OfType<Views.NoteView>().FirstOrDefault(v => v.Note is not null)) is { ActualHeight: > 300 }
            && NoteViewTests.All<System.Windows.Controls.Image>(view.Text!.Document).Any());
        main.Close();
    });

    [Fact]
    public void Viewer_FileWithoutPicture_IsNotOpened()
    {
        AddVideos(6, "Holiday", 2, 1);
        var vm = Vm();
        vm.Selected = vm.Roots[0].Children.Single(c => c.Archive.Number == 6);
        Assert.True(vm.Details!.Media[0].HasThumbnail);
        Assert.False(vm.Details.Media[1].HasThumbnail);
        Assert.Null(vm.CreateViewer(vm.Details.Media[1]));
    }

    [Fact]
    public void Search_MatchedMediaFiles_PreviewedFirst()
    {
        AddVideos(6, "Holiday", 6, 6);
        var vm = Vm();
        vm.SearchText = "clip04";
        Assert.Equal(["clip04.mp4"], Assert.Single(vm.SearchResults).Previews.Select(p => p.Name));
    }

    [Fact]
    public void Search_PreviewsOnlyFilesWithThumbnails_NoneForResource()
    {
        AddVideos(7, "Holiday", 6, 1);
        var vm = Vm();
        vm.SearchText = "holiday";
        Assert.Equal(["clip00.mp4"], Assert.Single(vm.SearchResults).Previews.Select(p => p.Name));
        vm.SearchText = "forest";
        Assert.Empty(Assert.Single(vm.SearchResults).Previews);
    }
}
