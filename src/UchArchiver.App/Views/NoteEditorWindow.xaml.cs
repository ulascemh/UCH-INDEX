using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using UchArchiver.App.ViewModels;
using UchArchiver.Core.Notes;

namespace UchArchiver.App.Views;

/// <summary>Markdown on the left, live preview on the right.</summary>
public partial class NoteEditorWindow : Window
{
    private readonly NoteEditorViewModel _vm;
    private readonly DispatcherTimer _previewDelay = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private bool _completed;

    public NoteEditorWindow(NoteEditorViewModel vm)
    {
        InitializeComponent();
        DataContext = _vm = vm;
        _previewDelay.Tick += (_, _) => UpdatePreview();
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(NoteEditorViewModel.Markdown)) RestartPreview(); };
        vm.PictureChanged += source => { PreviewView.Forget(source); RestartPreview(); };
        vm.Completed += () => { _completed = true; Close(); };
        DataObject.AddPastingHandler(Editor, OnPasting);
        CommandManager.AddPreviewCanExecuteHandler(Editor, OnCanPaste);
        CommandManager.AddPreviewExecutedHandler(Editor, OnPaste);
        InputBindings.Add(new KeyBinding(vm.SaveCommand, Key.S, ModifierKeys.Control));
        Loaded += (_, _) => { UpdatePreview(); Editor.Focus(); };
    }

    private void RestartPreview()
    {
        _previewDelay.Stop();
        // Long notes take noticeable time to draw: wait for a longer pause in the typing.
        _previewDelay.Interval = TimeSpan.FromMilliseconds(Editor.Text.Length > 30_000 ? 1200 : 300);
        _previewDelay.Start();
    }

    private void UpdatePreview()
    {
        _previewDelay.Stop();
        PreviewView.Note = _vm.Preview;
    }

    // A text box only accepts paste when there is text; pictures and picture files are handled here.
    private void OnCanPaste(object sender, CanExecuteRoutedEventArgs e)
    {
        if (e.Command != ApplicationCommands.Paste || _vm.IsBusy || !ClipboardHasPicture()) return;
        e.CanExecute = true;
        e.Handled = true;
    }

    private async void OnPaste(object sender, ExecutedRoutedEventArgs e)
    {
        if (e.Command != ApplicationCommands.Paste || _vm.IsBusy || !ClipboardHasPicture()) return;
        e.Handled = true;
        await InsertAllAsync(ClipboardPictures());
    }

    /// <summary>Text is pasted as plain text whatever else is on the clipboard.</summary>
    private static void OnPasting(object sender, DataObjectPastingEventArgs e) => e.FormatToApply = DataFormats.UnicodeText;

    private static bool ClipboardHasPicture()
    {
        try { return !Clipboard.ContainsText() && (Clipboard.ContainsImage() || Clipboard.ContainsFileDropList() || Clipboard.ContainsData("PNG")); }
        catch (System.Runtime.InteropServices.COMException) { return false; }
    }

    /// <summary>The picture or picture files on the clipboard, each as a way to read its bytes.</summary>
    private static List<Func<NoteImageFetcher, Task<byte[]>>> ClipboardPictures()
    {
        try
        {
            if (Clipboard.ContainsFileDropList()) return Clipboard.GetFileDropList().Cast<string>().Select(ReadFile).ToList();
            byte[]? bytes = null;
            // Browsers put a PNG next to the bitmap; it is exact and keeps transparency.
            if (Clipboard.GetData("PNG") is MemoryStream png) bytes = png.ToArray();
            else if (Clipboard.GetImage() is { } image) bytes = EncodePng(image);
            return bytes is null ? [] : [f => f.NormalizeAsync(bytes, CancellationToken.None)];
        }
        catch (System.Runtime.InteropServices.COMException) { return []; }
    }

    private static Func<NoteImageFetcher, Task<byte[]>> ReadFile(string path) =>
        async f => await f.NormalizeAsync(await f.ReadFileAsync(path, CancellationToken.None), CancellationToken.None);

    internal static byte[] EncodePng(BitmapSource image)
    {
        // Clipboard bitmaps often carry an unset (fully transparent) alpha channel: drop it.
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(image, PixelFormats.Bgr24, null, 0)));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    internal async Task InsertAllAsync(IEnumerable<Func<NoteImageFetcher, Task<byte[]>>> reads)
    {
        using var adding = _vm.BeginAdding();
        foreach (var read in reads) await InsertAsync(read);
    }

    private async Task InsertAsync(Func<NoteImageFetcher, Task<byte[]>> read)
    {
        if (await _vm.AddPictureAsync(read) is not { } markdown || _vm.IsBusy) return;
        Editor.SelectedText = markdown + Environment.NewLine;
        Editor.CaretIndex = Editor.SelectionStart + Editor.SelectionLength;
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Effects = _vm.IsBusy ? DragDropEffects.None : DragDropEffects.Copy;
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (_vm.IsBusy || e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        e.Handled = true;
        await InsertAllAsync(files.Select(ReadFile));
    }

    private async void OnPasteMissing(object sender, RoutedEventArgs e)
    {
        if (_vm.IsBusy || (sender as FrameworkElement)?.DataContext is not MissingPicture missing) return;
        if (ClipboardPictures().FirstOrDefault() is { } read) await _vm.ReplaceMissingAsync(missing, read);
        else MessageBox.Show(this, "There is no picture on the clipboard. In your browser, right-click the picture and choose Copy image.",
            "UCH Archiver", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void OnRemoveMissing(object sender, RoutedEventArgs e)
    {
        if (!_vm.IsBusy && (sender as FrameworkElement)?.DataContext is MissingPicture missing) _vm.RemoveMissing(missing);
    }

    private async void OnChooseMissing(object sender, RoutedEventArgs e)
    {
        if (_vm.IsBusy || (sender as FrameworkElement)?.DataContext is not MissingPicture missing) return;
        var dialog = new OpenFileDialog { Title = "Choose the picture", Filter = "Pictures|*.jpg;*.jpeg;*.png;*.gif;*.bmp;*.webp;*.avif;*.tif;*.tiff|All files|*.*" };
        if (dialog.ShowDialog(this) == true) await _vm.ReplaceMissingAsync(missing, ReadFile(dialog.FileName));
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_completed && !_vm.CanClose()) e.Cancel = true;
        base.OnClosing(e);
        if (!e.Cancel) _previewDelay.Stop();
    }
}
