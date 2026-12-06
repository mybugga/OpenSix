using System.Buffers.Binary;
using System.IO;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

public class GtaIvDrawableDictionaryTests
{
    const uint ExampleHash = 0x46A1B930;

    [Theory]
    [InlineData(false, "example.wdr", "example")]
    [InlineData(true, "example.wdd", "named_model")]
    public void OpensAStaticDrawableOrDictionary(bool dictionary, string fileName, string displayName)
    {
        byte[] file = CreateFixture(dictionary);
        var drawable = Assert.Single(WftFragment.LoadDrawables(file, fileName, hash => hash == ExampleHash ? displayName : null));

        Assert.Equal(displayName, drawable.Name);
        Assert.Equal(3, Assert.Single(drawable.Lods[0]).Positions().Length);
        Assert.NotEmpty(drawable.Lods[2]);
        Assert.NotEmpty(drawable.EmbeddedTextures!.Textures);
        if (dictionary)
            Assert.Equal(new[] { ExampleHash }, GtaIvDrawableDictionary.ReadModelHashes(file));
    }

    [Fact]
    public void RejectsTruncatedWddPointerTable()
    {
        byte[] file = CreateFixture(dictionary: true);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(12 + 0x18), 0x5000FFFF);
        Assert.Throws<InvalidDataException>(() => GtaIvDrawableDictionary.ReadModelHashes(file));
    }

    internal static byte[] CreateFixture(bool dictionary)
    {
        var (system, graphics) = Rsc5Resource.ReadSegments(WftTestFixture.Create(embeddedTexture: true));
        var file = new byte[12 + system.Length + graphics.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(file, Rsc5Resource.Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), 110);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(8), 1 << 31 | (graphics.Length / 256 << 15) | (system.Length / 256));
        var data = file.AsSpan(12, system.Length);
        system.Span.CopyTo(data);
        graphics.Span.CopyTo(file.AsSpan(12 + system.Length));
        const int modelOffset = 0x240;
        if (dictionary)
        {
            data[..0x50].Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(data[0x10..], 0x50000040);
            BinaryPrimitives.WriteUInt16LittleEndian(data[0x14..], 1);
            BinaryPrimitives.WriteUInt16LittleEndian(data[0x16..], 1);
            BinaryPrimitives.WriteUInt32LittleEndian(data[0x18..], 0x50000048);
            BinaryPrimitives.WriteUInt16LittleEndian(data[0x1C..], 1);
            BinaryPrimitives.WriteUInt16LittleEndian(data[0x1E..], 1);
            BinaryPrimitives.WriteUInt32LittleEndian(data[0x40..], ExampleHash);
            BinaryPrimitives.WriteUInt32LittleEndian(data[0x48..], 0x50000000 + modelOffset);
        }
        else
        {
            data.Slice(modelOffset, 0x90).CopyTo(data);
        }
        return file;
    }
}
