using System.Xml;
using OpenSix.Core.Formats.Meta;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

public class MetaTests
{
    static uint H(string name) => GtaHash.JoaatCaseSensitive(name);

    /// <summary>
    /// A small PSO file built in code: CTestRoot { name (hash), count (u32), position (vec3v), items (array of hashes),
    /// child (pointer to CTestChild { value (float), kind (enum), flags (bitset) }) }.
    /// </summary>
    public static (MetaFile File, MetaStruct Root, MetaNames Names) Sample()
    {
        var file = new MetaFile { Container = MetaContainer.Pso };
        var root = new MetaStructInfo { Hash = H("CTestRoot"), Size = 64, Signature = 0x11111111 };
        root.Entries.Add(new MetaMemberInfo { NameHash = MetaMemberInfo.PseudoNameHash, DataType = MetaDataType.StringHash, ParserType = (byte)PsoParserType.String, Subtype = 7 });
        root.Entries.Add(new MetaMemberInfo { NameHash = H("name"), DataType = MetaDataType.StringHash, ParserType = (byte)PsoParserType.String, Subtype = 7, Offset = 0 });
        root.Entries.Add(new MetaMemberInfo { NameHash = H("count"), DataType = MetaDataType.U32, ParserType = (byte)PsoParserType.UInt, Offset = 4 });
        root.Entries.Add(new MetaMemberInfo { NameHash = H("child"), DataType = MetaDataType.Pointer64, ParserType = (byte)PsoParserType.Struct, Subtype = 3, Offset = 8, ReferenceHash = 0, Extra = 0 });
        root.Entries.Add(new MetaMemberInfo { NameHash = H("position"), DataType = MetaDataType.Vec3V, ParserType = (byte)PsoParserType.Vector3, Offset = 16 });
        root.Entries.Add(new MetaMemberInfo { NameHash = H("items"), DataType = MetaDataType.AtArray64, ParserType = (byte)PsoParserType.Array, Offset = 32, ElementIndex = 0, Extra = 0 });
        root.Resolve();

        var kinds = new MetaEnumInfo { Hash = H("eTestKind"), Signature = 0x22222222 };
        kinds.Values.Add((H("KIND_A"), 0));
        kinds.Values.Add((H("KIND_B"), 1));
        var flagNames = new MetaEnumInfo { Hash = H("eTestFlags"), Signature = 0x33333333 };
        for (int i = 0; i < 3; i++)
            flagNames.Values.Add((H($"FLAG_{i}"), i));

        var child = new MetaStructInfo { Hash = H("CTestChild"), Size = 16, Signature = 0x44444444 };
        child.Entries.Add(new MetaMemberInfo { NameHash = H("value"), DataType = MetaDataType.Float, ParserType = (byte)PsoParserType.Float, Offset = 0 });
        child.Entries.Add(new MetaMemberInfo { NameHash = H("kind"), DataType = MetaDataType.Enum32, ParserType = (byte)PsoParserType.Enum, Offset = 4, ReferenceHash = kinds.Hash, Extra = kinds.Hash });
        child.Entries.Add(new MetaMemberInfo { NameHash = MetaMemberInfo.PseudoNameHash, DataType = MetaDataType.Enum32, ParserType = (byte)PsoParserType.Enum, ReferenceHash = flagNames.Hash, Extra = flagNames.Hash });
        child.Entries.Add(new MetaMemberInfo { NameHash = H("flags"), DataType = MetaDataType.Bitset32, ParserType = (byte)PsoParserType.Bitset, Offset = 8, Count = 32, ElementIndex = 2, Extra = 32u << 16 | 2 });
        child.Resolve();

        foreach (var s in new[] { root, child })
        {
            file.Schema.Structs[s.Hash] = s;
            file.Schema.Order.Add(s.Hash);
        }
        foreach (var e in new[] { kinds, flagNames })
        {
            file.Schema.Enums[e.Hash] = e;
            file.Schema.Order.Add(e.Hash);
        }

        var childValue = new MetaStruct(child);
        childValue[child.Members[0]] = 1.5f;
        childValue[child.Members[1]] = new MetaEnumValue(H("KIND_B"), 1);
        childValue[child.Members[2]] = new MetaFlags(0b101, flagNames.Hash, 32);
        var rootValue = new MetaStruct(root);
        rootValue[root.Members.Single(m => m.NameHash == H("name"))] = new MetaHash(GtaHash.Joaat("example"));
        rootValue[root.Members.Single(m => m.NameHash == H("count"))] = 3L;
        rootValue[root.Members.Single(m => m.NameHash == H("child"))] = childValue;
        rootValue[root.Members.Single(m => m.NameHash == H("position"))] = new[] { 1f, 2.5f, -3f };
        rootValue[root.Members.Single(m => m.NameHash == H("items"))] = new List<object?> { new MetaHash(GtaHash.Joaat("first")), new MetaHash(0x12345678) };

        var names = new MetaNames();
        names.AddRange(["CTestRoot", "CTestChild", "name", "count", "child", "position", "items", "value", "kind", "flags",
            "eTestKind", "KIND_A", "KIND_B", "eTestFlags", "FLAG_0", "FLAG_1", "FLAG_2", "example", "first"]);
        return (file, rootValue, names);
    }

