using System.ComponentModel;
using System.Windows;
using UchArchiver.App.ViewModels;

namespace UchArchiver.App.Views;

public partial class UnlockWindow : Window
{
    private readonly UnlockViewModel _vm;

    public UnlockWindow(UnlockViewModel vm)
    {
        InitializeComponent();
        DataContext = _vm = vm;
        vm.PropertyChanged += OnVmChanged;
        Loaded += (_, _) => PasswordBox.Focus();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_vm.CanClose) e.Cancel = true;
        base.OnClosing(e);
    }

    private void OnPasswordChanged(object sender, RoutedEventArgs e) => _vm.Password = PasswordBox.Password;

    private void OnConfirmChanged(object sender, RoutedEventArgs e) => _vm.Confirm = ConfirmBox.Password;

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        // PasswordBox cannot bind; mirror a VM-side clear (after a wrong password).
        if (e.PropertyName == nameof(UnlockViewModel.Password) && _vm.Password.Length == 0 && PasswordBox.Password.Length > 0)
        {
            PasswordBox.Clear();
            PasswordBox.Focus();
        }
    }
}
