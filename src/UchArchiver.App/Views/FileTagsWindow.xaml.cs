using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using UchArchiver.App.ViewModels;

namespace UchArchiver.App.Views;

public partial class FileTagsWindow : Window
{
    private readonly FileTagsViewModel _vm;
    private bool _completed;

    public FileTagsWindow(FileTagsViewModel vm)
    {
        InitializeComponent();
        DataContext = _vm = vm;
        vm.Completed += () => { _completed = true; Close(); };
        InputBindings.Add(new KeyBinding(vm.SaveCommand, Key.S, ModifierKeys.Control));
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_completed && !_vm.CanClose()) e.Cancel = true;
        base.OnClosing(e);
    }
}
