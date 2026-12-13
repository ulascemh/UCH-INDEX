using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UchArchiver.App.Services;
using UchArchiver.Core.Storage;

namespace UchArchiver.App.ViewModels;

/// <summary>Archive locations (drive roots) shown in the tree and offered as archive targets.</summary>
public sealed partial class SettingsViewModel(AppSession session, IDialogs dialogs) : ObservableObject
{
    public event Action? Saved;

    public AppSession Session => session;

    public ObservableCollection<string> Roots { get; } = new(session.Settings.Roots);

    [ObservableProperty] private string? _backupFolder = session.Settings.BackupFolder;

    [RelayCommand]
    private void ChooseBackupFolder()
    {
        var folder = dialogs.PickFolder("Choose a folder for vault backups");
        if (folder is not null) BackupFolder = folder;
    }

    [RelayCommand]
    private void ClearBackupFolder() => BackupFolder = null;

    [RelayCommand]
    private void BackupNow()
    {
        Persist();
        if (!session.Backup())
            dialogs.Error(BackupFolder is null ? "Choose a backup folder first." : "The backup failed. See the console for details.");
    }

    [RelayCommand]
    private void AddRoot()
    {
        var folder = dialogs.PickFolder("Choose an archive location");
        if (folder is null) return;
        if (!VaultSettings.IsAllowedRoot(folder))
        {
            dialogs.Error("Archive locations cannot be on drive C: or D:.");
            return;
        }
        if (Roots.Any(r => Same(r, folder))) return;
        Roots.Add(folder);
    }

    [RelayCommand]
    private void RemoveRoot(string? root)
    {
        if (root is not null) Roots.Remove(root);
    }

    [RelayCommand]
    private void Save()
    {
        Persist();
        session.Backup();
        Saved?.Invoke();
    }

    private void Persist() => session.SaveSettings(session.Settings with { Roots = Roots.ToList(), BackupFolder = BackupFolder });

    private static bool Same(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);
}