    static string ToXml(byte[] bytes, MetaNames names)
    {
        var file = MetaFile.Load(bytes);
        return new MetaXmlWriter(file, names).Write(new MetaReader(file).ReadRoot());
    }

    [Fact]
    public void PsoFilesRoundTripThroughXml()
    {
        var (file, root, names) = Sample();
        var bytes = new MetaWriter(file).Write(root, []);
        var xml = ToXml(bytes, names);
        Assert.Equal("""
            <?xml version="1.0" encoding="UTF-8" standalone="no"?>
            <CTestRoot>
              <name>example</name>
              <count value="3"/>
              <child type="CTestChild">
                <value value="1.50000000"/>
                <kind>KIND_B</kind>
                <flags>FLAG_0 FLAG_2</flags>
              </child>
              <position x="1.00000000" y="2.50000000" z="-3.00000000"/>
              <items>
                <Item>first</Item>
                <Item>0x12345678</Item>
              </items>
            </CTestRoot>

            """.Replace("\r\n", "\n").Replace("\n", "\r\n"), xml);

        // XML back to binary: the same bytes again, and the hash texts become the file's strings.
        var reloaded = MetaFile.Load(bytes);
        var document = new XmlDocument();
        document.LoadXml(xml);
        var reader = new MetaXmlReader(reloaded.Schema);
        var again = new MetaWriter(reloaded).Write(reader.Read(document), reader.Strings);
        Assert.Equal(xml, ToXml(again, names));
        Assert.Contains(("example", false), reader.Strings);

        // The CHKS chunk at the end holds the file size and the checksum of the file with both fields zero.
        var chks = again.AsSpan(again.Length - 20);
        Assert.True(chks[..4].SequenceEqual("CHKS"u8));
        Assert.Equal((uint)again.Length, System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(chks[8..]));
        var zeroed = (byte[])again.Clone();
        zeroed.AsSpan(again.Length - 12, 8).Clear();
        Assert.Equal(MetaWriter.Checksum(zeroed), System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(chks[12..]));
    }

    [Fact]
    public void UnknownNamesAreWrittenAsHashesAndReadBack()
    {
        var (file, root, _) = Sample();
        var bytes = new MetaWriter(file).Write(root, []);
        var xml = ToXml(bytes, new MetaNames());
        Assert.Contains($"<UNK_TYPE_0x{H("CTestRoot"):X8}>", xml);
        Assert.Contains($"<UNK_MEMBER_0x{H("count"):X8} value=\"3\"/>", xml);
        var document = new XmlDocument();
        document.LoadXml(xml);
        var reader = new MetaXmlReader(MetaFile.Load(bytes).Schema);
        Assert.Equal(bytes, new MetaWriter(MetaFile.Load(bytes)).Write(reader.Read(document), reader.Strings));
    }

    [Theory]
    [InlineData(1f, "1.00000000")]
    [InlineData(0.123456789f, "0.12345680")]
    [InlineData(1234.5678f, "1234.56800000")]
    [InlineData(-0.5f, "-0.50000000")]
    [InlineData(1e-9f, "0.00000000")]
    [InlineData(-1e-9f, "0.00000000")]
    [InlineData(150f, "150.00000000")]
    [InlineData(123456789f, "1.234568E8")]
    public void FloatsUseOpenIvsFormat(float value, string expected) => Assert.Equal(expected, MetaXmlWriter.FormatFloat(value));

    [Fact]
    public void FlagOrderFollowsOpenIvsHashTable()
    {
        // Values of the Delphi hash table model, which matched all 15 flag enums OpenIV knows. For ePopGroupFlags
        // (9 identifiers) bit 2 (POPGROUP_SCENARIO) prints before bit 1 (POPGROUP_AMBIENT), as OpenIV does.
        Assert.Equal([1, 0, 2], FlagOrder.For(3));
        Assert.Equal([3, 4, 5, 0, 2, 1, 7, 8, 6], FlagOrder.For(9));
    }

    [Fact]
    public void NamesWithControlCharactersAreIgnored()
    {
        // Learned lists from older versions hold binary bytes read as text; XML writers reject them.
        var names = new MetaNames();
        names.AddRange(["\0\u001e\0", "bad\u0008name", "good_name"]);
        Assert.Null(names.HashValue(GtaHash.Joaat("\0\u001e\0")));
        Assert.Null(names.HashValue(GtaHash.Joaat("bad\u0008name")));
        Assert.Equal("good_name", names.HashValue(GtaHash.Joaat("good_name")));
    }
}
