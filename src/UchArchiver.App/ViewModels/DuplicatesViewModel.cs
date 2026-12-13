using CommunityToolkit.Mvvm.ComponentModel;
using UchArchiver.App.Services;
using UchArchiver.Core.Archive;
using UchArchiver.Core.Model;

namespace UchArchiver.App.ViewModels;

public sealed partial class DuplicateRow(DuplicateFile duplicate) : ObservableObject
{
    public string RelativePath { get; } = duplicate.File.RelativePath;
    public string SizeText { get; } = Format.Bytes(duplicate.File.Size);
    public string ArchivesText { get; } = string.Join(", ", duplicate.ArchiveNumbers.Select(ArchiveName.Base));

    [ObservableProperty] private bool _exclude = true;
}

/// <summary>The duplicates dialog: files already in other archives, each left out unless unticked.</summary>
public sealed partial class DuplicatesViewModel(IReadOnlyList<DuplicateFile> duplicates) : ObservableObject
{
    public IReadOnlyList<DuplicateRow> Rows { get; } = duplicates.Select(d => new DuplicateRow(d)).ToList();

    public string Summary { get; } =
        $"{duplicates.Count:N0} file(s) in this folder are already archived. Ticked files will be left out of the new archive.";

    [ObservableProperty] private bool _recycleExcluded;

    public DuplicateDecision ToDecision() =>
        new(Rows.Where(r => r.Exclude).Select(r => r.RelativePath).ToHashSet(StringComparer.Ordinal), RecycleExcluded);
}
