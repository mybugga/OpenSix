using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using OpenSix.Core.Archives.Rpf8;
using OpenSix.Core.Formats.Rdr2;
using OpenSix.Core.Hashing;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

public sealed class YldbFileTests
{
    [Fact]
    public void ReadsChainedLabelsAndTextPointersInBothSegments()
    {
        var table = YldbFile.Load(Rsc8Resource.Load(CreateLanguageResource(cycle: false)));
        Assert.Equal(new (uint, string)[] { (0xAABB, "Resume"), (0xCCDD, "Reprendre") }, table.Entries);
        string line = Environment.NewLine;
        Assert.Equal($"0x0000AABB = Resume{line}{line}MENU_RESUME = Reprendre{line}{line}",
            table.ToText(hash => hash == 0xCCDD ? "MENU_RESUME" : null));
        Assert.Equal($"MENU2 = Reprendre{line}{line}MENU10 = Resume{line}{line}",
            table.ToText(hash => hash == 0xCCDD ? "MENU2" : "MENU10"));
    }

    [Fact]
    public void RejectsACyclicBucketChain()
    {
        var resource = Rsc8Resource.Load(CreateLanguageResource(cycle: true));
        Assert.Throws<InvalidDataException>(() => YldbFile.Load(resource));
    }

    [Fact]
    public void SavesAnUnencryptedVersion5ResourceThatReadsBack()
    {
        var table = new YldbFile([(0x0F79D7E3, "~z~Micah ti ha sentito."), (0x00ABBA47, "~z~Micah..."),
            (GtaHash.JoaatUtf16("CWBV1_ACT_1"), " Leading and trailing  "), (0x12345678, ""), (0xF2D61E9C, "Ünïcødé ✓")]);
        byte[] file = table.Save();

        Assert.Equal(Rsc8Resource.Magic, BinaryPrimitives.ReadUInt32LittleEndian(file));
        // Version 5, DEFLATE (stored compressor 0), no signature, key tag 0 for no encryption, version nibbles in the sizes.
        Assert.Equal(5u, BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(4)));
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(8)) & 0xF);
        Assert.Equal(5u, BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(12)));

        var resource = Rsc8Resource.Load(file);
        Assert.Equal(5, resource.Version);
        Assert.Equal(0, resource.PhysicalSize);
        Assert.True(table.Entries.ToHashSet().SetEquals(YldbFile.Load(resource).Entries));

        var root = resource.Virtual.Span;
        Assert.Equal(11, BinaryPrimitives.ReadUInt16LittleEndian(root[0x18..]));
        Assert.Equal(5, BinaryPrimitives.ReadUInt16LittleEndian(root[0x20..]));
        Assert.Equal(1, root[0x27]);
        int pageMap = (int)(BinaryPrimitives.ReadUInt64LittleEndian(root[0x08..]) - Rsc8Resource.VirtualBase);
        Assert.Equal(1, root[pageMap + 8]);
    }

    [Fact]
    public void LaysOutLabelsAsStockTablesDo()
    {
        // Labels go in from the last entry, so the first entry is inserted last and heads its bucket chain.
        // Blocks are ordered by size after the root: slot array, the larger texts, then fields, nodes and page map.
        // All three hashes share slot 1.
        var table = new YldbFile([(23, "second"), (12, "first"), (1, new string('x', 40))]);
        var resource = Rsc8Resource.Load(table.Save());
        var segment = resource.Virtual.ToArray();
        long Pointer(int at) => (long)(BinaryPrimitives.ReadUInt64LittleEndian(segment.AsSpan(at)) - Rsc8Resource.VirtualBase);

        Assert.Equal(0x1C0, resource.VirtualSize);
        Assert.Equal(0x180, Pointer(0x08)); // page map after the 0x20-byte fields and nodes
        Assert.Equal(0x30, Pointer(0x10)); // 11 slots straight after the root
        Assert.Equal(0x160, Pointer(0x30 + 8)); // the last inserted node heads the chain
        Assert.Equal(23u, BinaryPrimitives.ReadUInt32LittleEndian(segment.AsSpan(0x160)));
        Assert.Equal(0x140, Pointer(0x168));
        Assert.Equal(0x1B0, Pointer(0x140 + 0x10)); // 16-byte texts come last
        Assert.Equal(7, BinaryPrimitives.ReadInt32LittleEndian(segment.AsSpan(0x140 + 0x18)));
        Assert.Equal(0x120, Pointer(0x170));
        Assert.Equal(12u, BinaryPrimitives.ReadUInt32LittleEndian(segment.AsSpan(0x120)));
        Assert.Equal(0xE0, Pointer(0x130));
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(segment.AsSpan(0xE0)));
        Assert.Equal(0UL, BinaryPrimitives.ReadUInt64LittleEndian(segment.AsSpan(0xF0)));
        Assert.Equal(0x90, Pointer((int)Pointer(0xE8) + 0x10)); // the 41-byte text follows the slot array
    }

    [Fact]
    public void GrowsTheMapAndKeepsOutgrownSlotArrays()
    {
        var entries = Enumerable.Range(0, 11).Select(index => ((uint)(index * 7919 + 1), $"Text {index}")).ToArray();
        var ten = Rsc8Resource.Load(new YldbFile(entries[..10]).Save());
        var eleven = Rsc8Resource.Load(new YldbFile(entries).Save());

        Assert.Equal(11, BinaryPrimitives.ReadUInt16LittleEndian(ten.Virtual.Span[0x18..]));
        Assert.Equal(29, BinaryPrimitives.ReadUInt16LittleEndian(eleven.Virtual.Span[0x18..]));
        // One more label adds its field, text and node and a 29-slot array, and the outgrown 11-slot array stays.
        Assert.Equal(ten.VirtualSize + 0x20 + 0x10 + 0x20 + 0xF0, eleven.VirtualSize);
        Assert.True(entries.ToHashSet().SetEquals(YldbFile.Load(eleven).Entries));
    }

    [Fact]
    public void SplitsLargeTablesIntoALargeAndASmallPage()
    {
        var entries = Enumerable.Range(0, 600).Select(index => ((uint)index, new string((char)('a' + index % 26), 60 + index % 7))).ToArray();
        var resource = Rsc8Resource.Load(new YldbFile(entries).Save());
        Assert.True(resource.VirtualSize > 0x10000);
        Assert.Equal(0x10000, resource.VirtualSize & ~0xFFFF);
        var span = resource.Virtual.Span;
        int pageMap = (int)(BinaryPrimitives.ReadUInt64LittleEndian(span[0x08..]) - Rsc8Resource.VirtualBase);
        Assert.Equal(2, span[pageMap + 8]);
        Assert.True(entries.ToHashSet().SetEquals(YldbFile.Load(resource).Entries));
    }

    [Fact]
    public void StoresSlotAndLabelCountsAs32BitValues()
    {
        // A stock update table has more labels than a 16-bit slot count could index.
        var entries = Enumerable.Range(0, 52_021).Select(index => ((uint)index, "x")).ToArray();
        var resource = Rsc8Resource.Load(new YldbFile(entries).Save());
        Assert.Equal(65_537u, BinaryPrimitives.ReadUInt32LittleEndian(resource.Virtual.Span[0x18..]));
        Assert.Equal(52_021u, BinaryPrimitives.ReadUInt32LittleEndian(resource.Virtual.Span[0x20..]));
        Assert.Equal(entries.Length, YldbFile.Load(resource).Entries.Count);
    }

    [Fact]
    public void ExportsOpenFormatsTextSortedNaturallyByLabel()
    {
        uint menu2 = GtaHash.JoaatUtf16("MENU2"), menu10 = GtaHash.JoaatUtf16("MENU10");
        var table = new YldbFile([(menu10, "Ten"), (0xAABB, " spaced = text "), (menu2, "Two")]);
        string document = table.ToOpenFormats(hash => hash == menu2 ? "MENU2" : hash == menu10 ? "MENU10" : hash == 0xAABB ? "WRONG" : null);
        Assert.Equal("Version 5 40\r\n{\r\n\t0x0000AABB =  spaced = text \r\n\tMENU2 = Two\r\n\tMENU10 = Ten\r\n}\r\n", document);
        Assert.True(table.Entries.ToHashSet().SetEquals(YldbFile.FromOpenFormats(document).Entries));
    }

    [Fact]
    public void ImportsOpenFormatsTextWithNamesHashesAndAnyLineEnds()
    {
        string document = "\uFEFFversion 5 40\n{\r\tCWBV1_ACT_1 = Hello\r\n  0x0000aabb =\tTabbed\n\n\tEMPTY =\n}\n\n";
        var table = YldbFile.FromOpenFormats(document);
        Assert.Equal(new (uint, string)[] { (GtaHash.JoaatUtf16("cwbv1_act_1"), "Hello"), (0xAABB, "Tabbed"), (GtaHash.JoaatUtf16("EMPTY"), "") },
            table.Entries);
    }

    [Theory]
    [InlineData("Version 2 30\r\n{\r\n}\r\n")]
    [InlineData("Version 5 40\r\nLABEL = text\r\n")]
    [InlineData("Version 5 40\r\n{\r\n\tLABEL = text\r\n")]
    [InlineData("Version 5 40\r\n{\r\n\tLABEL text\r\n}\r\n")]
    [InlineData("Version 5 40\r\n{\r\n\tLABEL = a\r\n\tlabel = b\r\n}\r\n")]
    [InlineData("Version 5 40\r\n{\r\n\t0xZZ = a\r\n}\r\n")]
    [InlineData("Version 5 40\r\n{\r\n\t = a\r\n}\r\n")]
    [InlineData("Version 5 40\r\n{\r\n}\r\nextra\r\n")]
    public void RejectsMalformedOpenFormatsText(string document) =>
        Assert.Throws<InvalidDataException>(() => YldbFile.FromOpenFormats(document));

    [Fact]
    public void RefusesTextOpenFormatsCannotRepresent()
    {
        Assert.Throws<InvalidDataException>(() => new YldbFile([(1, "two\nlines")]).ToOpenFormats());
        Assert.Throws<InvalidDataException>(() => new YldbFile([(1, "a\0b")]));
        Assert.Throws<InvalidDataException>(() => new YldbFile([(1, "a"), (1, "b")]));
    }

    [Fact]
    public void ReadsTheTextViewBack()
    {
        var table = new YldbFile([(GtaHash.JoaatUtf16("MENU_RESUME"), "Reprendre"), (0xAABB, "  Resume ")]);
        string text = table.ToText(hash => YldbFile.SafeName(hash, hash == 0xAABB ? "NOT_IT" : "MENU_RESUME"));
        Assert.StartsWith("0x0000AABB =   Resume \r\n\r\nMENU_RESUME = Reprendre", text.ReplaceLineEndings("\r\n"));
        Assert.True(table.Entries.ToHashSet().SetEquals(YldbFile.FromText(text).Entries));
        Assert.Throws<InvalidDataException>(() => YldbFile.FromText("MENU = a\r\nmenu = b"));
    }

    [Fact]
    public void NamesMustHashBackToTheirLabel()
    {
        uint hash = GtaHash.JoaatUtf16("MENU_RESUME");
        Assert.Equal("MENU_RESUME", YldbFile.SafeName(hash, "MENU_RESUME"));
        Assert.Null(YldbFile.SafeName(hash + 1, "MENU_RESUME"));
        Assert.Null(YldbFile.SafeName(GtaHash.JoaatUtf16("0x1"), "0x1"));
        Assert.Null(YldbFile.SafeName(GtaHash.JoaatUtf16("A=B"), "A=B"));
    }

    /// <summary>Round-trips stock language tables through openFormats text when RDR2 and its archive keys are installed.</summary>
    [Rdr2GameFact]
    public void StockTablesRoundTripThroughOpenFormatsText()
    {
        var keys = Rpf8Keys.Load(Rdr2KeysFile);
        string oodle = Path.Combine(Rdr2Folder, "oo2core_5_win64.dll");
        using var archive = Rpf8Archive.Open(Path.Combine(Rdr2Folder, "data_0.rpf"), keys, oodle);
        using var nested = archive.Entries.Where(entry => entry.IsArchive).Select(archive.OpenNested)
            .First(candidate => candidate.Entries.Any(entry => entry.Path.EndsWith(".yldb", StringComparison.OrdinalIgnoreCase)));
        int checkedFiles = 0, identical = 0;
        foreach (var entry in nested.Entries.Where(entry => entry.Path.EndsWith(".yldb", StringComparison.OrdinalIgnoreCase)).Take(150))
        {
            var stock = Rsc8Resource.Load(nested.Extract(entry), keys, oodle);
            var table = YldbFile.Load(stock);
            var imported = YldbFile.FromOpenFormats(table.ToOpenFormats());
            var rebuilt = Rsc8Resource.Load(imported.Save(checkedFiles % 25 == 0 ? oodle : null), null, oodle);
            Assert.True(table.Entries.ToHashSet().SetEquals(YldbFile.Load(rebuilt).Entries), entry.Path);
            Assert.Equal(stock.VirtualSize, rebuilt.VirtualSize);
            Assert.Equal(BinaryPrimitives.ReadUInt16LittleEndian(stock.Virtual.Span[0x18..]), BinaryPrimitives.ReadUInt16LittleEndian(rebuilt.Virtual.Span[0x18..]));
            if (stock.Virtual.Span.SequenceEqual(rebuilt.Virtual.Span))
                identical++;
            checkedFiles++;
        }
        Assert.True(checkedFiles > 0);
        Assert.True(identical > 0, "Small stock tables written in label order should be rebuilt byte for byte.");
    }

    static string Rdr2Folder => Environment.GetEnvironmentVariable("OPENSIX_RDR2") ?? "";

    static string Rdr2KeysFile => Environment.GetEnvironmentVariable("OPENSIX_RDR2_KEYS") ?? Rpf8Keys.DefaultFile;

    sealed class Rdr2GameFactAttribute : FactAttribute
    {
        public Rdr2GameFactAttribute()
        {
            if (!File.Exists(Path.Combine(Rdr2Folder, "data_0.rpf")) || !File.Exists(Rdr2KeysFile))
                Skip = "Red Dead Redemption 2 and its archive keys are not installed.";
        }
    }

    static byte[] CreateLanguageResource(bool cycle)
    {
        const int virtualSize = 0xC0;
        const int physicalSize = 0x10;
        const ulong virtualBase = Rsc8Resource.VirtualBase;
        var payload = new byte[virtualSize + physicalSize];
        WritePointer(0x10, virtualBase + 0x30);
        WriteWord(0x18, 2);
        WriteWord(0x20, 2);
        WritePointer(0x38, virtualBase + 0x40);

        WriteWord(0x40, 0xAABB);
        WritePointer(0x48, virtualBase + 0x70);
        WritePointer(0x50, cycle ? virtualBase + 0x40 : virtualBase + 0x58);
        WriteWord(0x58, 0xCCDD);
        WritePointer(0x60, virtualBase + 0x90);
        WritePointer(0x80, virtualBase + 0xB0);
        WriteWord(0x88, 7);
        WritePointer(0xA0, 0x60000000);
        WriteWord(0xA8, 10);
        Encoding.UTF8.GetBytes("Resume\0", payload.AsSpan(0xB0));
        Encoding.UTF8.GetBytes("Reprendre\0", payload.AsSpan(virtualSize));

        using var file = new MemoryStream();
        using var header = new BinaryWriter(file, Encoding.UTF8, leaveOpen: true);
        header.Write(Rsc8Resource.Magic);
        header.Write(5U);
        header.Write((uint)virtualSize);
        header.Write((uint)physicalSize | 5U);
        using (var deflate = new DeflateStream(file, CompressionMode.Compress, leaveOpen: true))
            deflate.Write(payload);
        return file.ToArray();

        void WriteWord(int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(at), value);
        void WritePointer(int at, ulong value) => BinaryPrimitives.WriteUInt64LittleEndian(payload.AsSpan(at), value);
    }
}
