using System.Windows;
using UchArchiver.App.ViewModels;

namespace UchArchiver.App.Views;

public partial class SettingsWindow : Window
{
    private readonly SettingsViewModel _vm;

    public SettingsWindow(SettingsViewModel vm)
    {
        InitializeComponent();
        DataContext = _vm = vm;
        vm.Saved += Close;
    }

    private void OnChangePassword(object sender, RoutedEventArgs e) =>
        new ChangePasswordWindow(new ChangePasswordViewModel(_vm.Session)) { Owner = this }.ShowDialog();
}
