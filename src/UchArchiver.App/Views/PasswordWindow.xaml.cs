using System.Windows;
using UchArchiver.App.Services;

namespace UchArchiver.App.Views;

public partial class PasswordWindow : Window
{
    private readonly SecretClipboard _clipboard;

    public PasswordWindow(int number, string password, SecretClipboard clipboard)
    {
        InitializeComponent();
        _clipboard = clipboard;
        Heading.Text = $"Archive {number:D5} created";
        PasswordText.Text = password;
        Loaded += (_, _) => { PasswordText.Focus(); PasswordText.SelectAll(); };
    }

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        _clipboard.Copy(PasswordText.Text);
        CopiedText.Visibility = Visibility.Visible;
    }
}
