using System.Net;
using System.Net.Http;
using UchArchiver.App.ViewModels;
using UchArchiver.Core.Archive;
using UchArchiver.Core.Model;
using UchArchiver.Core.Notes;

namespace UchArchiver.App.Tests;

public class NoteEditorViewModelTests
{
    internal sealed class Site : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        public Dictionary<string, byte[]> Pictures { get; } = [];
        public TaskCompletionSource? Hold { get; set; }
        public string? Broken { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.AbsoluteUri;
            lock (Requests) Requests.Add(url);
            if (url == Broken) throw new System.ComponentModel.Win32Exception(5);
            if (Hold is not null) await Hold.Task.WaitAsync(ct);
            return Pictures.TryGetValue(url, out var p) ? new(HttpStatusCode.OK) { Content = new ByteArrayContent(p) } : new(HttpStatusCode.NotFound);
        }

        public NoteImageFetcher Fetcher() => new(new HttpClient(this), ToolPaths.FfmpegExe());
    }

    private readonly Site _site = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly List<NoteContent> _saved = [];

    internal static NoteEditorViewModel Editor(FakeDialogs dialogs, Action<NoteContent> save) =>
        new("Notes", new NoteContent("", new Dictionary<string, byte[]>()), [], _ => null, new Site().Fetcher(), dialogs, n => { save(n); return Task.CompletedTask; });

    private NoteEditorViewModel Vm(string text = "", params string[] stored) =>
        new("Notes", new NoteContent(text, new Dictionary<string, byte[]>()), stored, s => [9], _site.Fetcher(), _dialogs, n => { _saved.Add(n); return Task.CompletedTask; });

    private static readonly byte[] Jpg = ImageViewerTests.Jpeg(4, 4);

    [Fact]
    public async Task Save_FetchesNewPicturesOnly_AndCompletes()
    {
        _site.Pictures["https://s.com/new.png"] = Jpg;
        var vm = Vm("", "https://s.com/old.png");
        var completed = 0;
        vm.Completed += () => completed++;
        vm.Markdown = "![a](https://s.com/new.png) ![a](https://s.com/new.png) ![b](https://s.com/old.png)";
        Assert.True(vm.IsDirty);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(["https://s.com/new.png"], _site.Requests);
        var note = Assert.Single(_saved);
        Assert.Equal(Jpg, Assert.Single(note.Images).Value);
        Assert.Equal((1, false, true), (completed, vm.IsDirty, vm.HasSaved));
    }

    [Fact]
    public async Task Save_WithMissingPictures_StillSaves_ThenTheyCanBeSupplied()
    {
        var vm = Vm();
        var completed = 0;
        vm.Completed += () => completed++;
        vm.Markdown = "text ![a](https://s.com/gone.png)";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Empty(Assert.Single(_saved).Images);
        Assert.Equal(new MissingPicture("https://s.com/gone.png", "The site refused the download (404)."), Assert.Single(vm.Missing));
        Assert.Equal(0, completed);

        await vm.ReplaceMissingAsync(vm.Missing[0], f => f.NormalizeAsync(Jpg, CancellationToken.None));
        Assert.Empty(vm.Missing);
        Assert.Equal(Jpg, vm.Preview.LoadImage("https://s.com/gone.png"));
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(Jpg, _saved[1].Images["https://s.com/gone.png"]);
        Assert.Equal((1, 1), (completed, _site.Requests.Count));
    }

    [Fact]
    public async Task EmbeddedPicture_IsMovedOutOfTheText()
    {
        var vm = Vm($"![a](data:image/jpeg;base64,{Convert.ToBase64String(Jpg)})");
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal("![a](picture-1)", Assert.Single(_saved).Markdown);
        Assert.Equal(Jpg, _saved[0].Images["picture-1"]);
        Assert.Empty(_site.Requests);
    }

    [Fact]
    public async Task EmbeddedPicture_ThatCannotBeShown_IsListedAsMissing()
    {
        var vm = Vm("text ![a](data:image/svg+xml;base64,PHN2Zz4=) ![b](data:image/png;base64,AQID)");
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal("text ![a](picture-1) ![b](picture-2)", Assert.Single(_saved).Markdown);
        Assert.Empty(_saved[0].Images);
        Assert.Equal(["picture-1", "picture-2"], vm.Missing.Select(m => m.Source).Order());
    }

    [Fact]
    public async Task StoredPicture_RemovedSavedAndPutBack_IsSavedAgain()
    {
        // The vault as it is: saving deletes pictures the text no longer uses.
        var vault = new Dictionary<string, byte[]> { ["picture-1"] = Jpg };
        var vm = new NoteEditorViewModel("Notes", new NoteContent("![](picture-1)", new Dictionary<string, byte[]>()), vault.Keys.ToList(),
            s => vault.GetValueOrDefault(s), _site.Fetcher(), _dialogs, n =>
            {
                var used = NoteMarkdown.ImageSources(n.Markdown);
                foreach (var gone in vault.Keys.Except(used).ToList()) vault.Remove(gone);
                foreach (var (source, bytes) in n.Images) vault[source] = bytes;
                return Task.CompletedTask;
            });
        vm.Markdown = "![](https://s.com/gone.png)";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Empty(vault);
        vm.Markdown = "![](picture-1)";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(Jpg, vault["picture-1"]);
    }

    [Fact]
    public async Task UnexpectedErrorForOnePicture_DoesNotStopTheSave()
    {
        _site.Pictures["https://s.com/ok.png"] = Jpg;
        _site.Broken = "https://s.com/bad.png";
        var vm = Vm("![](https://s.com/bad.png) ![](https://s.com/ok.png)");
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(["https://s.com/ok.png"], Assert.Single(_saved).Images.Keys);
        Assert.Equal("https://s.com/bad.png", Assert.Single(vm.Missing).Source);
    }

    [Fact]
    public async Task MissingPicture_GoesAway_WhenItsLineIsDeletedOrCorrected()
    {
        var vm = Vm("![](https://s.com/one.png)\n![](https://s.com/two.png)");
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.Missing.Count);
        vm.Markdown = "![](https://s.com/two.png)";
        Assert.Equal("https://s.com/two.png", Assert.Single(vm.Missing).Source);
        Assert.Contains("1 picture(s)", vm.Status);
        vm.Markdown = "![](https://s.com/corrected.png)";
        Assert.Empty(vm.Missing);
        Assert.Equal("", vm.Status);
    }

    [Fact]
    public async Task RemoveMissing_TakesThePictureOutOfTheText()
    {
        var vm = Vm("text ![](https://s.com/bad.png)");
        await vm.SaveCommand.ExecuteAsync(null);
        vm.RemoveMissing(vm.Missing[0]);
        Assert.Empty(vm.Missing);
        Assert.Equal("text ", vm.Markdown);
        Assert.True(vm.IsDirty);
    }

    [Fact]
    public async Task AddPicture_NeverReusesAName()
    {
        var vm = Vm("![x](picture-1)", "picture-2");
        Assert.Equal("![](picture-3)", await vm.AddPictureAsync(f => f.NormalizeAsync(Jpg, CancellationToken.None)));
        Assert.Equal("![](picture-4)", await vm.AddPictureAsync(f => f.NormalizeAsync(Jpg, CancellationToken.None)));
        Assert.Null(await vm.AddPictureAsync(f => f.NormalizeAsync([1, 2, 3], CancellationToken.None)));
        Assert.Single(_dialogs.Errors);
    }

    [Fact]
    public async Task ClosingWhileSaving_CancelsAndSavesNothing()
    {
        _site.Hold = new TaskCompletionSource();
        var vm = Vm();
        vm.Markdown = "![a](https://s.com/a.png)";
        var save = vm.SaveCommand.ExecuteAsync(null);
        Assert.True(vm.IsBusy);
        Assert.False(vm.CanClose());
        await save;
        Assert.Empty(_saved);
        Assert.True(vm.IsDirty);
    }

    [Fact]
    public async Task Closing_AsksOnlyWithUnsavedText()
    {
        _dialogs.ConfirmAnswer = false;
        var vm = Vm("old");
        Assert.True(vm.CanClose());
        vm.Markdown = "new";
        Assert.False(vm.CanClose());
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.True(vm.CanClose());
    }

    [Fact]
    public async Task FailedSave_KeepsTheText()
    {
        var vm = new NoteEditorViewModel("Notes", new NoteContent("x", new Dictionary<string, byte[]>()), [], _ => null, _site.Fetcher(), _dialogs,
            _ => throw new IOException("disk full"));
        vm.Markdown = "y";
        var completed = 0;
        vm.Completed += () => completed++;
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(["disk full"], _dialogs.Errors);
        Assert.Equal((0, true, false), (completed, vm.IsDirty, vm.HasSaved));
    }

    [Fact]
    public async Task WhilePicturesAreBeingAdded_SavingWaits_AndClosingAsks()
    {
        _dialogs.ConfirmAnswer = false;
        var vm = Vm("old");
        var adding = vm.BeginAdding();
        Assert.False(vm.SaveCommand.CanExecute(null));
        Assert.False(vm.CanClose());
        await vm.AddPictureAsync(f => f.NormalizeAsync(Jpg, CancellationToken.None));
        adding.Dispose();
        Assert.True(vm.SaveCommand.CanExecute(null));
        Assert.True(vm.CanClose());
        Assert.Equal("", vm.Status);
    }
}
