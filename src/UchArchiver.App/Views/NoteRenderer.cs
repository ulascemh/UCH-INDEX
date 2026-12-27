using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Markdig.Extensions.EmphasisExtras;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using UchArchiver.Core.Notes;
using Block = System.Windows.Documents.Block;
using Inline = System.Windows.Documents.Inline;
using MdTable = Markdig.Extensions.Tables.Table;
using MdTableCell = Markdig.Extensions.Tables.TableCell;
using MdTableRow = Markdig.Extensions.Tables.TableRow;
using Table = System.Windows.Documents.Table;
using TableCell = System.Windows.Documents.TableCell;
using TableRow = System.Windows.Documents.TableRow;

namespace UchArchiver.App.Views;

/// <summary>
/// Draws Markdown with WPF's own text elements. Nothing is loaded or run: pictures and links are handed to the
/// callbacks, and raw HTML is reduced to its text and pictures.
/// </summary>
/// <param name="picture">Makes the element for a picture from its link and its description.</param>
/// <param name="openLink">Called when a link is clicked.</param>
public sealed class NoteRenderer(Func<string, string, UIElement> picture, Action<string> openLink)
{
    /// <summary>Deeper nesting is drawn flat: no real text needs it, and WPF's layout is recursive.</summary>
    private const int MaxDepth = 12;

    private static readonly FontFamily Mono = new("Consolas");

    public FlowDocument Render(string markdown)
    {
        var doc = new FlowDocument { PagePadding = new Thickness(0), TextAlignment = TextAlignment.Left };
        if (NoteMarkdown.Parse(markdown) is { } parsed) AddBlocks(doc.Blocks, parsed, 0);
        else doc.Blocks.Add(new Paragraph(new Run(markdown)));
        return doc;
    }

    private void AddBlocks(BlockCollection target, ContainerBlock source, int depth)
    {
        foreach (var block in source) AddBlock(target, block, depth);
    }

    private void AddBlock(BlockCollection target, Markdig.Syntax.Block block, int depth)
    {
        switch (block)
        {
            case LinkReferenceDefinitionGroup:
                break;
            case HeadingBlock h:
                var heading = Paragraph(h, new Thickness(0, h.Level <= 2 ? 14 : 10, 0, 6));
                heading.FontSize = h.Level switch { 1 => 24, 2 => 20, 3 => 17, _ => 15 };
                heading.FontWeight = FontWeights.SemiBold;
                target.Add(heading);
                break;
            case HtmlBlock html:
                AddHtml(target, html.Lines.ToString());
                break;
            case CodeBlock code:
                var text = new Paragraph(new Run(code.Lines.ToString()))
                {
                    FontFamily = Mono, Margin = new Thickness(0, 4, 0, 10), Padding = new Thickness(10, 8, 10, 8),
                };
                text.SetResourceReference(TextElement.BackgroundProperty, "ControlFillColorSecondaryBrush");
                target.Add(text);
                break;
            case ThematicBreakBlock:
                var line = new Paragraph { FontSize = 1, Margin = new Thickness(0, 8, 0, 10), BorderThickness = new Thickness(0, 0, 0, 1) };
                line.BorderBrush = Brushes.Gray;
                target.Add(line);
                break;
            case ContainerBlock container when depth >= MaxDepth:
                foreach (var leaf in container.Descendants<LeafBlock>()) AddBlock(target, leaf, depth);
                break;
            case QuoteBlock quote:
                var section = new Section
                {
                    BorderBrush = Brushes.Gray, BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(12, 0, 0, 0), Margin = new Thickness(0, 4, 0, 10),
                };
                AddBlocks(section.Blocks, quote, depth + 1);
                target.Add(section);
                break;
            case ListBlock list:
                target.Add(List(list, depth));
                break;
            case MdTable table:
                target.Add(Table(table, depth));
                break;
            case ContainerBlock container:
                AddBlocks(target, container, depth + 1);
                break;
            case LeafBlock leaf:
                target.Add(Paragraph(leaf, new Thickness(0, 0, 0, 10)));
                break;
        }
    }

    private List List(ListBlock source, int depth)
    {
        var list = new List
        {
            MarkerStyle = source.IsOrdered ? TextMarkerStyle.Decimal : depth == 0 ? TextMarkerStyle.Disc : TextMarkerStyle.Circle,
            Margin = new Thickness(0, 0, 0, depth == 0 ? 10 : 0), Padding = new Thickness(26, 0, 0, 0),
        };
        if (source.IsOrdered && int.TryParse(source.OrderedStart, out var start) && start > 0) list.StartIndex = start;
        foreach (var item in source.OfType<ListItemBlock>())
        {
            var li = new ListItem();
            AddBlocks(li.Blocks, item, depth + 1);
            foreach (var p in li.Blocks.OfType<Paragraph>()) p.Margin = new Thickness(0, 0, 0, source.IsLoose ? 8 : 2);
            if (li.Blocks.Count == 0) li.Blocks.Add(new Paragraph());
            list.ListItems.Add(li);
        }
        return list;
    }

