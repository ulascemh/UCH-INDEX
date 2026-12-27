using System.Windows;
using UchArchiver.App.ViewModels;

namespace UchArchiver.App.Views;

public partial class ChangeNumberWindow : Window
{
    public ChangeNumberWindow(ChangeNumberViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        Loaded += (_, _) => { NumberText.Focus(); NumberText.SelectAll(); };
    }

    private void OnChange(object sender, RoutedEventArgs e) => DialogResult = true;
}
