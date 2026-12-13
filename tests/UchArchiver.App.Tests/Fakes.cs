using UchArchiver.App.Services;
using UchArchiver.Core.Archive;

namespace UchArchiver.App.Tests;

internal sealed class FakeDialogs : IDialogs
{
    public string? FolderToPick { get; set; }
    public List<(int Number, string Password)> Passwords { get; } = [];
    public List<string> Errors { get; } = [];
    public bool ConfirmAnswer { get; set; } = true;

    public string? PickFolder(string title) => FolderToPick;
    public void ShowPassword(int number, string password) => Passwords.Add((number, password));
    public void Error(string message) => Errors.Add(message);
    public bool Confirm(string message) => ConfirmAnswer;
}

internal sealed class FakeClipboard : IClipboard
{
    public string? Text { get; set; }
    public int SecretWrites { get; private set; }
    public void SetText(string text) => Text = text;
    public void SetSecret(string text) { Text = text; SecretWrites++; }
    public string? GetText() => Text;
}

internal sealed class FakeLauncher : IProcessLauncher
{
    public List<LaunchSpec> Started { get; } = [];
    public void Start(LaunchSpec spec) => Started.Add(spec);
}
