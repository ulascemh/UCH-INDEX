namespace UchArchiver.Core.Logging;

public enum LogLevel { Info, Warn, Error }

public sealed record LogEntry(DateTimeOffset Time, LogLevel Level, string Message);

/// <summary>Thread-safe operation log shown in the GUI console. Keeps the newest 5000 entries.</summary>
public sealed class ConsoleLog
{
    private const int Capacity = 5000;
    private readonly Queue<LogEntry> _entries = new();
    private readonly Lock _gate = new();

    public event Action<LogEntry>? Written;

    public void Info(string message) => Write(LogLevel.Info, message);
    public void Warn(string message) => Write(LogLevel.Warn, message);
    public void Error(string message) => Write(LogLevel.Error, message);

    public IReadOnlyList<LogEntry> Snapshot()
    {
        lock (_gate) return _entries.ToList();
    }

    private void Write(LogLevel level, string message)
    {
        var entry = new LogEntry(DateTimeOffset.Now, level, message);
        lock (_gate)
        {
            _entries.Enqueue(entry);
            while (_entries.Count > Capacity) _entries.Dequeue();
        }
        var handlers = Written;
        if (handlers is null) return;
        // A failing subscriber (e.g. a UI handler) must never break the operation that is logging.
        foreach (var h in handlers.GetInvocationList().Cast<Action<LogEntry>>())
        {
            try { h(entry); }
            catch (Exception) { }
        }
    }
}
