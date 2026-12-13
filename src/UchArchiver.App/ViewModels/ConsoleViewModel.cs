using System.Collections.ObjectModel;
using UchArchiver.Core.Logging;

namespace UchArchiver.App.ViewModels;

/// <summary>The bottom console: mirrors the operation log, newest last.</summary>
public sealed class ConsoleViewModel
{
    public const int MaxLines = 2000;

    private readonly Action<Action> _dispatch;

    public ConsoleViewModel(ConsoleLog log, Action<Action> dispatch)
    {
        _dispatch = dispatch;
        foreach (var e in log.Snapshot().TakeLast(MaxLines)) Lines.Add(Render(e));
        log.Written += e => _dispatch(() => Append(Render(e)));
    }

    public ObservableCollection<string> Lines { get; } = [];

    private void Append(string line)
    {
        Lines.Add(line);
        while (Lines.Count > MaxLines) Lines.RemoveAt(0);
    }

    private static string Render(LogEntry e) =>
        $"{e.Time:HH:mm:ss} {e.Level.ToString().ToUpperInvariant(),-5} {e.Message}";
}
