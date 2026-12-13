using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UchArchiver.App.Services;
using UchArchiver.Core.Crypto;
using UchArchiver.Core.Storage;

namespace UchArchiver.App.ViewModels;

/// <summary>The Change master password window. PasswordBoxes set the three passwords from code-behind.</summary>
public sealed partial class ChangePasswordViewModel(AppSession session, KdfParams? kdf = null) : ObservableObject
{
    public event Action? Changed;

    public string Current { get; set; } = "";
    public string New { get; set; } = "";
    public string Confirm { get; set; } = "";

    [ObservableProperty] private string? _error;
    [ObservableProperty] private bool _isBusy;

    /// <summary>What to tell the user after a successful change.</summary>
    public string ResultMessage { get; private set; } = "";

    public bool BackupFailed { get; private set; }

    [RelayCommand]
    private async Task ChangeAsync()
    {
        Error = null;
        if (New.Length < UnlockViewModel.MinLength) { Error = $"The new password must be at least {UnlockViewModel.MinLength} characters."; return; }
        if (New != Confirm) { Error = "The new passwords do not match."; return; }

        IsBusy = true;
        try
        {
            string current = Current, next = New;
            var backedUp = await Task.Run(() => session.ChangePassword(current, next, kdf));
            BackupFailed = !backedUp;
            ResultMessage = backedUp
                ? "The master password was changed."
                : "The master password was changed, but the vault backup could not be updated. The backup in "
                  + $"{session.Settings.BackupFolder} still opens with the old password: replace it (Settings → Back up now) "
                  + "or delete it. See the console for details.";
            IsBusy = false;   // the window closes on success and refuses to close while busy
            Changed?.Invoke();
        }
        catch (WrongPasswordException)
        {
            Error = "The current password is incorrect.";
        }
        catch (Exception ex)
        {
            Error = $"The password was not changed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }
}
