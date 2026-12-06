using System.Buffers.Binary;
using System.Text;
using System.Xml;
using OpenSix.Core.Formats.Meta;
using OpenSix.Core.Formats.Rdr2;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

public class Rdr2MetadataTests
{
    const string TypeName = "TestRdr2Metadata";
    const string EnumName = "TestRdr2Enum";

    [Theory]
    [InlineData(16, PsoLayout.GtaV)]
    [InlineData(24, PsoLayout.Rdr2)]
    public void IdentifiesPsoMapLayoutsAndLeavesTheStreamPosition(int headerSize, PsoLayout layout)
    {
        byte[] data = Chunk("PSIN", 32);
        byte[] map = Chunk("PMAP", headerSize + 16);
        BinaryPrimitives.WriteUInt32BigEndian(map.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt16BigEndian(map.AsSpan(headerSize == 24 ? 16 : 12), 1);
        BinaryPrimitives.WriteUInt32BigEndian(map.AsSpan(headerSize + 4), 16);
        BinaryPrimitives.WriteUInt32BigEndian(map.AsSpan(headerSize + 12), 16);
        byte[] schema = Chunk("PSCH", 32);
        BinaryPrimitives.WriteUInt32BigEndian(schema.AsSpan(8), 1);
        using var input = new MemoryStream([0xAA, .. data, .. map, .. schema]) { Position = 1 };
        Assert.Equal(layout, PsoLayoutProbe.Detect(input));
        Assert.Equal(1, input.Position);

        BinaryPrimitives.WriteUInt32BigEndian(map.AsSpan(headerSize + 12), 24);
        using var invalidBlock = new MemoryStream([.. data, .. map, .. schema]);
        Assert.Equal(PsoLayout.Unknown, PsoLayoutProbe.Detect(invalidBlock));
        using var incomplete = new MemoryStream([.. data, .. map]);
        Assert.Equal(PsoLayout.Unknown, PsoLayoutProbe.Detect(incomplete));
    }

    [Fact]
    public void ReadsWidePso6PointerAndEnumRows()
    {
        const int stringOffset = 0x1050;
        byte[] psin = Chunk("PSIN", 0x40 + stringOffset + 16);
        BinaryPrimitives.WriteUInt32BigEndian(psin.AsSpan(0x10), ((stringOffset & 0xFFFu) << 20) | 2);
        BinaryPrimitives.WriteUInt32LittleEndian(psin.AsSpan(0x14), stringOffset >> 12);
        BinaryPrimitives.WriteInt16BigEndian(psin.AsSpan(0x18), -2);
        "stock-like text\0"u8.CopyTo(psin.AsSpan(0x40 + stringOffset));

        byte[] pmap = Chunk("PMAP", 24 + 32);
        BinaryPrimitives.WriteUInt32BigEndian(pmap.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt16BigEndian(pmap.AsSpan(16), 2);
        BinaryPrimitives.WriteUInt32BigEndian(pmap.AsSpan(24), Hash(TypeName));
        BinaryPrimitives.WriteUInt32BigEndian(pmap.AsSpan(28), 0x10);
        BinaryPrimitives.WriteUInt32BigEndian(pmap.AsSpan(36), 0x10);
        BinaryPrimitives.WriteUInt32BigEndian(pmap.AsSpan(40), 0x100);
        BinaryPrimitives.WriteUInt32BigEndian(pmap.AsSpan(44), 0x40);
        BinaryPrimitives.WriteUInt32BigEndian(pmap.AsSpan(52), stringOffset + 16);

        byte[] schema = Chunk("PSCH", 28 + 36 + 20);
        BinaryPrimitives.WriteUInt32BigEndian(schema.AsSpan(8), 2);
        BinaryPrimitives.WriteUInt32BigEndian(schema.AsSpan(12), Hash(TypeName));
        BinaryPrimitives.WriteUInt32BigEndian(schema.AsSpan(16), 28);
        BinaryPrimitives.WriteUInt32BigEndian(schema.AsSpan(20), Hash(EnumName));
        BinaryPrimitives.WriteUInt32BigEndian(schema.AsSpan(24), 64);
        BinaryPrimitives.WriteUInt16BigEndian(schema.AsSpan(30), 2);
        BinaryPrimitives.WriteUInt32BigEndian(schema.AsSpan(32), 0x10);
        BinaryPrimitives.WriteUInt32BigEndian(schema.AsSpan(40), Hash("Caption"));
        schema[44] = (byte)PsoParserType.String;
        schema[45] = 2;
        BinaryPrimitives.WriteUInt32BigEndian(schema.AsSpan(52), Hash("Mode"));
        schema[56] = (byte)PsoParserType.Enum;
        schema[57] = 2;
        BinaryPrimitives.WriteUInt16BigEndian(schema.AsSpan(58), 8);
        BinaryPrimitives.WriteUInt32BigEndian(schema.AsSpan(60), Hash(EnumName));
        schema[64] = 1;
        BinaryPrimitives.WriteUInt16BigEndian(schema.AsSpan(66), 1);
        BinaryPrimitives.WriteUInt32BigEndian(schema.AsSpan(68), Hash("Negative"));
        BinaryPrimitives.WriteInt32BigEndian(schema.AsSpan(80), -2);

        byte[] data = [.. psin, .. pmap, .. schema];
        var names = new MetaNames();
        names.AddRange([TypeName, "Caption", "Mode", "Negative"]);
        var document = Rdr2MetadataDocument.Read(data, names);
        var xml = ParseXml(document);

        Assert.Equal("stock-like text", xml.SelectSingleNode($"/{TypeName}/Caption")?.InnerText);
        Assert.Equal("Negative", xml.SelectSingleNode($"/{TypeName}/Mode")?.InnerText);
        var file = MetaFile.LoadRdr2Pso(data);
        Assert.Throws<InvalidOperationException>(() => new MetaWriter(file).Write(new MetaReader(file).ReadRoot(), []));
    }

    [Fact]
    public void ReadsShiftedRsc8MetaHeaderAndUnsignedIdentifier()
    {
        const int header = 16, virtualSize = 0x100;
        const ulong root = 0x50000000;
        byte[] data = new byte[header + virtualSize];
        "RSC8"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 0x1F03);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), virtualSize);
        Span<byte> resource = data.AsSpan(header);
        "0DRP"u8.CopyTo(resource[0x10..]);
        BinaryPrimitives.WriteUInt32LittleEndian(resource[0x20..], 1);
        BinaryPrimitives.WriteUInt64LittleEndian(resource[0x28..], root + 0x60);
        BinaryPrimitives.WriteUInt64LittleEndian(resource[0x38..], root + 0xB0);
        BinaryPrimitives.WriteUInt16LittleEndian(resource[0x48..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(resource[0x4C..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(resource[0x60..], Hash(TypeName));
        BinaryPrimitives.WriteUInt64LittleEndian(resource[0x70..], root + 0x90);
        BinaryPrimitives.WriteUInt32LittleEndian(resource[0x78..], 8);
        BinaryPrimitives.WriteUInt16LittleEndian(resource[0x7E..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(resource[0x90..], Hash("Id"));
        resource[0x98] = (byte)MetaDataType.UInt64Id;
        BinaryPrimitives.WriteUInt32LittleEndian(resource[0xB0..], Hash(TypeName));
        BinaryPrimitives.WriteUInt32LittleEndian(resource[0xB4..], 8);
        BinaryPrimitives.WriteUInt64LittleEndian(resource[0xB8..], root + 0xC0);
        BinaryPrimitives.WriteUInt64LittleEndian(resource[0xC0..], ulong.MaxValue);

        var names = new MetaNames();
        names.AddRange([TypeName, "Id"]);
        var xml = ParseXml(Rdr2MetadataDocument.Read(data, names));
        Assert.Equal("18446744073709551615", xml.SelectSingleNode($"/{TypeName}/Id/@value")?.Value);
    }

    [Fact]
    public void ReadsRsc8MapKeysBeforeValues()
    {
        const int header = 16, virtualSize = 0x180;
        const ulong root = 0x50000000;
        byte[] data = new byte[header + virtualSize];
        "RSC8"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 0x1F03);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), virtualSize);
        Span<byte> resource = data.AsSpan(header);
        "0DRP"u8.CopyTo(resource[0x10..]);
        BinaryPrimitives.WriteUInt32LittleEndian(resource[0x20..], 1);
        BinaryPrimitives.WriteUInt64LittleEndian(resource[0x28..], root + 0x60);
        BinaryPrimitives.WriteUInt64LittleEndian(resource[0x38..], root + 0xC0);
        BinaryPrimitives.WriteUInt16LittleEndian(resource[0x48..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(resource[0x4C..], 2);

        BinaryPrimitives.WriteUInt32LittleEndian(resource[0x60..], Hash(TypeName));
        BinaryPrimitives.WriteUInt64LittleEndian(resource[0x70..], root + 0x80);
        BinaryPrimitives.WriteUInt32LittleEndian(resource[0x78..], 32);
        BinaryPrimitives.WriteUInt16LittleEndian(resource[0x7E..], 3);
        BinaryPrimitives.WriteUInt32LittleEndian(resource[0x80..], MetaMemberInfo.PseudoNameHash);
        resource[0x88] = (byte)MetaDataType.U32;
        BinaryPrimitives.WriteUInt32LittleEndian(resource[0x90..], MetaMemberInfo.PseudoNameHash);
        resource[0x98] = (byte)MetaDataType.U64;
        BinaryPrimitives.WriteUInt32LittleEndian(resource[0xA0..], Hash("Attributes"));
        resource[0xA8] = (byte)MetaDataType.AtBinaryMap64;
        BinaryPrimitives.WriteUInt32LittleEndian(resource[0xAC..], 0x00010000);

        BinaryPrimitives.WriteUInt32LittleEndian(resource[0xC0..], Hash(TypeName));
        BinaryPrimitives.WriteUInt32LittleEndian(resource[0xC4..], 32);
        BinaryPrimitives.WriteUInt64LittleEndian(resource[0xC8..], root + 0x100);
        BinaryPrimitives.WriteUInt32LittleEndian(resource[0xD0..], MetaMemberInfo.PseudoNameHash);
        BinaryPrimitives.WriteUInt32LittleEndian(resource[0xD4..], 16);
        BinaryPrimitives.WriteUInt64LittleEndian(resource[0xD8..], root + 0x140);

        resource[0x100] = 1;
        BinaryPrimitives.WriteUInt64LittleEndian(resource[0x108..], 2);
        BinaryPrimitives.WriteUInt16LittleEndian(resource[0x110..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(resource[0x140..], 7);
        BinaryPrimitives.WriteUInt64LittleEndian(resource[0x148..], 2048);

        var names = new MetaNames();
        names.AddRange([TypeName, "Attributes"]);
        var xml = ParseXml(Rdr2MetadataDocument.Read(data, names));
        Assert.Equal("7", xml.SelectSingleNode($"/{TypeName}/Attributes/Item/Key/@value")?.Value);
        Assert.Equal("2048", xml.SelectSingleNode($"/{TypeName}/Attributes/Item/Value/@value")?.Value);
    }

    static XmlDocument ParseXml(Rdr2MetadataDocument document)
    {
        Assert.Empty(document.Issues);
        var xml = new XmlDocument();
        using var stream = new MemoryStream(document.Xml);
        xml.Load(stream);
        return xml;
    }

    static byte[] Chunk(string name, int length)
    {
        byte[] data = new byte[length];
        Encoding.ASCII.GetBytes(name).CopyTo(data, 0);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(4), length);
        return data;
    }

    static uint Hash(string text) => GtaHash.JoaatCaseSensitive(text);
}
