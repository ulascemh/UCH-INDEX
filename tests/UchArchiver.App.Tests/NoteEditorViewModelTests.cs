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

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.AbsoluteUri;
            lock (Requests) Requests.Add(url);
            if (Hold is not null) await Hold.Task.WaitAsync(ct);
            return Pictures.TryGetValue(url, out var p) ? new(HttpStatusCode.OK) { Content = new ByteArrayContent(p) } : new(HttpStatusCode.NotFound);
        }

        public NoteImageFetcher Fetcher() => new(new HttpClient(this), ToolPaths.FfmpegExe());
    }

    private readonly Site _site = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly List<NoteContent> _saved = [];

    internal static NoteEditorViewModel Editor(FakeDialogs dialogs, Action<NoteContent> save) =>
        new("Notes", new NoteContent("", new Dictionary<string, byte[]>()), [], _ => null, new Site().Fetcher(), dialogs, save);

    private NoteEditorViewModel Vm(string text = "", params string[] stored) =>
        new("Notes", new NoteContent(text, new Dictionary<string, byte[]>()), stored, s => [9], _site.Fetcher(), _dialogs, _saved.Add);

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
}
