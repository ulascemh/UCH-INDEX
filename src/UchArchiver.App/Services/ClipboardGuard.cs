namespace UchArchiver.App.Services;

/// <summary>Clears a secret from the clipboard after a delay, unless the user has copied something else since.</summary>
public static class ClipboardGuard
{
    public static readonly TimeSpan DefaultDelay = TimeSpan.FromSeconds(60);

    public static async Task ClearLater(IClipboard clipboard, string expected, TimeSpan delay, Func<TimeSpan, Task>? delayFn = null)
    {
        await (delayFn ?? Task.Delay)(delay);
        if (clipboard.GetText() == expected) clipboard.SetText("");
    }
}
