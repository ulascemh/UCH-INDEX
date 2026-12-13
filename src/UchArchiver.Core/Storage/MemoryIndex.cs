using UchArchiver.Core.Model;

namespace UchArchiver.Core.Storage;

/// <summary>
/// Decrypted, in-memory search index built after unlock. Every query token must be a prefix of
/// some token of an archive (AND semantics). Also serves autocomplete suggestions.
/// </summary>
public sealed class MemoryIndex
{
    private readonly Dictionary<long, StoredArchive> _archives = [];
    private readonly Dictionary<string, HashSet<long>> _postings = new(StringComparer.Ordinal);
    private readonly List<string> _sortedTokens = [];
    private readonly Dictionary<string, List<string>> _vocab = new(StringComparer.Ordinal);
    private readonly HashSet<string> _vocabKeys = new(StringComparer.Ordinal);

    public static MemoryIndex Build(IEnumerable<StoredArchive> archives, IEnumerable<VocabEntry> vocab)
    {
        var idx = new MemoryIndex();
        foreach (var a in archives) idx.IndexArchive(a);
        idx.AddVocab(vocab);
        return idx;
    }

    public void Add(StoredArchive archive, IEnumerable<VocabEntry> newVocab)
    {
        IndexArchive(archive);
        AddVocab(newVocab);
    }

    public IReadOnlyList<StoredArchive> Search(string query)
    {
        var tokens = Tokenize(query).Distinct().ToList();
        IEnumerable<StoredArchive> hits;
        if (tokens.Count == 0)
        {
            hits = _archives.Values;
        }
        else
        {
            HashSet<long>? ids = null;
            foreach (var t in tokens)
            {
                var matched = IdsWithPrefix(t);
                if (ids is null) ids = matched;
                else ids.IntersectWith(matched);
                if (ids.Count == 0) return [];
            }
            hits = ids!.Select(id => _archives[id]);
        }
        return hits.OrderByDescending(a => a.Record.Number).ToList();
    }

    public IReadOnlyList<string> Suggest(string kind, string prefix, int max = 10)
    {
        var p = Normalize(prefix.Trim());
        if (p.Length == 0 || !_vocab.TryGetValue(kind, out var values)) return [];
        return values
            .Where(v => Normalize(v).StartsWith(p, StringComparison.Ordinal) || Tokenize(v).Any(w => w.StartsWith(p, StringComparison.Ordinal)))
            .Order(StringComparer.OrdinalIgnoreCase)
            .Take(max)
            .ToList();
    }

    private void IndexArchive(StoredArchive a)
    {
        _archives[a.Id] = a;
        foreach (var token in TokensOf(a).Distinct())
        {
            if (!_postings.TryGetValue(token, out var set))
            {
                _postings[token] = set = [];
                var pos = _sortedTokens.BinarySearch(token, StringComparer.Ordinal);
                _sortedTokens.Insert(~pos, token);
            }
            set.Add(a.Id);
        }
    }

    private void AddVocab(IEnumerable<VocabEntry> entries)
    {
        foreach (var v in entries)
        {
            if (!_vocabKeys.Add(v.Kind + "\0" + Normalize(v.Value))) continue;
            if (!_vocab.TryGetValue(v.Kind, out var list)) _vocab[v.Kind] = list = [];
            list.Add(v.Value);
        }
    }

    private HashSet<long> IdsWithPrefix(string prefix)
    {
        var result = new HashSet<long>();
        var i = _sortedTokens.BinarySearch(prefix, StringComparer.Ordinal);
        if (i < 0) i = ~i;
        for (; i < _sortedTokens.Count && _sortedTokens[i].StartsWith(prefix, StringComparison.Ordinal); i++)
            result.UnionWith(_postings[_sortedTokens[i]]);
        return result;
    }

    private static IEnumerable<string> TokensOf(StoredArchive a)
    {
        var f = a.Record.Fields;
        IEnumerable<string?> texts =
        [
            f.Name, f.Category, f.Description, f.Studio, f.Artist, .. f.Actors, .. f.Tags,
            Archive.ArchiveName.Base(a.Record.Number),
            .. a.Files.Select(sf => sf.File.RelativePath),
        ];
        return texts.Where(t => t is not null).SelectMany(t => Tokenize(t!));
    }

    // Turkish dotted capital I would otherwise lowercase to "i" + U+0307 and split the token.
    internal static string Normalize(string s) => s.Replace('\u0130', 'i').ToLowerInvariant();

    internal static IEnumerable<string> Tokenize(string text)
    {
        var lower = Normalize(text);
        var start = -1;
        for (var i = 0; i <= lower.Length; i++)
        {
            var isWord = i < lower.Length && char.IsLetterOrDigit(lower[i]);
            if (isWord && start < 0) start = i;
            else if (!isWord && start >= 0)
            {
                yield return lower[start..i];
                start = -1;
            }
        }
    }
}
