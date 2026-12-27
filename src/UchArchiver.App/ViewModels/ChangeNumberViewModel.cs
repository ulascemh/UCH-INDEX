using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using UchArchiver.Core.Archive;

namespace UchArchiver.App.ViewModels;

/// <summary>The Change number window: starts with the lowest free number.</summary>
public sealed partial class ChangeNumberViewModel(int current, string title, NumberUsage usage) : ObservableObject
{
    public string Heading { get; } = $"Change number of {ArchiveName.Base(current)}";
    public string Title { get; } = title;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Number), nameof(Problem), nameof(CanSave))]
    private string _text = ArchiveName.Base(usage.LowestFree());

    /// <summary>The number to change to, or null while the text is not a free number.</summary>
    public int? Number => Problem is null ? Parsed : null;

    /// <summary>What is wrong with the text, or null.</summary>
    public string? Problem => Parsed == current ? "This is its current number." : usage.Problem(Parsed);

    public bool CanSave => Problem is null;

    /// <summary>0, which is never valid, for anything that is not a number.</summary>
    private int Parsed => int.TryParse(Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
}
