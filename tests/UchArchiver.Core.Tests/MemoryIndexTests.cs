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

    private static readonly StoredArchive AnnActor = A(10, 20, new ArchiveFields { Actors = ["Ann Lee"] }, "a.mp4");
    private static readonly StoredArchive AnnTag = A(11, 21, new ArchiveFields { Tags = ["annual"], Name = "foo bar" }, "b.mp4");
    private static readonly StoredArchive Trees = new(12, VaultRepositoryTests.Rec(22, new ArchiveFields { Name = "Forest" }) with { Type = ArchiveType.Resource },
        [new StoredFile(1, VaultRepositoryTests.File("trees/oak.png", "1")), new StoredFile(2, VaultRepositoryTests.File("rock.png", "2")),
         new StoredFile(3, VaultRepositoryTests.File("trees/oak_bark.jpg", "3"))]);

    private static MemoryIndex Fields() => MemoryIndex.Build([AnnActor, AnnTag, Trees], []);

    [Fact] public void Search_FieldActor_OnlyMatchesActors() => Assert.Equal([20], Numbers(Fields().Search("actor:ann")));
    [Fact] public void Search_FieldTag() => Assert.Equal([21], Numbers(Fields().Search("tag:ann")));
    [Fact] public void Search_QuotedValue() => Assert.Equal([20], Numbers(Fields().Search("actor:\"ann lee\"")));
    [Fact] public void Search_QuotedValue_AllWordsRequired() => Assert.Empty(Fields().Search("actor:\"ann zed\""));
    [Fact] public void Search_TypeField() => Assert.Equal([22], Numbers(Fields().Search("type:resource")));
    [Fact] public void Search_FieldAndPlainCombined() => Assert.Equal([22], Numbers(Fields().Search("file:oak forest")));
    [Fact] public void Search_UnknownField_IsPlainText() => Assert.Equal([21], Numbers(Fields().Search("foo:bar")));
    [Fact] public void Search_EmptyFieldValue_Ignored() => Assert.Equal([22, 21, 20], Numbers(Fields().Search("actor:")));

    [Fact]
    public void ParseQuery_SplitsFieldsAndQuotes() =>
        Assert.Equal([("actor", "ann"), ("actor", "lee"), ("", "drama"), ("", "foo"), ("", "bar")],
            MemoryIndex.ParseQuery("actor:\"Ann Lee\" drama foo:bar"));

    [Fact] public void MatchingFiles_PlainWords() => Assert.Equal(["trees/oak.png", "trees/oak_bark.jpg"], MemoryIndex.MatchingFiles(Trees, "oak"));
    [Fact] public void MatchingFiles_FileField() => Assert.Equal(["trees/oak_bark.jpg"], MemoryIndex.MatchingFiles(Trees, "file:bark"));
    [Fact] public void MatchingFiles_Max() => Assert.Single(MemoryIndex.MatchingFiles(Trees, "png jpg", max: 1));
    [Fact] public void MatchingFiles_NoFileTerms_Empty() => Assert.Empty(MemoryIndex.MatchingFiles(Trees, "name:forest"));

    [Theory]
    [InlineData("cat")]
    [InlineData("art")]
    [InlineData("fil")]
    [InlineData("typ")]
    [InlineData("name")]
    [InlineData("act")]
    public void Search_PlainWordStartingAFieldName_DoesNotMatchFields(string word) =>
        Assert.Empty(MemoryIndex.Build([A(30, 40, new ArchiveFields { Name = "Forest", Category = "Environment", Artist = "Bob", Actors = ["Zed"] }, "x.png")], [])
            .Search(word));

    [Fact]
    public void Search_TurkishDotlessI()
    {
        var idx = MemoryIndex.Build([A(31, 41, new ArchiveFields { Actors = ["Irmak Işıl"] })], [new(VocabKinds.Actor, "Irmak Işıl")]);
        Assert.Equal([41], Numbers(idx.Search("ırmak")));
        Assert.Equal([41], Numbers(idx.Search("ışıl")));
        Assert.Equal([41], Numbers(idx.Search("IŞIL")));
        Assert.Equal(["Irmak Işıl"], idx.Suggest(VocabKinds.Actor, "ış"));
    }

    [Fact]
    public void Build_ManyUniqueFileNames_IsFast()
    {
        var files = Enumerable.Range(0, 200_000).Select(i => new StoredFile(i, new HashedFile($"dir{i % 100}/file{i:000000}x{i * 7919 % 100000:00000}.png", 1, new byte[32]))).ToList();
        var archive = new StoredArchive(1, VaultRepositoryTests.Rec(1), files);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var idx = MemoryIndex.Build([archive], []);
        sw.Stop();
        Assert.Single(idx.Search("file000123x"));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"Build took {sw.Elapsed}");
    }
}
