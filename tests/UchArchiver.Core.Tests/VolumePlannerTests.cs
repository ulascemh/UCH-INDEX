using UchArchiver.Core.Archive;

namespace UchArchiver.Core.Tests;

public class VolumePlannerTests
{
    [Fact] public void ChunkBytes_IsFat32Max() => Assert.Equal(4294967295L, VolumePlanner.ChunkBytes);
    [Fact] public void Capacity_Is4272443883() => Assert.Equal(4272443883L, VolumePlanner.Capacity);
    [Fact] public void VolumeCount_Zero_Is1() => Assert.Equal(1, VolumePlanner.VolumeCount(0));
    [Fact] public void VolumeCount_AtCapacity_Is1() => Assert.Equal(1, VolumePlanner.VolumeCount(VolumePlanner.Capacity));
    [Fact] public void VolumeCount_CapacityPlus1_Is2() => Assert.Equal(2, VolumePlanner.VolumeCount(VolumePlanner.Capacity + 1));
    [Fact] public void VolumeCount_10GB_Is3() => Assert.Equal(3, VolumePlanner.VolumeCount(10_000_000_000));
    [Fact] public void RequiredFreeBytes_1000() => Assert.Equal(1000L + 22523412L, VolumePlanner.RequiredFreeBytes(1000));
}
