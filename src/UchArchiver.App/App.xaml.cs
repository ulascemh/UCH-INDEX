using System.Security.Cryptography;
using System.Windows;
using UchArchiver.App.Services;
using UchArchiver.App.ViewModels;
using UchArchiver.App.Views;
using UchArchiver.Core.Logging;

namespace UchArchiver.App;

public partial class App : Application
{
    private AppSession? _session;
    private SecretClipboard? _secrets;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (!SHA3_256.IsSupported)
        {
            MessageBox.Show("This version of Windows does not support SHA3-256. Please install the latest Windows updates.",
                "UCH Archiver", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        var log = new ConsoleLog();
        DispatcherUnhandledException += (_, args) =>
        {
            log.Error($"Unexpected error: {args.Exception.Message}");
            MessageBox.Show(args.Exception.Message, "UCH Archiver", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };
        _session = new AppSession(AppContext.BaseDirectory, log);

        var unlock = new UnlockWindow(new UnlockViewModel(_session));
        var unlocked = false;
        ((UnlockViewModel)unlock.DataContext).Succeeded += () => { unlocked = true; unlock.Close(); };
        unlock.ShowDialog();
        if (!unlocked)
        {
            Shutdown();
            return;
        }

        ShowMain(log);
    }

    private void ShowMain(ConsoleLog log)
    {
        MainWindow? main = null;
        var clipboard = _secrets = new SecretClipboard(new WpfClipboard());
        // Dialogs belong to the window in front (e.g. the New Archive window), else the main window.
        var dialogs = new WpfDialogs(() => WpfDialogs.TopWindow(Windows.OfType<Window>()) ?? main, clipboard);
        var console = new ConsoleViewModel(log, a => Dispatcher.BeginInvoke(a));
        var vm = new MainViewModel(_session!, dialogs, clipboard, new ProcessLauncher(), console);
        main = new MainWindow(vm);
        void ShowSettings()
        {
            new SettingsWindow(new SettingsViewModel(_session!, dialogs)) { Owner = main }.ShowDialog();
            vm.Refresh();
        }
        main.NewArchiveRequested += () =>
        {
            // Without a location there is nowhere to write the archive: ask for one first.
            if (_session!.Settings.Roots.Count == 0) ShowSettings();
            if (_session.Settings.Roots.Count == 0) return;
            var wizard = new NewArchiveViewModel(_session!, dialogs, new ShellRecycler(), root => new DriveInfo(Path.GetPathRoot(Path.GetFullPath(root))!).AvailableFreeSpace);
            new NewArchiveWindow(wizard) { Owner = main }.ShowDialog();
            vm.Refresh();
        };
        main.SettingsRequested += ShowSettings;
        main.Closed += (_, _) => Shutdown();
        MainWindow = main;
        main.Show();
        if (_session!.Settings.Roots.Count == 0)
        {
            log.Info("Add the folders or drives that hold your archives in Settings");
            ShowSettings();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _secrets?.ClearIfStillSecret();
        _session?.Dispose();
        base.OnExit(e);
    }
}
