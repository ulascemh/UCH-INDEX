using UchArchiver.Core.Model;
using UchArchiver.Core.Storage;

namespace UchArchiver.Core.Tests;

public class MemoryIndexTests
{
    private static StoredArchive A(long id, int number, ArchiveFields fields, params string[] files) =>
        new(id, VaultRepositoryTests.Rec(number, fields),
            files.Select((f, i) => new StoredFile(id * 100 + i, VaultRepositoryTests.File(f, f))).ToList());

    private static readonly StoredArchive Drama = A(1, 3, new ArchiveFields { Tags = ["Drama"], Actors = ["Çağla Şen"], Studio = "İstanbul Films" }, "holiday_2019.mp4");
    private static readonly StoredArchive Comedy = A(2, 7, new ArchiveFields { Tags = ["Comedy", "Drama"], Actors = ["John Doe"] }, "sub/party.mkv");
    private static readonly StoredArchive Assets = A(3, 5, new ArchiveFields { Name = "Forest Pack", Category = "Textures", Description = "Mossy rocks" });

    private static MemoryIndex Build() => MemoryIndex.Build([Drama, Comedy, Assets],
        [new(VocabKinds.Actor, "John Doe"), new(VocabKinds.Actor, "Jane Roe"), new(VocabKinds.Actor, "Çağla Şen"),
         new(VocabKinds.Tag, "Drama"), new(VocabKinds.Tag, "Documentary"), new(VocabKinds.Tag, "Dance")]);

    private static int[] Numbers(IEnumerable<StoredArchive> r) => r.Select(a => a.Record.Number).ToArray();

    [Fact] public void Search_ByTagPrefix_Finds() => Assert.Equal([7, 3], Numbers(Build().Search("dra")));
    [Fact] public void Search_MultipleTokens_AreAnded() => Assert.Equal([7], Numbers(Build().Search("drama john")));
    [Fact] public void Search_ByFileName_Finds() => Assert.Equal([3], Numbers(Build().Search("holiday")));
    [Fact] public void Search_ByFileExtension_Finds() => Assert.Equal([7], Numbers(Build().Search("mkv")));
    [Fact] public void Search_TurkishCharacters() => Assert.Equal([3], Numbers(Build().Search("çağ")));
    [Fact] public void Search_TurkishDottedCapitalI() => Assert.Equal([3], Numbers(Build().Search("istanbul")));
    [Fact] public void Search_ByNumber() => Assert.Equal([7], Numbers(Build().Search("00007")));
    [Fact] public void Search_ByDescriptionAndCategory() => Assert.Equal([5], Numbers(Build().Search("mossy textures")));
    [Fact] public void Search_NoMatch_IsEmpty() => Assert.Empty(Build().Search("zzz"));
    [Fact] public void Search_Empty_ReturnsAllNewestFirst() => Assert.Equal([7, 5, 3], Numbers(Build().Search("  ")));

    [Fact] public void Suggest_MatchesWordStart() => Assert.Equal(["John Doe"], Build().Suggest(VocabKinds.Actor, "doe"));
    [Fact] public void Suggest_MatchesValueStart_CaseInsensitive() => Assert.Equal(["Jane Roe", "John Doe"], Build().Suggest(VocabKinds.Actor, "J"));
    [Fact] public void Suggest_RespectsKind() => Assert.Empty(Build().Suggest(VocabKinds.Tag, "john"));
    [Fact] public void Suggest_RespectsMax() => Assert.Equal(["Dance", "Documentary"], Build().Suggest(VocabKinds.Tag, "d", max: 2));
    [Fact] public void Suggest_EmptyPrefix_IsEmpty() => Assert.Empty(Build().Suggest(VocabKinds.Tag, ""));

    [Fact]
    public void Add_MakesArchiveSearchable_AndAddsVocab()
    {
        var idx = Build();
        idx.Add(A(4, 9, new ArchiveFields { Tags = ["Sci-Fi"] }, "star.mp4"), [new(VocabKinds.Tag, "Sci-Fi")]);
        Assert.Equal([9], Numbers(idx.Search("sci fi")));
        Assert.Equal(["Sci-Fi"], idx.Suggest(VocabKinds.Tag, "sci"));
    }
}
