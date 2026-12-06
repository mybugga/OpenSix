using System.Buffers.Binary;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

public sealed class PlacementFileTests
{
    [Fact]
    public void ReadsGtaIvSectionsInBinaryOrderAndWritesOplOrder()
    {
        const int header = 0x44;
        const int instances = header;
        const int garages = instances + 48;
        const int cars = garages + 48;
        const int timecycles = cars + 56;
        const int blocks = timecycles + 44;
        const int multiplayer = blocks + 132;
        const int lods = multiplayer + 64;
        const int slow = lods + 388;
        var file = new byte[slow + 24];
        WriteWord(file, 0, 3);
        foreach (int offset in new[] { 0x04, 0x0C, 0x10, 0x14, 0x24, 0x28, 0x30, 0x40 })
            WriteWord(file, offset, 1);
        BinaryPrimitives.WriteSingleLittleEndian(file.AsSpan(instances), 12.5f);
        WriteWord(file, instances + 0x1C, 0xABCD);
        WriteWord(file, instances + 0x24, uint.MaxValue);
        "garage"u8.CopyTo(file.AsSpan(garages + 0x28));
        WriteWord(file, cars + 0x18, 0xCAFEBABE);
        WriteWord(file, timecycles + 0x28, 5);
        WriteWord(file, blocks, 31);
        "zone, west"u8.CopyTo(file.AsSpan(blocks + 4));
        WriteWord(file, multiplayer + 0x18, 22);
        WriteWord(file, lods + 0x18, 0x07000002);
        for (int index = 0; index < 10; index++)
        {
            WriteWord(file, lods + 0x1C + index * 4, GtaHash.Joaat(index == 0 ? "lod_one" : "lod_two"));
            (index == 0 ? "lod_one"u8 : "lod_two"u8).CopyTo(file.AsSpan(lods + 0x44 + index * 32));
        }
        BinaryPrimitives.WriteSingleLittleEndian(file.AsSpan(slow), -7.5f);

        string text = PlacementFile.ToText(file, hash => hash == 0xABCD ? "building" : null).ReplaceLineEndings("\n");
        Assert.Contains("version 3\ninst\n12.5, 0, 0, 0, 0, 0, 0, building, 0, -1, 0, 0\nend\n", text);
        Assert.Contains("grge\n0, 0, 0, 0, 0, 0, 0, 0, 0, 0, garage\nend\n", text);
        Assert.Contains("cars\n0, 0, 0, 0, 0, 0, hash:3405691582,", text);
        Assert.Contains("tcyc\n0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 5\nend\n", text);
        Assert.Contains("mlop\n, 22, ", text);
        Assert.Contains("lodm\n0, 0, 0, 0, 0, 0, 2, 7, lod_one, lod_two\nend\n", text);
        Assert.Contains("slow\n-7.5, 0, 0, 0, 0, 0\nend\nblok\n31, \"zone; west\",", text);
        Assert.Equal(file, PlacementFile.FromText(PlacementFile.ToText(file), 3));
    }

