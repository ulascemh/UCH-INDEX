using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using UchArchiver.App.ViewModels;

namespace UchArchiver.App.Views;

/// <summary>
/// Shows notes, as tall as they are, for use inside a scrolling page. Pictures are decrypted and decoded in the
/// background, in memory only; it never goes online. Clicking a picture opens the zoom viewer.
/// </summary>
public sealed class NoteView : ContentControl
{
    /// <summary>Pictures are decoded at most this wide; the zoom viewer shows the full resolution.</summary>
    public const int MaxDecodeWidth = 1200;
    private const int MaxPictureHeight = 700;

    public static readonly DependencyProperty NoteProperty = DependencyProperty.Register(nameof(Note), typeof(ArchiveNote), typeof(NoteView),
        new PropertyMetadata(null, (d, _) => ((NoteView)d).Render()));

    private static readonly ControlTemplate PlainTemplate = ParseTemplate("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         TargetType="RichTextBox">
            <ScrollViewer x:Name="PART_ContentHost" HorizontalScrollBarVisibility="Disabled" VerticalScrollBarVisibility="Disabled" Focusable="False" />
        </ControlTemplate>
        """);

    private static readonly ControlTemplate PictureTemplate = ParseTemplate("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="Button"><ContentPresenter /></ControlTemplate>
        """);

    /// <summary>Sealed, so that windows on any thread can share it.</summary>
    private static ControlTemplate ParseTemplate(string xaml)
    {
        var template = (ControlTemplate)XamlReader.Parse(xaml);
        template.Seal();
        return template;
    }

    private RichTextBox? _text;
    private readonly Dictionary<string, BitmapSource> _decoded = new(StringComparer.Ordinal);
    private readonly List<(string Source, string Description, Button Button)> _pictures = [];
    private int _render;

    public NoteView()
    {
        Focusable = false;
        IsTabStop = false;
        SizeChanged += (_, _) => FitPictures();
    }

