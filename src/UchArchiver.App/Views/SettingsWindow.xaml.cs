using System.Windows;
using UchArchiver.App.ViewModels;

namespace UchArchiver.App.Views;

public partial class SettingsWindow : Window
{
    public SettingsWindow(SettingsViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        vm.Saved += Close;
    }
}
