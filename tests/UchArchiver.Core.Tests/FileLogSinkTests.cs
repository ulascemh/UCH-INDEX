using System.Text.RegularExpressions;
using UchArchiver.Core.Logging;

namespace UchArchiver.Core.Tests;

public class FileLogSinkTests
{
    [Fact]
    public void WritesLines_ToDailyFile()
    {
        using var t = new TempDir();
        var logs = Path.Combine(t.Path, "logs");
        var log = new ConsoleLog();
        using (new FileLogSink(log, logs))
        {
            log.Info("hello şarkı");
            log.Error("boom");
        }
        var file = Path.Combine(logs, DateTime.Now.ToString("yyyy-MM-dd") + ".log");
        var lines = File.ReadAllLines(file);
        Assert.Equal(2, lines.Length);
        Assert.Matches(new Regex(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2} INFO hello şarkı$"), lines[0]);
        Assert.EndsWith("ERROR boom", lines[1]);
    }

    [Fact]
    public void Dispose_Unsubscribes()
    {
        using var t = new TempDir();
        var logs = Path.Combine(t.Path, "logs");
        var log = new ConsoleLog();
        new FileLogSink(log, logs).Dispose();
        log.Info("after");
        var file = Path.Combine(logs, DateTime.Now.ToString("yyyy-MM-dd") + ".log");
        Assert.False(File.Exists(file) && File.ReadAllText(file).Contains("after"));
    }
}
