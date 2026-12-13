using System.Buffers;
using System.Security.Cryptography;

namespace UchArchiver.Core.Hashing;

/// <summary>Streamed SHA3-256 hashing.</summary>
public static class Sha3
{
    private const int BufferSize = 1024 * 1024;

    public static byte[] HashBytes(ReadOnlySpan<byte> data) => SHA3_256.HashData(data);

    public static async Task<byte[]> HashFileAsync(string path, IProgress<long>? bytesRead, CancellationToken ct)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize,
            FileOptions.SequentialScan | FileOptions.Asynchronous);
        using var sha = SHA3_256.Create();
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            int n;
            while ((n = await fs.ReadAsync(buffer.AsMemory(0, BufferSize), ct)) > 0)
            {
                sha.TransformBlock(buffer, 0, n, null, 0);
                bytesRead?.Report(n);
            }
            sha.TransformFinalBlock([], 0, 0);
            return sha.Hash!;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