    private Table Table(MdTable source, int depth)
    {
        var table = new Table { CellSpacing = 0, Margin = new Thickness(0, 4, 0, 12), BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1, 1, 0, 0) };
        var rows = new TableRowGroup();
        foreach (var sourceRow in source.OfType<MdTableRow>())
        {
            var row = new TableRow { FontWeight = sourceRow.IsHeader ? FontWeights.SemiBold : FontWeights.Normal };
            foreach (var (sourceCell, index) in sourceRow.OfType<MdTableCell>().Select((c, i) => (c, i)))
            {
                var cell = new TableCell { BorderBrush = Brushes.Gray, BorderThickness = new Thickness(0, 0, 1, 1), Padding = new Thickness(8, 4, 8, 4) };
                AddBlocks(cell.Blocks, sourceCell, depth + 1);
                foreach (var p in cell.Blocks.OfType<Paragraph>()) p.Margin = new Thickness(0);
                if (index < source.ColumnDefinitions.Count)
                    cell.TextAlignment = source.ColumnDefinitions[index].Alignment switch
                    {
                        TableColumnAlign.Center => TextAlignment.Center, TableColumnAlign.Right => TextAlignment.Right, _ => TextAlignment.Left,
                    };
                row.Cells.Add(cell);
            }
            rows.Rows.Add(row);
        }
        table.RowGroups.Add(rows);
        return table;
    }

    private Paragraph Paragraph(LeafBlock block, Thickness margin)
    {
        var p = new Paragraph { Margin = margin };
        if (block.Inline is not null) AddInlines(p.Inlines, block.Inline, 0);
        return p;
    }

    private void AddHtml(BlockCollection target, string html)
    {
        var p = new Paragraph { Margin = new Thickness(0, 0, 0, 10) };
        foreach (var src in NoteMarkdown.HtmlImages(html)) p.Inlines.Add(Picture(src, ""));
        if (NoteMarkdown.HtmlText(html) is { Length: > 0 } text) p.Inlines.Add(new Run(text));
        if (p.Inlines.Count > 0) target.Add(p);
    }

    private void AddInlines(InlineCollection target, ContainerInline source, int depth)
    {
        foreach (var inline in source)
        {
            switch (inline)
            {
                case LiteralInline l:
                    target.Add(new Run(l.Content.ToString()));
                    break;
                case HtmlEntityInline e:
                    target.Add(new Run(e.Transcoded.ToString()));
                    break;
                case CodeInline c:
                    var code = new Run(c.Content) { FontFamily = Mono };
                    code.SetResourceReference(TextElement.BackgroundProperty, "ControlFillColorSecondaryBrush");
                    target.Add(code);
                    break;
                case LineBreakInline b:
                    target.Add(b.IsHard ? new LineBreak() : new Run(" "));
                    break;
                case TaskList t:
                    target.Add(new Run(t.Checked ? "☑" : "☐"));
                    break;
                case AutolinkInline a:
                    target.Add(Link(a.IsEmail ? "mailto:" + a.Url : a.Url, new Run(a.Url)));
                    break;
                case HtmlInline h:
                    foreach (var src in NoteMarkdown.HtmlImages(h.Tag)) target.Add(Picture(src, ""));
                    if (h.Tag.StartsWith("<br", StringComparison.OrdinalIgnoreCase)) target.Add(new LineBreak());
                    break;
                case LinkInline { IsImage: true } image:
                    target.Add(Picture(image.Url ?? "", string.Concat(image.Descendants<LiteralInline>().Select(l => l.Content.ToString()))));
                    break;
                case ContainerInline container when depth >= MaxDepth:
                    target.Add(new Run(string.Concat(container.Descendants<LiteralInline>().Select(l => l.Content.ToString()))));
                    break;
                case LinkInline link:
                    var hyperlink = Link(link.Url ?? "", null);
                    AddInlines(hyperlink.Inlines, link, depth + 1);
                    target.Add(hyperlink);
                    break;
                case EmphasisInline emphasis:
                    var span = Emphasis(emphasis);
                    AddInlines(span.Inlines, emphasis, depth + 1);
                    target.Add(span);
                    break;
                case ContainerInline container:
                    AddInlines(target, container, depth + 1);
                    break;
            }
        }
    }

    private static Span Emphasis(EmphasisInline e) => (e.DelimiterChar, e.DelimiterCount) switch
    {
        ('~', 2) => new Span { TextDecorations = TextDecorations.Strikethrough },
        ('~', _) => new Span { BaselineAlignment = BaselineAlignment.Subscript, FontSize = 10 },
        ('^', _) => new Span { BaselineAlignment = BaselineAlignment.Superscript, FontSize = 10 },
        ('+', _) => new Underline(),
        ('=', _) => new Span { Background = Brushes.Gold, Foreground = Brushes.Black },
        (_, 1) => new Italic(),
        _ => new Bold(),
    };

    /// <summary>The tooltip shows where a link really goes, whatever its text says.</summary>
    private Hyperlink Link(string url, Inline? content)
    {
        var link = new Hyperlink { ToolTip = url };
        if (content is not null) link.Inlines.Add(content);
        link.Click += (_, _) => openLink(url);
        return link;
    }

    private InlineUIContainer Picture(string source, string description) =>
        new(picture(source, description)) { BaselineAlignment = BaselineAlignment.Bottom };
}
