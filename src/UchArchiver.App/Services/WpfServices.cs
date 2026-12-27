using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Windows;
using Microsoft.Win32;
using UchArchiver.App.ViewModels;
using UchArchiver.App.Views;
using UchArchiver.Core.Archive;
using UchArchiver.Core.Model;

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
    /// <summary>
    /// The window a message belongs to: the active one, else the one opened last. After a drop from another program no
    /// window is active, and a message on the main window would open behind the dialog in front of it.
    /// </summary>
    internal static Window? TopWindow(IEnumerable<Window> windows)
    {
        var visible = windows.Where(w => w.IsVisible).ToList();
        return visible.FirstOrDefault(w => w.IsActive) ?? visible.LastOrDefault();
    }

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

    public int? AskNumber(ChangeNumberViewModel vm) =>
        new ChangeNumberWindow(vm) { Owner = owner() }.ShowDialog() == true ? vm.Number : null;

    public DuplicateDecision? ResolveDuplicates(IReadOnlyList<DuplicateFile> duplicates)
    {
        var vm = new DuplicatesViewModel(duplicates);
        return new DuplicatesWindow(vm) { Owner = owner() }.ShowDialog() == true ? vm.ToDecision() : null;
    }
}

/// <summary>Sends files to the Recycle Bin through the Windows shell (undoable, no confirmation prompts).</summary>
public sealed class ShellRecycler : IFileRecycler
{
    private const uint FO_DELETE = 3;
    private const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400,
        FOF_WANTNUKEWARNING = 0x4000;

    /// <summary>
    /// Recycle without prompts, except: when a file cannot go to the Recycle Bin (too big, a drive without one),
    /// Windows asks before deleting it permanently.
    /// </summary>
    internal const ushort Flags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOF_SILENT | FOF_WANTNUKEWARNING;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

    public void Recycle(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("File not found.", path);
        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = Path.GetFullPath(path) + "\0\0",
            fFlags = Flags,
        };
        var rc = SHFileOperation(ref op);
        if (rc != 0 || op.fAnyOperationsAborted) throw new IOException($"The shell could not recycle the file (code {rc}).");
    }
}
