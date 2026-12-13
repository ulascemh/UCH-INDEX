namespace UchArchiver.Core.Archive;

/// <summary>FAT32-safe volume sizing. One volume is at most 4 GiB - 1 byte.</summary>
public static class VolumePlanner
{
    /// <summary>FAT32 maximum file size; passed to 7-Zip as -v4294967295b.</summary>
    public const long ChunkBytes = 4294967295;

    private const long OneMiB = 1024 * 1024;

    /// <summary>Usable payload per volume: chunk - 0.5% - 1 MiB.</summary>
    public static long Capacity { get; } = ChunkBytes - (long)Math.Floor(ChunkBytes * 0.005) - OneMiB;

    public static int VolumeCount(long payloadBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(payloadBytes);
        return (int)Math.Max(1, (payloadBytes + Capacity - 1) / Capacity);
    }

    /// <summary>Free space needed on the target for a payload, including the per-volume safety margin.</summary>
    public static long RequiredFreeBytes(long payloadBytes) =>
        payloadBytes + VolumeCount(payloadBytes) * (ChunkBytes - Capacity);
}
