using System.ComponentModel;
using System.Windows;
using UchArchiver.App.ViewModels;

namespace UchArchiver.App.Views;

public partial class ChangePasswordWindow : Window
{
    private readonly ChangePasswordViewModel _vm;

    public ChangePasswordWindow(ChangePasswordViewModel vm)
    {
        InitializeComponent();
        DataContext = _vm = vm;
        vm.Changed += () =>
        {
            MessageBox.Show(this, _vm.ResultMessage, "UCH Archiver", MessageBoxButton.OK,
                _vm.BackupFailed ? MessageBoxImage.Warning : MessageBoxImage.Information);
            DialogResult = true;
        };
        Loaded += (_, _) => CurrentBox.Focus();
    }

    private void OnCurrent(object sender, RoutedEventArgs e) => _vm.Current = CurrentBox.Password;
    private void OnNew(object sender, RoutedEventArgs e) => _vm.New = NewBox.Password;
    private void OnConfirm(object sender, RoutedEventArgs e) => _vm.Confirm = ConfirmBox.Password;

    protected override void OnClosing(CancelEventArgs e)
    {
        // Re-encryption must finish; closing mid-way would only hide it.
        if (_vm.IsBusy) e.Cancel = true;
        base.OnClosing(e);
    }
}
