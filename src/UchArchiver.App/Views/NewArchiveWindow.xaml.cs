using System.ComponentModel;
using System.Windows;
using UchArchiver.App.ViewModels;

namespace UchArchiver.App.Views;

public partial class NewArchiveWindow : Window
{
    private readonly NewArchiveViewModel _vm;

    public NewArchiveWindow(NewArchiveViewModel vm)
    {
        InitializeComponent();
        DataContext = _vm = vm;
        vm.Completed += Close;
    }

    private void OnEditNotes(object sender, RoutedEventArgs e)
    {
        if (!_vm.IsBusy) new NoteEditorWindow(_vm.CreateNoteEditor()) { Owner = this }.ShowDialog();
    }

    private void OnTagFiles(object sender, RoutedEventArgs e)
    {
        if (!_vm.IsBusy) new FileTagsWindow(_vm.CreateFileTagsEditor()) { Owner = this }.ShowDialog();
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        if (_vm.IsBusy) _vm.CancelCommand.Execute(null);
        else Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Closing while archiving would orphan the job; cancel it first.
        if (_vm.IsBusy)
        {
            _vm.CancelCommand.Execute(null);
            e.Cancel = true;
        }
        else if (!_vm.CanClose()) e.Cancel = true;
        base.OnClosing(e);
    }
}
