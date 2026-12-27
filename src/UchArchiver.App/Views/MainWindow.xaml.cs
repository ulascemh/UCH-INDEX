using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using UchArchiver.App.ViewModels;

namespace UchArchiver.App.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private bool _openingNotes;

    public MainWindow(MainViewModel vm)
    {
        InitializeComponent();
        DataContext = _vm = vm;
        // Nothing else may start meanwhile: a new archive could pick the same number.
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.IsChangingArchive)) ((UIElement)Content).IsEnabled = !vm.IsChangingArchive;
        };
        ((INotifyCollectionChanged)vm.Console.Lines).CollectionChanged += (_, _) =>
        {
            if (ConsoleList.Items.Count > 0) ConsoleList.ScrollIntoView(ConsoleList.Items[^1]);
        };
    }

    public event Action? NewArchiveRequested;
    public event Action? SettingsRequested;

    private void OnTreeSelection(object sender, RoutedPropertyChangedEventArgs<object> e) =>
        _vm.Selected = e.NewValue as ArchiveItem;

    private void OnNewArchive(object sender, RoutedEventArgs e) => NewArchiveRequested?.Invoke();

    private void OnSettings(object sender, RoutedEventArgs e) => SettingsRequested?.Invoke();

    private static ArchiveItem? ItemOf(object sender) => (sender as FrameworkElement)?.DataContext switch
    {
        ArchiveItem item => item,
        SearchResult result => result.Item,
        _ => null,
    };

    /// <summary>Clicking a partly visible picture focuses it; the page should not jump because of that.</summary>
    private void OnPictureBringIntoView(object sender, RequestBringIntoViewEventArgs e) => e.Handled = true;

    private void OnPictureClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is MediaFileItem item && _vm.CreateViewer(item) is { } viewer)
            new ImageViewerWindow(viewer) { Owner = this }.ShowDialog();
    }

    private void OnShowDetails(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is SearchResult r) _vm.ShowDetailsCommand.Execute(r);
    }

    private void OnEditNotes(object sender, RoutedEventArgs e) => EditNotes(ItemOf(sender));

    private void OnEditSelectedNotes(object sender, RoutedEventArgs e) => EditNotes(_vm.Selected);

    private async void EditNotes(ArchiveItem? item)
    {
        if (item is null || _openingNotes) return;
        _openingNotes = true;
        NoteEditorViewModel? editor;
        try { editor = await _vm.CreateNoteEditorAsync(item); }
        finally { _openingNotes = false; }
        if (editor is null || !IsLoaded) return;
        new NoteEditorWindow(editor) { Owner = this }.ShowDialog();
        await _vm.NotesClosedAsync(editor);
    }

    private void OnEditFileTags(object sender, RoutedEventArgs e) => EditFileTags(ItemOf(sender));

    private void OnEditSelectedFileTags(object sender, RoutedEventArgs e) => EditFileTags(_vm.Selected);

    private async void EditFileTags(ArchiveItem? item)
    {
        if (item is null || _vm.CreateFileTagsEditor(item) is not { } editor) return;
        new FileTagsWindow(editor) { Owner = this }.ShowDialog();
        await _vm.FileTagsClosedAsync(editor);
    }

    private async void OnChangeNumber(object sender, RoutedEventArgs e) { if (ItemOf(sender) is { } i) await _vm.ChangeNumberAsync(i); }

    private async void OnRemoveFromVault(object sender, RoutedEventArgs e) { if (ItemOf(sender) is { } i) await _vm.RemoveFromVaultAsync(i); }

    /// <summary>Closing halfway through a renaming would leave an archive with two numbers.</summary>
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (_vm.IsChangingArchive)
        {
            e.Cancel = true;
            _vm.Session.Log.Warn("An archive is being changed; close the app when it is done");
        }
        base.OnClosing(e);
    }

    private void OnExtract(object sender, RoutedEventArgs e) { if (ItemOf(sender) is { } i) _vm.ExtractCommand.Execute(i); }

    private void OnOpen(object sender, RoutedEventArgs e) { if (ItemOf(sender) is { } i) _vm.OpenIn7ZipCommand.Execute(i); }

    private void OnCopyPassword(object sender, RoutedEventArgs e) { if (ItemOf(sender) is { } i) _vm.CopyPasswordCommand.Execute(i); }
}
