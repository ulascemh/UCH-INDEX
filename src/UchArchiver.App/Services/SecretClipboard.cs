namespace UchArchiver.App.Services;

/// <summary>
/// Puts passwords on the clipboard: kept out of clipboard history, cleared after 60 seconds, and cleared
/// when the app exits — each time only if the clipboard still holds that password.
/// </summary>
public sealed class SecretClipboard(IClipboard inner)
{
    private string? _last;

    public Func<TimeSpan, Task> Delay { get; set; } = Task.Delay;

    /// <summary>The most recent scheduled clear.</summary>
    public Task? Pending { get; private set; }

    public void Copy(string secret)
    {
        inner.SetSecret(secret);
        _last = secret;
        Pending = ClipboardGuard.ClearLater(inner, secret, ClipboardGuard.DefaultDelay, Delay);
    }

    public void ClearIfStillSecret()
    {
        if (_last is not null && inner.GetText() == _last) inner.SetText("");
        _last = null;
    }
}
