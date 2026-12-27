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
    // Plain tokens and field tokens ("field\u0001word") are kept in separate sorted lists, so a plain prefix
    // such as "cat" never matches the field name "category". Both lists are rebuilt lazily after additions
    // (one sort instead of an insertion per new token).
    private List<string> _plainSorted = [];
    private List<string> _fieldSorted = [];
    private bool _sortedDirty;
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

    /// <summary>Fields usable as <c>field:value</c> in a query.</summary>
    public static IReadOnlySet<string> SearchFields { get; } =
        new HashSet<string>(StringComparer.Ordinal) { "actor", "studio", "tag", "artist", "category", "name", "desc", "note", "file", "type" };

    private const char FieldSeparator = '\u0001';

    /// <summary>
    /// Splits a query into (field, word) pairs; field is "" for plain words. <c>field:value</c> and
    /// <c>field:"several words"</c> scope words to a field; an unknown field makes the term plain text.
    /// </summary>
    public static IReadOnlyList<(string Field, string Word)> ParseQuery(string query)
    {
        var result = new List<(string, string)>();
        foreach (var term in SplitTerms(query))
        {
            var colon = term.IndexOf(':');
            var field = colon > 0 ? Normalize(term[..colon]) : "";
            if (colon > 0 && SearchFields.Contains(field))
                result.AddRange(Tokenize(term[(colon + 1)..].Replace("\"", "")).Select(w => (field, w)));
            else
                result.AddRange(Tokenize(term.Replace("\"", "")).Select(w => ("", w)));
        }
        return result;
    }

    /// <summary>
    /// Files of an archive that match the query: every <c>file:</c> word and, when there are plain words,
    /// at least one of them. Empty when the query has neither.
    /// </summary>
    public static IReadOnlyList<string> MatchingFiles(StoredArchive archive, string query, int max = 20)
    {
        var terms = ParseQuery(query);
        var fileWords = terms.Where(t => t.Field == "file").Select(t => t.Word).ToList();
        var plainWords = terms.Where(t => t.Field == "").Select(t => t.Word).ToList();
        if (fileWords.Count == 0 && plainWords.Count == 0) return [];
        var result = new List<string>();
        foreach (var f in archive.Files)
        {
            var tokens = Tokenize(f.File.RelativePath).ToList();
            bool Has(string w) => tokens.Any(t => t.StartsWith(w, StringComparison.Ordinal));
            if (!fileWords.All(Has)) continue;
            if (plainWords.Count > 0 && !plainWords.Any(Has)) continue;
            result.Add(f.File.RelativePath);
            if (result.Count >= max) break;
        }
        return result;
    }

    public IReadOnlyList<StoredArchive> Search(string query)
    {
        var tokens = ParseQuery(query).Distinct()
            .Select(t => t.Field.Length == 0 ? t.Word : t.Field + FieldSeparator + t.Word).ToList();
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
                _sortedDirty = true;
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
        if (_sortedDirty)
        {
            _plainSorted = _postings.Keys.Where(k => k.IndexOf(FieldSeparator) < 0).Order(StringComparer.Ordinal).ToList();
            _fieldSorted = _postings.Keys.Where(k => k.IndexOf(FieldSeparator) >= 0).Order(StringComparer.Ordinal).ToList();
            _sortedDirty = false;
        }
        var sorted = prefix.IndexOf(FieldSeparator) >= 0 ? _fieldSorted : _plainSorted;
        var i = sorted.BinarySearch(prefix, StringComparer.Ordinal);
        if (i < 0) i = ~i;
        for (; i < sorted.Count && sorted[i].StartsWith(prefix, StringComparison.Ordinal); i++)
            result.UnionWith(_postings[sorted[i]]);
        return result;
    }

    private static IEnumerable<string> SplitTerms(string query)
    {
        var term = new System.Text.StringBuilder();
        var quoted = false;
        foreach (var c in query)
        {
            if (c == '"') quoted = !quoted;
            if (char.IsWhiteSpace(c) && !quoted)
            {
                if (term.Length > 0) yield return term.ToString();
                term.Clear();
            }
            else term.Append(c);
        }
        if (term.Length > 0) yield return term.ToString();
    }

    private static IEnumerable<string> TokensOf(StoredArchive a) =>
        PlainTokensOf(a).Concat(FieldTokensOf(a)).Concat(NoteTokensOf(a));

    /// <summary>Plain and field tokens together, so that each note is parsed only once.</summary>
    private static IEnumerable<string> NoteTokensOf(StoredArchive a) => a.Note is null ? []
        : Tokenize(Notes.NoteMarkdown.PlainText(a.Note)).Distinct().SelectMany(w => (string[])[w, "note" + FieldSeparator + w]);

    private static IEnumerable<string> FieldTokensOf(StoredArchive a)
    {
        var f = a.Record.Fields;
        IEnumerable<(string Field, string? Text)> texts =
        [
            ("name", f.Name), ("category", f.Category), ("desc", f.Description), ("studio", f.Studio), ("artist", f.Artist),
            .. f.Actors.Select(x => ("actor", (string?)x)), .. f.Tags.Select(x => ("tag", (string?)x)),
            ("type", a.Record.Type.ToString()),
            .. a.Files.Select(sf => ("file", (string?)sf.File.RelativePath)),
        ];
        return texts.Where(t => t.Text is not null).SelectMany(t => Tokenize(t.Text!).Select(w => t.Field + FieldSeparator + w));
    }

    private static IEnumerable<string> PlainTokensOf(StoredArchive a)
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

    // Turkish: dotted capital İ would otherwise lowercase to "i" + U+0307 and split the token, and people type
    // dotless ı for words stored with I (which lowercases to i): fold both to plain i.
    internal static string Normalize(string s) => s.Replace('\u0130', 'i').ToLowerInvariant().Replace('\u0131', 'i');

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
