using System.Security.Cryptography;
using System.Text;
using UchArchiver.Core.Crypto;

namespace UchArchiver.Core.Tests;

public class FieldCipherTests
{
    private static readonly string Aad1 = FieldCipher.Aad("archives", "payload", 1);

    [Fact]
    public void Aad_HasTableColumnRowFormat() =>
        Assert.Equal("archives|payload|1", Aad1);

    [Fact]
    public void RoundTrip_ReturnsOriginal()
    {
        using var k = TestKeys.New();
        const string text = "Çağrı şarkı 🎵";
        var blob = FieldCipher.EncryptString(k, text, Aad1);
        Assert.Equal(text, FieldCipher.DecryptString(k, blob, Aad1));
    }

    [Fact]
    public void SameInput_ProducesDifferentBlobs()
    {
        using var k = TestKeys.New();
        var a = FieldCipher.EncryptString(k, "same", Aad1);
        var b = FieldCipher.EncryptString(k, "same", Aad1);
        Assert.False(a.SequenceEqual(b));
    }

    [Fact]
    public void WrongAad_Throws()
    {
        using var k = TestKeys.New();
        var blob = FieldCipher.EncryptString(k, "x", Aad1);
        Assert.ThrowsAny<CryptographicException>(() =>
            FieldCipher.DecryptString(k, blob, FieldCipher.Aad("archives", "payload", 2)));
    }

    [Fact]
    public void TamperedByte_Throws()
    {
        using var k = TestKeys.New();
        var blob = FieldCipher.EncryptString(k, "hello world", Aad1);
        blob[15] ^= 0x01;
        Assert.ThrowsAny<CryptographicException>(() => FieldCipher.DecryptString(k, blob, Aad1));
    }

    [Fact]
    public void WrongKey_Throws()
    {
        using var k1 = TestKeys.New("a");
        using var k2 = TestKeys.New("b");
        var blob = FieldCipher.EncryptString(k1, "x", Aad1);
        Assert.ThrowsAny<CryptographicException>(() => FieldCipher.DecryptString(k2, blob, Aad1));
    }

    [Fact]
    public void Blob_DoesNotContainPlaintext()
    {
        using var k = TestKeys.New();
        var plain = Encoding.UTF8.GetBytes("SECRET-TAG-123");
        var blob = FieldCipher.Encrypt(k, plain, Aad1);
        Assert.Equal(-1, blob.AsSpan().IndexOf(plain));
        Assert.Equal(12 + plain.Length + 16, blob.Length);
    }

    [Fact]
    public void EmptyPlaintext_RoundTrips()
    {
        using var k = TestKeys.New();
        var blob = FieldCipher.Encrypt(k, ReadOnlySpan<byte>.Empty, Aad1);
        Assert.Empty(FieldCipher.Decrypt(k, blob, Aad1));
    }

    [Fact]
    public void TruncatedBlob_Throws()
    {
        using var k = TestKeys.New();
        Assert.ThrowsAny<CryptographicException>(() => FieldCipher.Decrypt(k, new byte[10], Aad1));
    }
}
