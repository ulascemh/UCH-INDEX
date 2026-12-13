using UchArchiver.Core.Crypto;

namespace UchArchiver.Core.Tests;

internal static class TestKeys
{
    public static MasterKey New(string password = "master-pw") =>
        MasterKey.Derive(password, MasterKey.NewSalt(), KdfParams.Fast);
}
