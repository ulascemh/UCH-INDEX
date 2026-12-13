using UchArchiver.Core.Archive;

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
}
