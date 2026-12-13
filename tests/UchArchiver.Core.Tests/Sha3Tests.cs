using UchArchiver.Core.Hashing;

namespace UchArchiver.Core.Tests;

public class Sha3Tests
{
    [Fact]
    public void HashBytes_EmptyInput_MatchesKnownVector() =>
        Assert.Equal("a7ffc6f8bf1ed76651c14756a061d662f580ff4de43b49fa82d80a4b80f8434a",
            Convert.ToHexStringLower(Sha3.HashBytes([])));

    [Fact]
    public async Task HashFileAsync_MatchesHashBytes()
    {
        using var t = new TempDir();
        var data = TempDir.Random(3 * 1024 * 1024 + 17);
        var path = t.File("a.bin", data);
        long reported = 0;
        var progress = new SyncProgress<long>(n => reported += n);
        var hash = await Sha3.HashFileAsync(path, progress, CancellationToken.None);
        Assert.Equal(Sha3.HashBytes(data), hash);
        Assert.Equal(data.Length, reported);
    }
}

/// <summary>IProgress that invokes synchronously (Progress&lt;T&gt; posts asynchronously).</summary>
internal sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
{
    public void Report(T value) => handler(value);
}