    [Fact]
    public void ReadsMaxPayne3InstanceTailAndPackedLightColor()
    {
        const int instances = 0x4C;
        const int lights = instances + 56 + 44 + 132;
        var file = new byte[lights + 116];
        WriteWord(file, 0, 5);
        foreach (int offset in new[] { 0x04, 0x14, 0x30, 0x40 })
            WriteWord(file, offset, 1);
        WriteWord(file, instances + 0x30, uint.MaxValue);
        WriteWord(file, instances + 0x34, 14);
        WriteWord(file, lights, 42);
        WriteWord(file, lights + 0x04, 0x3F9E0651);
        WriteWord(file, lights + 0x20, 0xC2345678);
        WriteWord(file, lights + 0x28, 0x104080FF);
        WriteWord(file, lights + 0x4C, 0xFFFFFFFF);
        WriteWord(file, lights + 0x58, 0x04030201);
        WriteWord(file, lights + 0x68, 0xFEEDFACE);

        string text = PlacementFile.ToText(file).ReplaceLineEndings("\n");
        Assert.Contains("version 5\ninst\n0, 0, 0, 0, 0, 0, 0, hash:0, 0, 0, 0, 0, -1, 14\nend\n", text);
        Assert.Contains("end\nslow\nend\n2dfx\n42,", text);
        string[] light = text.Split('\n').Single(line => line.StartsWith("42, ", StringComparison.Ordinal)).Split(", ");
        Assert.Equal(35, light.Length);
        Assert.Equal(new[] { "16", "64", "128", "255" }, light[10..14]);
        Assert.Equal(new[] { "1", "2", "3", "4" }, light[25..29]);
        Assert.Equal(file, PlacementFile.FromText(text, 5));
        Assert.Throws<InvalidDataException>(() => PlacementFile.ToText(file.AsSpan(0, file.Length - 1)));
    }

    [Fact]
    public void AuthorsNamedModelsAndPreservesQuotedPlacementNames()
    {
        string text = """"
            # Test placement export
            VERSION 3
            cars
            0, 1, 2, 3, 4, 5, hash:0xFEDCBA98, -1, 2, 3, 4, 5, 6, 7
            end
            inst
            1, 2, 3, 0, 0, 0, 1, BUILDING, $FFFF0000, -2, 3, -0
            end
            grge
            1, 2, 3, 4, 5, 6, 7, 8, 9, 10, "a, ""b"""
            end
            """";
        byte[] file = PlacementFile.FromText(text);
        const int instances = 0x44, garages = instances + 48, cars = garages + 48;
        Assert.Equal(cars + 56, file.Length);
        Assert.Equal(1u, ReadWord(file, 0x04));
        Assert.Equal(1u, ReadWord(file, 0x0C));
        Assert.Equal(1u, ReadWord(file, 0x10));
        Assert.Equal(GtaHash.Joaat("building"), ReadWord(file, instances + 0x1C));
        Assert.Equal(0xFFFF0000u, ReadWord(file, instances + 0x20));
        Assert.Equal(0xFFFFFFFEu, ReadWord(file, instances + 0x24));
        Assert.Equal(0x80000000u, ReadWord(file, instances + 0x2C));
        Assert.Equal("a, \"b\"\0\0"u8.ToArray(), file.AsSpan(garages + 0x28, 8).ToArray());
        Assert.Equal(0xFEDCBA98u, ReadWord(file, cars + 0x18));
        Assert.Equal(file, PlacementFile.FromText(PlacementFile.ToText(file)));
    }

    [Theory]
    [InlineData("inst\nend", 3, "must declare")]
    [InlineData("version 5\ninst\nend", 3, "does not match")]
    [InlineData("version 3\nunknown\nend", 3, "unknown OPL section")]
    [InlineData("version 5\nslow\n0, 0, 0, 1, 1, 1\nend", 5, "cannot store")]
    [InlineData("version 3\nslow\n0, 0, 0, 1, 1\nend", 3, "Missing field at column 6")]
    [InlineData("version 3\nslow\n0, 0, 0, 1, 1, 1, 2\nend", 3, "extra fields")]
    [InlineData("version 3\nslow", 3, "missing its end marker")]
    [InlineData("version 3\nlodm\n0, 0, 0, 1, 1, 1, 11, 0\nend", 3, "between 0 and 10")]
    [InlineData("version 3\ngrge\n0, 0, 0, 0, 0, 0, 0, 0, 0, 0, toolongxx\nend", 3, "8-byte")]
    public void RejectsInvalidPlacementDocuments(string text, int version, string message)
    {
        Assert.Contains(message, Assert.Throws<InvalidDataException>(() => PlacementFile.FromText(text, version)).Message);
    }

    static uint ReadWord(byte[] file, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(offset));

    static void WriteWord(byte[] file, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(offset), value);
}
