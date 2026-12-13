using System.Windows;
using UchArchiver.App.ViewModels;

namespace UchArchiver.App.Views;

public partial class DuplicatesWindow : Window
{
    public DuplicatesWindow(DuplicatesViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
    }

    private void OnContinue(object sender, RoutedEventArgs e) => DialogResult = true;
}
