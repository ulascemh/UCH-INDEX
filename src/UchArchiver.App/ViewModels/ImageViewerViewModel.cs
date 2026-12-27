using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace UchArchiver.App.ViewModels;

public sealed record ViewerPicture(long Id, string Name);

/// <summary>
/// Steps through the pictures of one archive. Each is read, decrypted and decoded in the background, in memory only.
/// </summary>
public sealed partial class ImageViewerViewModel : ObservableObject
{
    private readonly IReadOnlyList<ViewerPicture> _pictures;
    private readonly Func<long, byte[]?> _load;
    private int _index;
    private int _request;

    public ImageViewerViewModel(IReadOnlyList<ViewerPicture> pictures, int index, Func<long, byte[]?> load)
    {
        _pictures = pictures;
        _load = load;
        _index = index;
        Loading = LoadAsync();
    }

    public string Name => _pictures[_index].Name;
    public string Position => $"{_index + 1} / {_pictures.Count}";

    /// <summary>The load of the current picture.</summary>
    public Task Loading { get; private set; }

    [ObservableProperty] private BitmapSource? _image;
    [ObservableProperty] private bool _isLoading;

    /// <summary>Why there is no picture, or null.</summary>
    [ObservableProperty] private string? _message;

    private bool CanGoNext => _index < _pictures.Count - 1;
    private bool CanGoPrevious => _index > 0;

    [RelayCommand(CanExecute = nameof(CanGoNext))]
    private void Next() { if (CanGoNext) GoTo(_index + 1); }

    [RelayCommand(CanExecute = nameof(CanGoPrevious))]
    private void Previous() { if (CanGoPrevious) GoTo(_index - 1); }

    private void GoTo(int index)
    {
        _index = index;
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Position));
        NextCommand.NotifyCanExecuteChanged();
        PreviousCommand.NotifyCanExecuteChanged();
        Loading = LoadAsync();
    }

    private async Task LoadAsync()
    {
        var request = Interlocked.Increment(ref _request);
        var id = _pictures[_index].Id;
        Image = null;
        Message = null;
        IsLoading = true;
        BitmapSource? image = null;
        try
        {
            image = await Task.Run(() =>
            {
                // Skipped over while waiting for a thread: do not read it at all.
                if (request != Volatile.Read(ref _request)) return null;
                var bytes = _load(id);
                return bytes is null || request != Volatile.Read(ref _request) ? null : Decode(bytes);
            });
        }
        catch (Exception)
        {
            // Damaged data, a disk error, not enough memory…: the viewer says so and stays usable.
        }
        if (request != _request) return;
        Image = image;
        Message = image is null ? "This picture could not be opened." : null;
        IsLoading = false;
    }

    private static BitmapSource Decode(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        var frame = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        frame.Freeze();
        return frame;
    }
}
