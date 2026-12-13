using UchArchiver.Core.Logging;

namespace UchArchiver.Core.Tests;

public class ConsoleLogTests
{
    [Fact]
    public void RaisesEvent_WithLevelAndMessage()
    {
        var log = new ConsoleLog();
        LogEntry? got = null;
        log.Written += e => got = e;
        log.Warn("careful");
        Assert.NotNull(got);
        Assert.Equal(LogLevel.Warn, got.Level);
        Assert.Equal("careful", got.Message);
    }

    [Fact]
    public void Snapshot_CapsAt5000_KeepingNewest()
    {
        var log = new ConsoleLog();
        for (var i = 0; i < 5010; i++) log.Info($"m{i}");
        var snap = log.Snapshot();
        Assert.Equal(5000, snap.Count);
        Assert.Equal("m10", snap[0].Message);
        Assert.Equal("m5009", snap[^1].Message);
    }

    [Fact]
    public void SubscriberThrows_DoesNotPropagate_OthersStillCalled()
    {
        var log = new ConsoleLog();
        var called = false;
        log.Written += _ => throw new InvalidOperationException("bad subscriber");
        log.Written += _ => called = true;
        log.Info("x");
        Assert.True(called);
        Assert.Equal("x", Assert.Single(log.Snapshot()).Message);
    }
}
