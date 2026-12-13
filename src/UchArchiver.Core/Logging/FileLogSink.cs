using System.Text;

namespace UchArchiver.Core.Logging;

/// <summary>Appends every console log entry to logs\yyyy-MM-dd.log.</summary>
public sealed class FileLogSink : IDisposable
{
    private readonly ConsoleLog _log;
    private readonly string _dir;
    private readonly Lock _gate = new();

    public FileLogSink(ConsoleLog log, string logsDir)
    {
        _log = log;
        _dir = logsDir;
        Directory.CreateDirectory(_dir);
        _log.Written += OnWritten;
    }

    private void OnWritten(LogEntry e)
    {
        var line = $"{e.Time:yyyy-MM-dd HH:mm:ss} {e.Level.ToString().ToUpperInvariant()} {e.Message}{Environment.NewLine}";
        var file = Path.Combine(_dir, $"{e.Time:yyyy-MM-dd}.log");
        lock (_gate) File.AppendAllText(file, line, new UTF8Encoding(false));
    }

    public void Dispose() => _log.Written -= OnWritten;
}
