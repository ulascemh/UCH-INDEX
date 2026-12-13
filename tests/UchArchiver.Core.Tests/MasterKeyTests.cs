using UchArchiver.Core.Crypto;

namespace UchArchiver.Core.Tests;

public class MasterKeyTests
{
    [Fact]
    public void Derive_IsDeterministic_ForSamePasswordAndSalt()
    {
        var salt = MasterKey.NewSalt();
        using var a = MasterKey.Derive("pw", salt, KdfParams.Fast);
        using var b = MasterKey.Derive("pw", salt, KdfParams.Fast);
        Assert.True(a.EncKey.SequenceEqual(b.EncKey));
        Assert.True(a.MacKey.SequenceEqual(b.MacKey));
    }

    [Fact]
    public void Derive_DiffersByPasswordAndSalt()
    {
        var s1 = MasterKey.NewSalt();
        var s2 = MasterKey.NewSalt();
        using var a = MasterKey.Derive("pw", s1, KdfParams.Fast);
        using var b = MasterKey.Derive("pw2", s1, KdfParams.Fast);
        using var c = MasterKey.Derive("pw", s2, KdfParams.Fast);
        Assert.False(a.EncKey.SequenceEqual(b.EncKey));
        Assert.False(a.EncKey.SequenceEqual(c.EncKey));
    }

    [Fact]
    public void EncKey_And_MacKey_AreDistinct_32Bytes()
    {
        using var k = MasterKey.Derive("pw", MasterKey.NewSalt(), KdfParams.Fast);
        Assert.Equal(32, k.EncKey.Length);
        Assert.Equal(32, k.MacKey.Length);
        Assert.False(k.EncKey.SequenceEqual(k.MacKey));
    }

    [Fact]
    public void Dispose_ThenAccessKey_Throws()
    {
        var k = MasterKey.Derive("pw", MasterKey.NewSalt(), KdfParams.Fast);
        k.Dispose();
        Assert.Throws<ObjectDisposedException>(() => k.EncKey.Length);
        Assert.Throws<ObjectDisposedException>(() => k.MacKey.Length);
    }

    [Fact]
    public void NewSalt_Is16RandomBytes()
    {
        var a = MasterKey.NewSalt();
        var b = MasterKey.NewSalt();
        Assert.Equal(16, a.Length);
        Assert.False(a.SequenceEqual(b));
    }
}
