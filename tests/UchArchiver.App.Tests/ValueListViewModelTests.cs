using UchArchiver.App.ViewModels;
using UchArchiver.Core.Model;

namespace UchArchiver.App.Tests;

public class ValueListViewModelTests
{
    [Fact]
    public void Add_SplitsTrimsDedupes()
    {
        var vm = new ValueListViewModel(_ => []);
        vm.Input = "Ann, bob;  ann ,";
        vm.AddCommand.Execute(null);
        Assert.Equal(["Ann", "bob"], vm.Items);
        Assert.Equal("", vm.Input);
    }

    [Fact]
    public void Suggestions_FollowInput()
    {
        var vm = new ValueListViewModel(p => p == "be" ? ["beach"] : []);
        vm.Input = "be";
        Assert.Equal(["beach"], vm.Suggestions);
        vm.Input = "x";
        Assert.Empty(vm.Suggestions);
    }

    [Fact]
    public void Remove()
    {
        var vm = new ValueListViewModel(_ => []);
        vm.Input = "a, b";
        vm.AddCommand.Execute(null);
        vm.RemoveCommand.Execute("a");
        Assert.Equal(["b"], vm.Items);
    }
}

public class DuplicatesViewModelTests
{
    [Fact]
    public void Decision_ReflectsRows()
    {
        var vm = new DuplicatesViewModel(
        [
            new DuplicateFile(new HashedFile("a.mp4", 2048, new byte[32]), [3, 7]),
            new DuplicateFile(new HashedFile("b.mp4", 10, new byte[32]), [12]),
        ]);
        Assert.Equal("00003, 00007", vm.Rows[0].ArchivesText);
        Assert.Equal("2 KB", vm.Rows[0].SizeText);
        Assert.All(vm.Rows, r => Assert.True(r.Exclude));
        Assert.False(vm.RecycleExcluded);

        vm.Rows[1].Exclude = false;
        vm.RecycleExcluded = true;
        var d = vm.ToDecision();
        Assert.Equal(["a.mp4"], d.Excluded);
        Assert.True(d.RecycleExcluded);
    }
}
