using UchArchiver.App.ViewModels;
using UchArchiver.Core.Archive;
using UchArchiver.Core.Model;

namespace UchArchiver.App.Services;

public interface IClipboard
{
    void SetText(string text);

    /// <summary>Sets a secret: excluded from clipboard history, cloud sync and clipboard monitors.</summary>
    void SetSecret(string text);

    string? GetText();
}

public interface IProcessLauncher
{
    void Start(LaunchSpec spec);
}

public interface IDialogs
{
    /// <summary>Returns the chosen folder, or null if cancelled.</summary>
    string? PickFolder(string title);

    /// <summary>Shows a newly created archive's password (the only time it is displayed).</summary>
    void ShowPassword(int number, string password);

    void Error(string message);

    bool Confirm(string message);

    /// <summary>Asks for an archive's new number. Returns null if the user cancels.</summary>
    int? AskNumber(ChangeNumberViewModel vm);

    /// <summary>Asks which already-archived files to leave out. Returns null if the user cancels.</summary>
    DuplicateDecision? ResolveDuplicates(IReadOnlyList<DuplicateFile> duplicates);
}

/// <summary>Excluded: relative paths left out of the new archive. RecycleExcluded: send them to the Recycle Bin afterwards.</summary>
public sealed record DuplicateDecision(IReadOnlySet<string> Excluded, bool RecycleExcluded);

public interface IFileRecycler
{
    /// <summary>Moves a file to the Recycle Bin.</summary>
    void Recycle(string path);
}
