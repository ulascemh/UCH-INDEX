namespace UchArchiver.Core.Tests;

/// <summary>IProgress that invokes synchronously (Progress&lt;T&gt; posts asynchronously).</summary>
internal sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
{
    public void Report(T value) => handler(value);
}
