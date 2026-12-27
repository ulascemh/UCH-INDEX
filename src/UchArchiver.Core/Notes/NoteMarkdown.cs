using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace UchArchiver.Core.Notes;

/// <summary>Reads the Markdown of notes: its pictures and its words.</summary>
public static partial class NoteMarkdown
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseYamlFrontMatter().UsePipeTables().UseEmphasisExtras().UseTaskLists().UseAutoLinks().UsePreciseSourceLocation().Build();

    /// <summary>The parsed note, or null when it is nested too deeply to be real text (show it as plain text).</summary>
    public static MarkdownDocument? Parse(string markdown)
    {
        try { return Markdown.Parse(markdown, Pipeline); }
        catch (ArgumentException) { return null; }
    }

    /// <summary>The pictures of a note exactly as its text refers to them (links or names), each once, in order.</summary>
    public static IReadOnlyList<string> ImageSources(string markdown)
    {
        if (Parse(markdown) is not { } doc) return [];
        var found = new List<string>();
        foreach (var node in doc.Descendants())
        {
            switch (node)
            {
                case LinkInline { IsImage: true, Url: { Length: > 0 } url }: found.Add(url); break;
                case HtmlInline html: found.AddRange(HtmlImages(html.Tag)); break;
                case HtmlBlock block: found.AddRange(HtmlImages(block.Lines.ToString())); break;
            }
        }
        return found.Distinct(StringComparer.Ordinal).ToList();
    }

    public static IReadOnlyList<string> HtmlImages(string html)
    {
        try
        {
            return HtmlImage().Matches(html).Select(m => WebUtility.HtmlDecode(m.Groups["src"].Value).Trim()).Where(x => x.Length > 0).ToList();
        }
        catch (RegexMatchTimeoutException) { return []; }
    }

    /// <summary>The text without any use of one picture.</summary>
    public static string RemoveImage(string markdown, string source)
    {
        if (Parse(markdown) is not { } doc) return markdown;
        var spans = new List<(int Start, int Length)>();
        foreach (var node in doc.Descendants())
        {
            if (node is LinkInline { IsImage: true } image && image.Url == source) spans.Add((image.Span.Start, image.Span.Length));
            else if (node is HtmlInline or HtmlBlock)
            {
                var html = markdown.Substring(node.Span.Start, Math.Min(node.Span.Length, markdown.Length - node.Span.Start));
                foreach (Match tag in HtmlTag().Matches(html))
                    if (HtmlImages(tag.Value).Contains(source)) spans.Add((node.Span.Start + tag.Index, tag.Length));
            }
        }
        // From the end, so that earlier positions stay valid.
        foreach (var (start, length) in spans.Distinct().OrderByDescending(s => s.Start)) markdown = markdown.Remove(start, length);
        return markdown;
    }

    /// <summary>The text of a piece of HTML, without its tags.</summary>
    public static string HtmlText(string html) => WebUtility.HtmlDecode(HtmlTag().Replace(html, " ")).Trim();

    /// <summary>The words of a note, for searching: no Markdown syntax and no link addresses.</summary>
    public static string PlainText(string markdown)
    {
        if (Parse(markdown) is not { } doc) return markdown;
        var text = new StringBuilder();
        foreach (var leaf in doc.Descendants<LeafBlock>())
        {
            if (leaf is HtmlBlock html) text.Append(HtmlText(html.Lines.ToString()));
            else if (leaf is CodeBlock) text.Append(leaf.Lines.ToString());
            foreach (var inline in leaf.Inline?.Descendants() ?? [])
            {
                switch (inline)
                {
                    case LiteralInline l: text.Append(l.Content.AsSpan()); break;
                    case HtmlEntityInline e: text.Append(e.Transcoded.AsSpan()); break;
                    case CodeInline c: text.Append(c.Content); break;
                    case AutolinkInline a: text.Append(a.Url); break;
                    case LineBreakInline or HtmlInline: text.Append(' '); break;
                }
            }
            text.Append('\n');
        }
        return text.ToString();
    }

    /// <summary>A name for a picture that has no link of its own, not in <paramref name="taken"/>.</summary>
    public static string NewPictureName(IEnumerable<string> taken)
    {
        var used = taken.ToHashSet(StringComparer.Ordinal);
        for (var i = 1; ; i++)
            if (!used.Contains($"picture-{i}")) return $"picture-{i}";
    }

    /// <summary>Replaces pictures embedded in the text itself (data: links) by names, and returns their bytes.</summary>
    public static (string Markdown, IReadOnlyDictionary<string, byte[]> Images) ExtractDataUris(string markdown, IEnumerable<string> taken)
    {
        var images = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var used = taken.ToHashSet(StringComparer.Ordinal);
        var text = DataUri().Replace(markdown, m =>
        {
            byte[] bytes;
            try { bytes = Convert.FromBase64String(m.Groups["data"].Value); }
            catch (FormatException) { return m.Value; }
            var name = NewPictureName(used);
            used.Add(name);
            images[name] = bytes;
            return name;
        });
        return (text, images);
    }

    [GeneratedRegex("""<img\b[^>]*?\ssrc\s*=\s*(?:"(?<src>[^"]*)"|'(?<src>[^']*)'|(?<src>[^\s"'>]+))""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 2000)]
    private static partial Regex HtmlImage();

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex HtmlTag();

    [GeneratedRegex("data:image/[a-z0-9.+-]+;base64,(?<data>[a-z0-9+/=]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DataUri();
}
