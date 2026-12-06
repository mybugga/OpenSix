using System.Buffers.Binary;
using System.IO;
using System.Text;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

public class GtaIvGxtTests
{
    [Fact]
    public void LoadsMultipleTablesWithSharedStringsAndExportsResolvedAndHashedLabels()
    {
        byte[] main = TableBytes((0u, 0x12345678u), (0u, 0xAB0DEFABu), (28u, 9u));
        main = [.. main, .. Chunk("TDAT", Encoding.Unicode.GetBytes("Café & music!\0\0"))];
        byte[] missions = [.. "MISSIONS"u8, .. TableBytes((0u, 0x102u)), .. Chunk("TDAT", Encoding.Unicode.GetBytes("Find the station 🎵\0"))];
        byte[] directory = [.. "MAIN\0\0\0\0"u8, .. Word(36), .. "MISSIONS"u8, .. Word((uint)(36 + main.Length))];
        byte[] bytes = [4, 0, 16, 0, .. Chunk("TABL", directory), .. main, .. missions];

        var file = GxtFile.Load(bytes);
        Assert.False(file.IsSingleTable);
        Assert.Equal(["MAIN", "MISSIONS"], file.Tables.Select(table => table.Name));
        Assert.Equal(["Café & music!", "Café & music!", ""], file.Tables[0].Entries.Select(entry => entry.Text));
        Assert.Equal("Find the station 🎵", Assert.Single(file.Tables[1].Entries).Text);
        using var export = new StringWriter();
        file.WriteText(export, new Dictionary<uint, string> { [0x12345678] = "MUSIC" });
        string text = export.ToString();
        Assert.Contains("Version 4", text, StringComparison.Ordinal);
        Assert.Contains("\tMUSIC = Café & music!", text, StringComparison.Ordinal);
        Assert.Contains("\t0xAB0DEFAB = Café & music!", text, StringComparison.Ordinal);
        Assert.Contains("\t0x00000102 = Find the station 🎵", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadsSingleTableWindowsAnsiAndRussianGlyphData()
    {
        byte[] narrow = [4, 0, 8, 0, .. TableBytes((0u, 1u)), .. Chunk("TDAT", [0x43, 0x61, 0x66, 0xE9, 0x20, 0x80, 0])];
        var western = GxtFile.Load(narrow);
        Assert.True(western.IsSingleTable);
        Assert.Equal("Café €", Assert.Single(Assert.Single(western.Tables).Entries).Text);

        byte[] narrowRussian = [4, 0, 8, 0, .. TableBytes((0u, 1u)), .. Chunk("TDAT", [0x8E, 0xCD, 0x82, 0])];
        var russian = GxtFile.Load(narrowRussian, decodeRussian: true);
        Assert.Equal("Ая«", Assert.Single(Assert.Single(russian.Tables).Entries).Text);

        byte[] wideRussian = [4, 0, 16, 0, .. TableBytes((0u, 1u)),
            .. Chunk("TDAT", Encoding.Unicode.GetBytes("\u008e\u00cd\u00ce\u8041\u0082\0"))];
        var wide = GxtFile.Load(wideRussian, decodeRussian: true);
        Assert.Equal("Ая-A«", Assert.Single(Assert.Single(wide.Tables).Entries).Text);
    }

    [Fact]
    public void RejectsStringsThatEscapeTheirTextBlockAndBadRecordOffsets()
    {
        byte[] unterminated = [4, 0, 16, 0, .. TableBytes((0u, 1u)), .. Chunk("TDAT", [0x41, 0]), 0, 0];
        byte[] misaligned = [4, 0, 16, 0, .. TableBytes((1u, 1u)), .. Chunk("TDAT", [0x41, 0, 0, 0])];
        byte[] offsetBeforeFirstTable = [4, 0, 16, 0, .. Chunk("TABL", [.. "MAIN\0\0\0\0"u8, .. Word(16)])];
        Assert.Throws<InvalidDataException>(() => GxtFile.Load(unterminated));
        Assert.Throws<InvalidDataException>(() => GxtFile.Load(misaligned));
        Assert.Throws<InvalidDataException>(() => GxtFile.Load(offsetBeforeFirstTable));
    }

    [Fact]
    public void ImportsAndExportsVersionFourOpenFormatsTables()
    {
        using var source = new StringReader("""
            Version 4
            CharSize 16
            NeedDecode False
            SingleFileTable False
            MISSIONS
            {
                LIFT = Take the elevator 🎵
            }
            MAIN
            {
                0xABCDEF00 =  Café = croissant
                0x00000002 =
            }
            """);
        byte[] gxt = GxtFile.FromOxt(source).Save();
        var decoded = GxtFile.Load(gxt);

        Assert.Equal(["MAIN", "MISSIONS"], decoded.Tables.Select(table => table.Name));
        Assert.Equal(new GxtEntry(2, ""), decoded.Tables[0].Entries[0]);
        Assert.Equal(new GxtEntry(0xABCDEF00, " Café = croissant"), decoded.Tables[0].Entries[1]);
        Assert.Equal(new GxtEntry(GtaHash.Joaat("LIFT"), "Take the elevator 🎵"), Assert.Single(decoded.Tables[1].Entries));

        using var exported = new StringWriter();
        decoded.WriteText(exported, new Dictionary<uint, string> { [GtaHash.Joaat("LIFT")] = "LIFT" });
        using var roundTrip = new StringReader(exported.ToString());
        Assert.Equal(gxt, GxtFile.FromOxt(roundTrip).Save());
    }

    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    public void WritesRussianGxtGlyphs(int bits)
    {
        using var source = new StringReader($"Version 4\nCharSize {bits}\nNeedDecode True\nSingleFileTable True\nMAIN\n{{\n0x1 = Ая-A«\n}}\n");
        byte[] gxt = GxtFile.FromOxt(source).Save();
        var decoded = GxtFile.Load(gxt, decodeRussian: true);
        Assert.True(decoded.IsSingleTable);
        Assert.Equal("Ая-A«", Assert.Single(Assert.Single(decoded.Tables).Entries).Text);
        if (bits == 16)
            Assert.Equal([0x8E, 0, 0xCD, 0, 0xCE, 0, 0x41, 0x80, 0x82, 0, 0, 0], gxt[^12..]);
    }

    [Fact]
    public void RejectsDuplicateHashesAndUnrepresentableAnsiText()
    {
        const string header = "Version 4\nCharSize 8\nNeedDecode False\nSingleFileTable True\nMAIN\n{\n";
        using var duplicate = new StringReader(header + $"LIFT = one\n0x{GtaHash.Joaat("LIFT"):X8} = two\n}}\n");
        Assert.Throws<InvalidDataException>(() => GxtFile.FromOxt(duplicate));
        using var ansi = new StringReader(header + "LIFT = 🎵\n}\n");
        Assert.Throws<InvalidDataException>(() => GxtFile.FromOxt(ansi).Save());
        using var russian = new StringReader("Version 4\nCharSize 16\nNeedDecode True\nSingleFileTable True\nMAIN\n{\nLIFT = À\n}\n");
        Assert.Throws<InvalidDataException>(() => GxtFile.FromOxt(russian).Save());
    }

    static byte[] TableBytes(params (uint Offset, uint Hash)[] rows) =>
        Chunk("TKEY", rows.SelectMany(row => Word(row.Offset).Concat(Word(row.Hash))).ToArray());

    static byte[] Chunk(string magic, byte[] data) => [.. Encoding.ASCII.GetBytes(magic), .. Word((uint)data.Length), .. data];

    static byte[] Word(uint value)
    {
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        return bytes;
    }
}
