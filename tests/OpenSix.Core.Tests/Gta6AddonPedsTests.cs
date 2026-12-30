using System.Buffers.Binary;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.Core.Tests;

/// <summary>Changes that keep a metadata file's checksum (<see cref="Gta6AddonPeds"/>).</summary>
public class Gta6AddonPedsTests
{
    // In an empty slot of a registry, and in the padding of three outfit records.
    public static TheoryData<int[]> Places => new() { new[] { 1000, 1001, 1002, 1003, 1004, 1005 }, new[] { 1025, 1026, 1027, 1057, 1058, 1059, 1089, 1090, 1091 } };

    [Theory]
    [MemberData(nameof(Places))]
    public void FreeBytesKeepTheChecksum(int[] free)
    {
        var original = new byte[0x1000];
        new Random(free.Length).NextBytes(original);
        int checksum = original.Length - 20;
        "PSIN"u8.CopyTo(original);
        BinaryPrimitives.WriteInt32BigEndian(original.AsSpan(4), checksum);
        "CHKS"u8.CopyTo(original.AsSpan(checksum));
        BinaryPrimitives.WriteInt32BigEndian(original.AsSpan(checksum + 4), 20);
        Gta6Pso.UpdateChecksum(original);
        var changed = (byte[])original.Clone();
        changed.AsSpan(100, 50).Fill(7);
        var data = (byte[])changed.Clone();

        Gta6AddonPeds.KeepChecksum(data, original, free);

        var again = (byte[])data.Clone();
        Gta6Pso.UpdateChecksum(again);
        Assert.Equal(original[checksum..], again[checksum..]);
        Assert.All(Enumerable.Range(0, data.Length).Except(free), i => Assert.Equal(changed[i], data[i]));
    }
}
