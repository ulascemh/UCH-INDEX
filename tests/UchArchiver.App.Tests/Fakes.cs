using UchArchiver.App.Services;
using UchArchiver.App.ViewModels;
using UchArchiver.Core.Archive;
using UchArchiver.Core.Model;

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
    public List<string> Confirms { get; } = [];
    public bool Confirm(string message) { Confirms.Add(message); return ConfirmAnswer; }

    /// <summary>What the user does in the number dialog; default cancels.</summary>
    public Func<ChangeNumberViewModel, int?> OnAskNumber { get; set; } = _ => null;
    public int? AskNumber(ChangeNumberViewModel vm) => OnAskNumber(vm);

    /// <summary>Answers the duplicates dialog; default excludes every duplicate without recycling.</summary>
    public Func<IReadOnlyList<DuplicateFile>, DuplicateDecision?> OnDuplicates { get; set; } =
        d => new DuplicateDecision(d.Select(x => x.File.RelativePath).ToHashSet(), false);

    public List<IReadOnlyList<DuplicateFile>> DuplicateDialogs { get; } = [];

    public DuplicateDecision? ResolveDuplicates(IReadOnlyList<DuplicateFile> duplicates)
    {
        DuplicateDialogs.Add(duplicates);
        return OnDuplicates(duplicates);
    }
}

internal sealed class FakeRecycler : IFileRecycler
{
    public List<string> Recycled { get; } = [];
    public void Recycle(string path) => Recycled.Add(path);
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
