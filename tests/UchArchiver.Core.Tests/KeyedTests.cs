using System.Text.RegularExpressions;
using UchArchiver.Core.Crypto;

namespace UchArchiver.Core.Tests;

public class KeyedTests
{
    private static readonly byte[] Hash = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();

    [Fact]
    public void ArchivePassword_Is64LowercaseHex()
    {
        using var k = TestKeys.New();
        Assert.Matches(new Regex("^[0-9a-f]{64}$"), Keyed.ArchivePassword(k, Hash));
    }

    [Fact]
    public void ArchivePassword_DeterministicPerKeyAndHash()
    {
        var salt = MasterKey.NewSalt();
        using var a = MasterKey.Derive("pw", salt, KdfParams.Fast);
        using var b = MasterKey.Derive("pw", salt, KdfParams.Fast);
        Assert.Equal(Keyed.ArchivePassword(a, Hash), Keyed.ArchivePassword(b, Hash));
        var other = (byte[])Hash.Clone();
        other[0] ^= 1;
        Assert.NotEqual(Keyed.ArchivePassword(a, Hash), Keyed.ArchivePassword(a, other));
    }

    [Fact]
    public void ArchivePassword_DiffersByMasterPassword()
    {
        var salt = MasterKey.NewSalt();
        using var a = MasterKey.Derive("pw", salt, KdfParams.Fast);
        using var b = MasterKey.Derive("pw2", salt, KdfParams.Fast);
        Assert.NotEqual(Keyed.ArchivePassword(a, Hash), Keyed.ArchivePassword(b, Hash));
    }

    [Fact]
    public void Fingerprint_Is32Bytes_Deterministic()
    {
        using var k = TestKeys.New();
        var a = Keyed.Fingerprint(k, Hash);
        Assert.Equal(32, a.Length);
        Assert.True(a.SequenceEqual(Keyed.Fingerprint(k, Hash)));
    }

    [Fact]
    public void Fingerprint_NotEqualToRawHash()
    {
        using var k = TestKeys.New();
        Assert.False(Keyed.Fingerprint(k, Hash).SequenceEqual(Hash));
    }

    [Fact]
    public void Fingerprint_DiffersFromArchivePasswordBytes()
    {
        using var k = TestKeys.New();
        var pwBytes = Convert.FromHexString(Keyed.ArchivePassword(k, Hash));
        Assert.False(Keyed.Fingerprint(k, Hash).SequenceEqual(pwBytes));
    }
}
