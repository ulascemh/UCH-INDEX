namespace UchArchiver.Core.Crypto;

/// <summary>Argon2id cost parameters.</summary>
public sealed record KdfParams(int MemoryKiB, int Iterations, int Parallelism)
{
    /// <summary>Production parameters: 256 MiB, 3 passes, 4 lanes.</summary>
    public static KdfParams Default { get; } = new(262144, 3, 4);

    /// <summary>Cheap parameters for tests only.</summary>
    public static KdfParams Fast { get; } = new(8192, 1, 1);
}
