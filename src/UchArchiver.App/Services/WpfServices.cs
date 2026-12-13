using System.Diagnostics;
using System.Windows;
using Microsoft.Win32;
using UchArchiver.App.Views;
using UchArchiver.Core.Archive;

namespace UchArchiver.App.Services;

public sealed class WpfClipboard : IClipboard
{
    public void SetText(string text)
    {
        try
        {
            if (text.Length == 0) Clipboard.Clear();
            else Clipboard.SetText(text);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // Clipboard briefly locked by another process; the copy is best effort.
        }
    }

    public void SetSecret(string text)
    {
        var data = new DataObject();
        data.SetText(text);
        // Windows clipboard history / cloud clipboard / monitoring tools honour these formats.
        data.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream(new byte[4]));
        data.SetData("CanIncludeInClipboardHistory", new MemoryStream(new byte[4]));
        data.SetData("CanUploadToCloudClipboard", new MemoryStream(new byte[4]));
        try { Clipboard.SetDataObject(data, true); }
        catch (System.Runtime.InteropServices.COMException) { }
    }

    public string? GetText()
    {
        try { return Clipboard.ContainsText() ? Clipboard.GetText() : ""; }
        catch (System.Runtime.InteropServices.COMException) { return null; }
    }
}

public sealed class ProcessLauncher : IProcessLauncher
{
    public void Start(LaunchSpec spec)
    {
        var psi = new ProcessStartInfo(spec.FileName) { UseShellExecute = false };
        foreach (var a in spec.Arguments) psi.ArgumentList.Add(a);
        Process.Start(psi)?.Dispose();
    }
}

public sealed class WpfDialogs(Func<Window?> owner, SecretClipboard clipboard) : IDialogs
{
    public string? PickFolder(string title)
    {
        var dlg = new OpenFolderDialog { Title = title, Multiselect = false };
        return dlg.ShowDialog(owner()) == true ? dlg.FolderName : null;
    }

    public void ShowPassword(int number, string password) =>
        new PasswordWindow(number, password, clipboard) { Owner = owner() }.ShowDialog();

    public void Error(string message) =>
        MessageBox.Show(owner()!, message, "UCH Archiver", MessageBoxButton.OK, MessageBoxImage.Error);

    public bool Confirm(string message) =>
        MessageBox.Show(owner()!, message, "UCH Archiver", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
}
