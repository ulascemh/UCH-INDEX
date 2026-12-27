using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using UchArchiver.App.ViewModels;
using UchArchiver.App.Views;
using static UchArchiver.App.Tests.ImageViewerTests;

namespace UchArchiver.App.Tests;

public class NoteViewTests
{
    internal const string Sample = """
        # Forest Pack 2

        By **Jane** and *Ann*, `v2.1`, ~~old~~. See [the page](https://s.com/pack) or https://s.com.

        ![Cover](https://s.com/cover.png)

        - one
          - nested
        - [x] done
        - [ ] open

        3. three
        4. four

        | Engine | Version |
        |:-------|--------:|
        | Unreal | 5.4     |

        > A quote

        ```
        code  line
        ```

        ---

        <p>Html <b>text</b><img src="https://s.com/second.png"></p>
        """;

    private static (FlowDocument Doc, List<string> Pictures, List<string> Links) Render(string md)
    {
        var (pictures, links) = (new List<string>(), new List<string>());
        var doc = new NoteRenderer((source, _) => { pictures.Add(source); return new Border(); }, links.Add).Render(md);
        return (doc, pictures, links);
    }

    internal static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T t) yield return t;
            foreach (var d in All<T>(child)) yield return d;
        }
    }

    private static string TextOf(FlowDocument d) => new TextRange(d.ContentStart, d.ContentEnd).Text;

    [Fact]
    public void Renders_TheUsualMarkdown() => OnSta(() =>
    {
        var (doc, pictures, _) = Render(Sample);
        Assert.Equal(24, Assert.IsType<Paragraph>(doc.Blocks.FirstBlock).FontSize);
        Assert.Contains(All<Bold>(doc), b => All<Run>(b).Single().Text == "Jane");
        Assert.Contains(All<Italic>(doc), b => All<Run>(b).Single().Text == "Ann");
        Assert.Equal(3, All<List>(doc).Count());
        Assert.Equal(3, All<List>(doc).Single(l => l.MarkerStyle == TextMarkerStyle.Decimal).StartIndex);
        var table = Assert.Single(All<Table>(doc));
        Assert.Equal(TextAlignment.Right, table.RowGroups[0].Rows[1].Cells[1].TextAlignment);
        Assert.Equal(["https://s.com/cover.png", "https://s.com/second.png"], pictures);
        var text = TextOf(doc);
        foreach (var expected in new[] { "☑ done", "☐ open", "A quote", "code  line", "Html" }) Assert.Contains(expected, text);
        Assert.DoesNotContain("<b>", text);
        Assert.DoesNotContain("**", text);
    });

    [Fact]
    public void Links_ReportTheirRealTarget() => OnSta(() =>
    {
        var (doc, _, links) = Render("[https://bank.com](https://evil.com/x)");
        var link = Assert.Single(All<Hyperlink>(doc));
        Assert.Equal("https://evil.com/x", link.ToolTip);
        link.RaiseEvent(new RoutedEventArgs(Hyperlink.ClickEvent));
        Assert.Equal(["https://evil.com/x"], links);
    });

    [Fact]
    public void OnlyWebAndMailLinks_AreOpened()
    {
        var before = NoteView.OpenInBrowser;
        var opened = new List<string>();
        NoteView.OpenInBrowser = opened.Add;
        try
        {
            foreach (var url in new[] { "https://s.com/a", "mailto:a@s.com", "javascript:alert(1)", "file:///C:/Windows/System32/calc.exe", @"C:\Windows\System32\calc.exe", @"\\evil\x", "ms-settings:", "x" })
                NoteView.OpenLink(url);
        }
        finally { NoteView.OpenInBrowser = before; }
        Assert.Equal(["https://s.com/a", "mailto:a@s.com"], opened);
    }

    [Theory]
    [InlineData(">")]
    [InlineData("- ")]
    [InlineData("*a **b ")]
    [InlineData("[")]
    public void HostileNesting_StillLaysOut(string piece) => OnSta(() =>
    {
        foreach (var count in new[] { 60, 2000 })
        {
            var view = new NoteView { Note = new ArchiveNote(string.Concat(Enumerable.Repeat(piece, count)) + " deep", _ => null) };
            view.Measure(new Size(500, double.PositiveInfinity));
            view.Arrange(new Rect(view.DesiredSize));
            view.UpdateLayout();
        }
    });

    [Fact]
    public void View_LoadsPictures_ShowsMissing_ScrollsThePage_AndOpensViewer() => OnSta(() =>
    {
        var view = new NoteView
        {
            Note = new ArchiveNote(Sample, s => s.EndsWith("cover.png", StringComparison.Ordinal) ? Jpeg(3000, 600) : null),
        };
        var page = new ScrollViewer { Content = view, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var window = new Window { Content = page, Width = 500, Height = 300 };
        window.Show();
        Wait(() => view.PicturesLoaded.IsCompleted);
        window.UpdateLayout();
        var image = Assert.Single(All<Image>(view.Text!.Document));
        Assert.InRange(image.ActualWidth, 100, view.ActualWidth);
        Assert.Contains(All<TextBlock>(view.Text.Document), t => t.Text == "[Picture not saved: https://s.com/second.png]");

        Assert.True(page.ScrollableHeight > 0);
        view.Text.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = UIElement.PreviewMouseWheelEvent });
        window.UpdateLayout();
        Assert.True(page.VerticalOffset > 0);

        var viewer = view.CreateViewer("https://s.com/cover.png")!;
        Assert.Equal(("Cover", "1 / 1"), (viewer.Name, viewer.Position));
        Wait(() => !viewer.IsLoading);
        Assert.Equal(3000, viewer.Image!.PixelWidth);
        Assert.Null(view.CreateViewer("https://s.com/second.png"));

        view.Note = null;
        Assert.Null(view.Content);
        window.Close();
    });

    [Fact]
    public void View_TallScreenshot_IsNotDecodedAtFullSize() => OnSta(() =>
    {
        var view = new NoteView { Note = new ArchiveNote("![](tall)", _ => Jpeg(1000, 9000)) };
        Wait(() => view.PicturesLoaded.IsCompleted);
        var source = (System.Windows.Media.Imaging.BitmapSource)Assert.Single(All<Image>(view.Text!.Document)).Source;
        Assert.Equal(1400, source.PixelHeight);
    });

    [Fact]
    public void Messages_BelongToTheTopWindow_EvenWhenTheAppIsNotActive() => OnSta(() =>
    {
        var main = new Window { ShowActivated = false };
        var editor = new Window { ShowActivated = false };
        var closed = new Window();
        main.Show();
        editor.Show();
        Assert.Same(editor, UchArchiver.App.Services.WpfDialogs.TopWindow([main, editor, closed]));
        main.Close();
        editor.Close();
    });

    [Fact]
    public void EditorWindow_PreviewsText_InsertsPictures_AndSaves() => OnSta(() =>
    {
        UchArchiver.Core.Model.NoteContent? saved = null;
        var vm = NoteEditorViewModelTests.Editor(new FakeDialogs(), n => saved = n);
        var window = new NoteEditorWindow(vm);
        window.Show();
        window.Editor.Text = "# Hello\n";
        window.Editor.CaretIndex = window.Editor.Text.Length;
        var insert = window.InsertAllAsync([f => f.NormalizeAsync(Jpeg(40, 30), CancellationToken.None)]);
        Wait(() => insert.IsCompleted);
        Assert.Equal("# Hello\n![](picture-1)" + Environment.NewLine, window.Editor.Text);
        Wait(() => window.PreviewView.Text is { } t && All<Image>(t.Document).Any());

        var closed = false;
        window.Closed += (_, _) => closed = true;
        vm.SaveCommand.Execute(null);
        Wait(() => closed);
        Assert.Equal(["picture-1"], saved!.Images.Keys);
    });
}
