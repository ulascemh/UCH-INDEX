using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UchArchiver.App.Services;
using UchArchiver.Core.Archive;
using UchArchiver.Core.Model;

namespace UchArchiver.App.ViewModels;

public sealed record TargetOption(string Root, long Free, bool Enough)
{
    public string Label => Enough ? $"{Root}   ({Format.Bytes(Free)} free)" : $"{Root}   ({Format.Bytes(Free)} free — not enough space)";
}

/// <summary>The New Archive window (Resource and Other archives).</summary>
public sealed partial class NewArchiveViewModel : ObservableObject
{
    private readonly AppSession _session;
    private readonly IDialogs _dialogs;
    private readonly Func<string, long> _freeSpace;
    private readonly int _compressionLevel;
    private CancellationTokenSource? _cts;
    private bool _created;

    public NewArchiveViewModel(AppSession session, IDialogs dialogs, Func<string, long> freeSpace, int compressionLevel = 9)
    {
        _session = session;
        _dialogs = dialogs;
        _freeSpace = freeSpace;
        _compressionLevel = compressionLevel;
    }

    public event Action? Completed;

    public IReadOnlyList<ArchiveType> Types { get; } = [ArchiveType.Resource, ArchiveType.Other];
    public ObservableCollection<TargetOption> Targets { get; } = [];

    [ObservableProperty] private string? _sourceFolder;
    [ObservableProperty] private long _sourceBytes;
    [ObservableProperty] private ArchiveType _type = ArchiveType.Resource;
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(CreateCommand))] private string _name = "";
    [ObservableProperty] private string _category = "";
    [ObservableProperty] private string _description = "";
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(CreateCommand))] private TargetOption? _target;
    [ObservableProperty] private IReadOnlyList<string> _categorySuggestions = [];
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(CreateCommand))] private bool _isBusy;
    [ObservableProperty] private string _stage = "";
    [ObservableProperty] private int _percent;

    public string SourceSummary => SourceFolder is null ? "No folder selected" : $"{SourceFolder}   ({Format.Bytes(SourceBytes)})";

    [RelayCommand]
    private async Task PickFolderAsync()
    {
        var folder = _dialogs.PickFolder("Choose the folder to archive");
        if (folder is null) return;
        SourceFolder = folder;
        Stage = "Measuring folder";
        IsBusy = true;
        try
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 };
            SourceBytes = await Task.Run(() => new DirectoryInfo(folder).EnumerateFiles("*", options).Sum(f => f.Length));
        }
        catch (Exception ex)
        {
            _dialogs.Error(ex.Message);
            SourceFolder = null;
            return;
        }
        finally
        {
            IsBusy = false;
            Stage = "";
        }
        if (string.IsNullOrWhiteSpace(Name)) Name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        OnPropertyChanged(nameof(SourceSummary));
        RebuildTargets();
    }

    private void RebuildTargets()
    {
        var required = VolumePlanner.RequiredFreeBytes(SourceBytes);
        Targets.Clear();
        foreach (var root in _session.Settings.Roots.Where(Directory.Exists))
        {
            long free;
            try { free = _freeSpace(root); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { free = 0; }
            Targets.Add(new TargetOption(root, free, free >= required));
        }
        Target = Targets.FirstOrDefault(t => t.Enough);
        CreateCommand.NotifyCanExecuteChanged();
    }

    partial void OnCategoryChanged(string value) =>
        CategorySuggestions = _session.Index.Suggest(Core.Model.VocabKinds.Category, value);

    private bool CanCreate() =>
        !IsBusy && !_created && SourceFolder is not null && !string.IsNullOrWhiteSpace(Name) && Target is { Enough: true };

    [RelayCommand(CanExecute = nameof(CanCreate))]
    private async Task CreateAsync()
    {
        IsBusy = true;
        _cts = new CancellationTokenSource();
        var request = new ArchiveRequest(SourceFolder!, Target!.Root, Type, new ArchiveFields
        {
            Name = Name.Trim(),
            Category = string.IsNullOrWhiteSpace(Category) ? null : Category.Trim(),
            Description = string.IsNullOrWhiteSpace(Description) ? null : Description.Trim(),
        }, CompressionLevel: _compressionLevel, KnownRoots: _session.Settings.Roots);
        var progress = new Progress<JobProgress>(p => { Stage = p.Stage; Percent = p.Percent; });

        try
        {
            var job = new ArchiveJob(_session.Vault, _session.Repo, new SevenZip(ToolPaths.SevenZipExe()), _session.Log, _freeSpace);
            var token = _cts.Token;
            var result = await Task.Run(() => job.RunAsync(request, progress, token), token);
            _session.Reload();
            _created = true;
            IsBusy = false;
            _dialogs.ShowPassword(result.Number, result.Password);
            Completed?.Invoke();
        }
        catch (OperationCanceledException)
        {
            Stage = "Cancelled";
        }
        catch (Exception ex)
        {
            _dialogs.Error(ex.Message);
        }
        finally
        {
            IsBusy = false;
            _cts.Dispose();
            _cts = null;
        }
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();
}
