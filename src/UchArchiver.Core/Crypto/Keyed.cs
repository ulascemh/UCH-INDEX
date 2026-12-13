using System.Security.Cryptography;

namespace UchArchiver.Core.Crypto;

/// <summary>Values derived from the master MAC key: archive passwords and duplicate fingerprints.</summary>
public static class Keyed
{
    private static readonly byte[] FingerprintPrefix = "fp\0"u8.ToArray();

    static Keyed()
    {
        if (!HMACSHA3_256.IsSupported)
            throw new PlatformNotSupportedException("SHA3-256 is not supported on this Windows version.");
    }

    /// <summary>Archive password: lowercase hex of HMAC-SHA3-256(MacKey, contentHash), 64 characters.</summary>
    public static string ArchivePassword(MasterKey k, ReadOnlySpan<byte> contentHash) =>
        Convert.ToHexStringLower(HMACSHA3_256.HashData(k.MacKey, contentHash));

    /// <summary>Keyed duplicate-lookup value: HMAC-SHA256(MacKey, "fp\0" || fileSha3), 32 bytes.</summary>
    public static byte[] Fingerprint(MasterKey k, ReadOnlySpan<byte> fileSha3)
    {
        var input = new byte[FingerprintPrefix.Length + fileSha3.Length];
        FingerprintPrefix.CopyTo(input, 0);
        fileSha3.CopyTo(input.AsSpan(FingerprintPrefix.Length));
        return HMACSHA256.HashData(k.MacKey, input);
    }
}