    /// <summary>Made only when there are notes: every search result has a NoteView, nearly all of them empty.</summary>
    private RichTextBox CreateText()
    {
        var text = new RichTextBox
        {
            IsReadOnly = true, IsDocumentEnabled = true, Template = PlainTemplate, Background = Brushes.Transparent,
            BorderThickness = new Thickness(0), Padding = new Thickness(0), MinHeight = 0, FocusVisualStyle = null,
        };
        text.SetResourceReference(ForegroundProperty, "TextFillColorPrimaryBrush");
        // The page around the notes scrolls, not the notes: pass the wheel on and do not jump to what gets focus.
        text.PreviewMouseWheel += (_, e) =>
        {
            e.Handled = true;
            RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent, Source = this });
        };
        text.RequestBringIntoView += (_, e) => e.Handled = true;
        return text;
    }

    public ArchiveNote? Note { get => (ArchiveNote?)GetValue(NoteProperty); set => SetValue(NoteProperty, value); }

    /// <summary>Shown in place of a picture that is not stored.</summary>
    public string MissingText { get; set; } = "Picture not saved";

    /// <summary>The load of the pictures of the current notes.</summary>
    internal Task PicturesLoaded { get; private set; } = Task.CompletedTask;

    internal RichTextBox? Text => _text;

    /// <summary>Opens a web page or mail link in the user's default app (replaceable in tests).</summary>
    internal static Action<string> OpenInBrowser { get; set; } = url => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();

    /// <summary>Forgets a decoded picture whose bytes were replaced.</summary>
    public void Forget(string source) => _decoded.Remove(source);

    private void Render()
    {
        _render++;
        _pictures.Clear();
        // The preview re-renders while typing and keeps its pictures; other notes start clean.
        if (Note is null || !ReferenceEquals(_loader, Note.LoadImage)) _decoded.Clear();
        _loader = Note?.LoadImage;
        if (Note is null)
        {
            Content = _text = null;
            return;
        }
        Content = _text ??= CreateText();
        _text.Document = new NoteRenderer(Picture, OpenLink).Render(Note.Markdown);
        // FlowDocument has its own default font; notes look like the rest of the window.
        _text.Document.FontFamily = _text.FontFamily;
        _text.Document.FontSize = 14;
        _text.Document.SetResourceReference(System.Windows.Documents.FlowDocument.ForegroundProperty, "TextFillColorPrimaryBrush");
        FitPictures();
        PicturesLoaded = LoadPicturesAsync(_render, Note);
    }

    private Func<string, byte[]?>? _loader;

    private UIElement Picture(string source, string description)
    {
        var button = new Button { Template = PictureTemplate, Margin = new Thickness(0, 2, 4, 2) };
        _pictures.Add((source, description, button));
        if (_decoded.TryGetValue(source, out var image)) Show(button, image, description);
        else button.Content = new TextBlock { Text = "Loading…", Opacity = 0.6 };
        button.Click += (_, _) => OpenViewer(source);
        return button;
    }

    private void Show(Button button, BitmapSource image, string description)
    {
        // Natural size by pixels: many web pictures claim odd dpi values.
        button.Content = new Image
        {
            Source = image, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, MaxHeight = MaxPictureHeight,
            Width = double.NaN, MaxWidth = Math.Min(image.PixelWidth, PictureWidth),
        };
        button.Cursor = Cursors.Hand;
        button.ToolTip = description.Length > 0 ? description + Environment.NewLine + "Click to enlarge" : "Click to enlarge";
    }

    private double PictureWidth => ActualWidth > 40 ? ActualWidth - 20 : 600;

    private void FitPictures()
    {
        foreach (var (_, _, button) in _pictures)
            if (button.Content is Image { Source: BitmapSource s } image) image.MaxWidth = Math.Min(s.PixelWidth, PictureWidth);
    }

    private async Task LoadPicturesAsync(int render, ArchiveNote note)
    {
        foreach (var source in _pictures.Select(p => p.Source).Distinct().Where(s => !_decoded.ContainsKey(s)).ToList())
        {
            BitmapSource? image = null;
            try { image = await Task.Run(() => note.LoadImage(source) is { } bytes ? Decode(bytes) : null); }
            catch (Exception)
            {
                // Damaged data or a closed vault: shown as missing.
            }
            if (render != _render) return;
            if (image is not null) _decoded[source] = image;
            foreach (var (_, description, button) in _pictures.Where(p => p.Source == source))
            {
                if (image is not null) Show(button, image, description);
                else button.Content = new TextBlock { Text = $"[{MissingText}: {(description.Length > 0 ? description : source)}]", Opacity = 0.6, ToolTip = source };
            }
        }
    }

    private static BitmapSource Decode(byte[] bytes)
    {
        using var header = new MemoryStream(bytes);
        var frame = BitmapDecoder.Create(header, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
        using var stream = new MemoryStream(bytes);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        // Tall page screenshots are shown at the maximum height; twice that keeps them sharp on scaled displays.
        const int maxHeight = MaxPictureHeight * 2;
        if ((double)frame.PixelHeight / maxHeight > Math.Max(1, (double)frame.PixelWidth / MaxDecodeWidth)) image.DecodePixelHeight = maxHeight;
        else if (frame.PixelWidth > MaxDecodeWidth) image.DecodePixelWidth = MaxDecodeWidth;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    /// <summary>A viewer over all pictures of the notes, opened at this one; null when it is not stored.</summary>
    internal ImageViewerViewModel? CreateViewer(string source)
    {
        if (Note is not { } note || !_decoded.ContainsKey(source)) return null;
        var shown = _pictures.Where(p => _decoded.ContainsKey(p.Source)).DistinctBy(p => p.Source)
            .Select(p => (p.Source, Name: p.Description.Length > 0 ? p.Description : p.Source)).ToList();
        return new ImageViewerViewModel(shown.Select((p, i) => new ViewerPicture(i, p.Name)).ToList(),
            shown.FindIndex(p => p.Source == source), i => note.LoadImage(shown[(int)i].Source));
    }

    private void OpenViewer(string source)
    {
        if (CreateViewer(source) is { } viewer) new ImageViewerWindow(viewer) { Owner = Window.GetWindow(this) }.ShowDialog();
    }

    /// <summary>Only web and mail links: notes are pasted from web sites, and other links could start programs.</summary>
    internal static void OpenLink(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https" or "mailto")) return;
        try { OpenInBrowser(uri.AbsoluteUri); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }
}
