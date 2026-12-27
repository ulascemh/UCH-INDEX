using UchArchiver.App.ViewModels;

namespace UchArchiver.App.Tests;

public sealed class FileTagsViewModelTests
{
    private readonly FakeDialogs _dialogs = new();
    private IReadOnlyDictionary<string, IReadOnlyList<string>>? _saved;

    private FileTagsViewModel Vm(params (string, IReadOnlyList<string>)[] files) =>
        new("Works", files, p => new[] { "manga", "photoset" }.Where(t => t.StartsWith(p, StringComparison.OrdinalIgnoreCase) && p.Length > 0).ToList(),
            _dialogs, tags => { _saved = tags; return Task.CompletedTask; });

    private FileTagsViewModel Three() => Vm(("a.cbz", ["manga"]), ("b.cbz", []), ("c.cbz", ["photoset", "color"]));

    [Fact]
    public async Task Add_GoesToSelectedFilesOnly_WithoutDuplicates()
    {
        var vm = Three();
        vm.Files[0].IsSelected = vm.Files[1].IsSelected = true;
        Assert.Equal("Tags for 2 selected files", vm.SelectionText);
        vm.Input = "Manga; color, ";
        vm.AddCommand.Execute(null);
        Assert.Equal("", vm.Input);
        Assert.Equal(["manga, color", "Manga, color", "photoset, color"], vm.Files.Select(f => f.TagsText));
        Assert.Equal(["manga (2)", "color (2)"], vm.SelectedTags.Select(t => t.Label));
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(["manga", "color"], _saved!["a.cbz"]);
        Assert.Equal(3, _saved.Count);
        Assert.True(vm.HasSaved);
    }

    [Fact]
    public void Remove_TakesTheTagFromAllSelectedFiles()
    {
        var vm = Vm(("a.cbz", ["Manga", "x"]), ("b.cbz", ["manga"]), ("c.cbz", ["manga"]));
        vm.Files[0].IsSelected = vm.Files[1].IsSelected = true;
        vm.RemoveCommand.Execute(vm.SelectedTags.First(t => t.Tag == "Manga"));
        Assert.Equal(["x", "", "manga"], vm.Files.Select(f => f.TagsText));
    }

    [Fact]
    public void SelectAll_AndNone()
    {
        var vm = Three();
        vm.SelectAllCommand.Execute(null);
        Assert.All(vm.Files, f => Assert.True(f.IsSelected));
        Assert.Equal("Tags for 3 selected files", vm.SelectionText);
        vm.SelectNoneCommand.Execute(null);
        Assert.Empty(vm.SelectedTags);
    }

    [Fact]
    public void SingleFile_IsSelectedAlready() => Assert.True(Assert.Single(Vm(("a.cbz", [])).Files).IsSelected);

    [Fact]
    public async Task Save_TypedButNotAdded_IsAdded_OrAsksForAFile()
    {
        var vm = Three();
        vm.Input = "color";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Null(_saved);
        Assert.Contains("Select", vm.Message);
        Assert.Equal("color", vm.Input);
        vm.Files[1].IsSelected = true;
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(["color"], _saved!["b.cbz"]);
    }

    [Fact]
    public void Suggestions_IncludeTagsUsedInThisList()
    {
        var vm = Three();
        vm.Input = "co";
        Assert.Equal(["color"], vm.Suggestions);
        vm.Input = "ph";
        Assert.Equal(["photoset"], vm.Suggestions);
    }

    [Fact]
    public void Suggestions_UnsavedTag_TurkishLetters()
    {
        var vm = Vm(("a.cbz", ["Idol", "\u0130zmir"]));
        vm.Input = "i";
        Assert.Equal(["Idol", "\u0130zmir"], vm.Suggestions);
    }

    [Fact]
    public async Task Close_AsksOnlyWithUnsavedChanges()
    {
        var vm = Three();
        _dialogs.ConfirmAnswer = false;
        Assert.True(vm.CanClose());
        vm.Files[1].IsSelected = true;
        vm.Input = "x";
        vm.AddCommand.Execute(null);
        Assert.False(vm.CanClose());
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.True(vm.CanClose());
    }

    [Fact]
    public async Task Save_Fails_ShowsError_StaysOpen()
    {
        var vm = new FileTagsViewModel("W", [("a.cbz", [])], _ => [], _dialogs, _ => throw new IOException("disk"));
        var completed = false;
        vm.Completed += () => completed = true;
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(["disk"], _dialogs.Errors);
        Assert.False(completed || vm.HasSaved || vm.IsBusy);
    }
}
