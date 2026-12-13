using System.Security.Cryptography;
using System.Text;

namespace UchArchiver.Core.Crypto;

/// <summary>
/// Encrypts individual vault values with AES-256-GCM. Each blob is bound to its location
/// (table, column, row id) through the associated data, so blobs cannot be swapped between rows.
/// Blob layout: nonce(12) || ciphertext || tag(16).
/// </summary>
public static class FieldCipher
{
    private const int NonceSize = 12;
    private const int TagSize = 16;

    public static string Aad(string table, string column, long rowId) => $"{table}|{column}|{rowId}";

    public static byte[] Encrypt(MasterKey k, ReadOnlySpan<byte> plain, string aad)
    {
        var blob = new byte[NonceSize + plain.Length + TagSize];
        var nonce = blob.AsSpan(0, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(k.EncKey, TagSize);
        aes.Encrypt(nonce, plain, blob.AsSpan(NonceSize, plain.Length),
            blob.AsSpan(NonceSize + plain.Length, TagSize), Encoding.UTF8.GetBytes(aad));
        return blob;
    }

    public static byte[] Decrypt(MasterKey k, ReadOnlySpan<byte> blob, string aad)
    {
        if (blob.Length < NonceSize + TagSize)
            throw new CryptographicException("Encrypted value is truncated.");
        var len = blob.Length - NonceSize - TagSize;
        var plain = new byte[len];
        using var aes = new AesGcm(k.EncKey, TagSize);
        aes.Decrypt(blob[..NonceSize], blob.Slice(NonceSize, len), blob[^TagSize..], plain,
            Encoding.UTF8.GetBytes(aad));
        return plain;
    }

    public static byte[] EncryptString(MasterKey k, string text, string aad) =>
        Encrypt(k, Encoding.UTF8.GetBytes(text), aad);

    public static string DecryptString(MasterKey k, ReadOnlySpan<byte> blob, string aad) =>
        Encoding.UTF8.GetString(Decrypt(k, blob, aad));
}
