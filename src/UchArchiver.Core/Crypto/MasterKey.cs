using System.Security.Cryptography;
using System.Text;
using Konscious.Security.Cryptography;

namespace UchArchiver.Core.Crypto;

/// <summary>
/// Keys derived from the master password with Argon2id. Holds an encryption key (AES-256)
/// and a MAC key (HMAC) and wipes both on dispose.
/// </summary>
public sealed class MasterKey : IDisposable
{
    public const int KeySize = 32;
    public const int SaltSize = 16;

    private readonly byte[] _material;
    private bool _disposed;

    private MasterKey(byte[] material) => _material = material;

    public ReadOnlySpan<byte> EncKey
    {
        get { ObjectDisposedException.ThrowIf(_disposed, this); return _material.AsSpan(0, KeySize); }
    }

    public ReadOnlySpan<byte> MacKey
    {
        get { ObjectDisposedException.ThrowIf(_disposed, this); return _material.AsSpan(KeySize, KeySize); }
    }

    public static byte[] NewSalt() => RandomNumberGenerator.GetBytes(SaltSize);

    public static MasterKey Derive(string password, byte[] salt, KdfParams p)
    {
        ArgumentNullException.ThrowIfNull(password);
        ArgumentNullException.ThrowIfNull(salt);
        ArgumentNullException.ThrowIfNull(p);

        var pwBytes = Encoding.UTF8.GetBytes(password);
        try
        {
            using var argon = new Argon2id(pwBytes)
            {
                Salt = salt,
                MemorySize = p.MemoryKiB,
                Iterations = p.Iterations,
                DegreeOfParallelism = p.Parallelism,
            };
            return new MasterKey(argon.GetBytes(KeySize * 2));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pwBytes);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        CryptographicOperations.ZeroMemory(_material);
        _disposed = true;
    }
}
