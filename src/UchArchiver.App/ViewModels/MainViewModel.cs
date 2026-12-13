using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UchArchiver.App.Services;
using UchArchiver.Core.Archive;

namespace UchArchiver.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private readonly AppSession _session;
    private readonly IDialogs _dialogs;
    private readonly IClipboard _clipboard;
    private readonly IProcessLauncher _launcher;

    public MainViewModel(AppSession session, IDialogs dialogs, IClipboard clipboard, IProcessLauncher launcher, ConsoleViewModel console)
    {
        _session = session;
        _dialogs = dialogs;
        _clipboard = clipboard;
        _launcher = launcher;
        Console = console;
        Refresh();
    }

    public ConsoleViewModel Console { get; }
    public AppSession Session => _session;
    public ObservableCollection<RootItem> Roots { get; } = [];
    public ObservableCollection<ArchiveDetails> SearchResults { get; } = [];

    [ObservableProperty] private ArchiveItem? _selected;
    [ObservableProperty] private ArchiveDetails? _details;
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private bool _isSearching;

    [RelayCommand]
    public void Refresh()
    {
        var selectedNumber = Selected?.Archive.Number;
        Roots.Clear();
        foreach (var node in ArchiveLocator.Locate(_session.Settings.Roots, _session.Archives))
            Roots.Add(new RootItem(node));
        if (selectedNumber is int n)
            Selected = Roots.SelectMany(r => r.Children).FirstOrDefault(c => c.Archive.Number == n);
        if (IsSearching) RunSearch();
    }

    /// <summary>Delay used before clearing a copied password (replaceable in tests).</summary>
    public Func<TimeSpan, Task> ClipboardDelay { get; set; } = Task.Delay;

    /// <summary>The most recent scheduled clipboard clear.</summary>
    public Task? PendingClipboardClear { get; private set; }

    private static bool CanAct(ArchiveItem? item) => item?.IsOk == true;

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void Extract(ArchiveItem? item)
    {
        if (!CanAct(item)) return;
        var a = item!.Archive;
        var target = _dialogs.PickFolder($"Extract archive {ArchiveName.Base(a.Number)} to");
        if (target is null) return;
        Try(() =>
        {
            var password = _session.Repo.GetPassword(a.Stored!.Id);
            _launcher.Start(SevenZipGui.Extract(ToolPaths.SevenZipGuiExe(), a.FirstVolumePath!, password, target));
            _session.Log.Info($"Extracting {ArchiveName.Base(a.Number)} to {target}");
        });
    }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void OpenIn7Zip(ArchiveItem? item)
    {
        if (!CanAct(item)) return;
        var a = item!.Archive;
        Try(() =>
        {
            CopySecret(_session.Repo.GetPassword(a.Stored!.Id));
            _launcher.Start(SevenZipGui.Open(ToolPaths.SevenZipFmExe(), a.FirstVolumePath!));
            _session.Log.Info($"Opened {ArchiveName.Base(a.Number)} in 7-Zip; password is on the clipboard for 60 seconds");
        });
    }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void CopyPassword(ArchiveItem? item)
    {
        if (!CanAct(item)) return;
        var a = item!.Archive;
        Try(() =>
        {
            CopySecret(_session.Repo.GetPassword(a.Stored!.Id));
            _session.Log.Info($"Password of {ArchiveName.Base(a.Number)} copied to the clipboard for 60 seconds");
        });
    }

    private void CopySecret(string secret)
    {
        _clipboard.SetText(secret);
        PendingClipboardClear = ClipboardGuard.ClearLater(_clipboard, secret, ClipboardGuard.DefaultDelay, ClipboardDelay);
    }

    private void Try(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            _session.Log.Error(ex.Message);
            _dialogs.Error(ex.Message);
        }
    }

    partial void OnSelectedChanged(ArchiveItem? value)
    {
        Details = value is null ? null
            : value.Archive.Stored is { } s ? ArchiveDetails.From(s, value.Archive)
            : ArchiveDetails.Unknown(value.Archive);
    }

    partial void OnSearchTextChanged(string value) => RunSearch();

    private void RunSearch()
    {
        SearchResults.Clear();
        IsSearching = !string.IsNullOrWhiteSpace(SearchText);
        if (!IsSearching) return;
        var located = Roots.SelectMany(r => r.Children).Select(c => c.Archive)
            .Where(a => a.Stored is not null).ToDictionary(a => a.Stored!.Id);
        foreach (var hit in _session.Index.Search(SearchText))
            SearchResults.Add(ArchiveDetails.From(hit, located.GetValueOrDefault(hit.Id)));
    }
}
