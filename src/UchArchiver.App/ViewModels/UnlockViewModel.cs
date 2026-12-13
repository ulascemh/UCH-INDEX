using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UchArchiver.App.Services;
using UchArchiver.Core.Crypto;
using UchArchiver.Core.Storage;

namespace UchArchiver.App.ViewModels;

/// <summary>Creates the vault on first run, otherwise unlocks it.</summary>
public sealed partial class UnlockViewModel : ObservableObject
{
    public const int MinLength = 8;

    private readonly AppSession _session;
    private readonly KdfParams? _kdf;

    public UnlockViewModel(AppSession session, KdfParams? kdf = null)
    {
        _session = session;
        _kdf = kdf;
        IsFirstRun = !session.VaultExists;
    }

    public event Action? Succeeded;

    public bool IsFirstRun { get; }

    public string Title => IsFirstRun ? "Create your vault" : "Unlock vault";

    public string SubmitText => IsFirstRun ? "Create vault" : "Unlock";

    [ObservableProperty] private string _password = "";
    [ObservableProperty] private string _confirm = "";
    [ObservableProperty] private string? _error;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanClose))] private bool _isBusy;

    /// <summary>Closing while the vault is being created or unlocked could leave a half-written vault.</summary>
    public bool CanClose => !IsBusy;

    [RelayCommand]
    private async Task SubmitAsync()
    {
        Error = null;
        if (IsFirstRun)
        {
            if (Password.Length < MinLength) { Error = $"The master password must be at least {MinLength} characters."; return; }
            if (Password != Confirm) { Error = "The passwords do not match."; return; }
        }

        IsBusy = true;
        try
        {
            var password = Password;
            if (IsFirstRun)
            {
                await Task.Run(() =>
                {
                    _session.CreateVault(password, _kdf);
                    _session.SaveSettings(new VaultSettings { Roots = VaultSettings.DefaultRoots });
                });
            }
            else
            {
                await Task.Run(() => _session.Unlock(password));
            }
            Password = "";
            Confirm = "";
            IsBusy = false;   // the window closes on success and refuses to close while busy
            Succeeded?.Invoke();
        }
        catch (WrongPasswordException)
        {
            Error = "Wrong master password.";
            Password = "";
        }
        catch (Exception ex)
        {
            Error = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
