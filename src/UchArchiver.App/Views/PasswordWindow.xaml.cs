using System.Windows;
using UchArchiver.App.Services;

namespace UchArchiver.App.Views;

public partial class PasswordWindow : Window
{
    private readonly IClipboard _clipboard;

    public PasswordWindow(int number, string password, IClipboard clipboard)
    {
        InitializeComponent();
        _clipboard = clipboard;
        Heading.Text = $"Archive {number:D5} created";
        PasswordText.Text = password;
        Loaded += (_, _) => { PasswordText.Focus(); PasswordText.SelectAll(); };
    }

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        _clipboard.SetText(PasswordText.Text);
        _ = ClipboardGuard.ClearLater(_clipboard, PasswordText.Text, ClipboardGuard.DefaultDelay);
        CopiedText.Visibility = Visibility.Visible;
    }
}
