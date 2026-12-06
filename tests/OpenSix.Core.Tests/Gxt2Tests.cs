using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Tests;

public class Gxt2Tests
{
    [Fact]
    public void WritesBothHeadersAndSortedAbsoluteOffsets()
    {
        var table = new Gxt2File();
        table.Entries.Add((0x80000000, "x"));
        table.Entries.Add((1, "é"));
        var expected = Convert.FromHexString("3254584702000000010000002000000000000080230000003254584725000000C3A9007800");

        byte[] bytes = table.Save();

        Assert.Equal(expected, bytes);
        Assert.Equal(new[] { (1u, "é"), (0x80000000u, "x") }, Gxt2File.Load(bytes).Entries);
    }

    [Fact]
    public void ConvertsNamedAndNumericLabelsWithoutLosingValueWhitespace()
    {
        const string source = "\uFEFFVersion 2 30\n{\n"
            + "\tHELLO =  leading = trailing  \n"
            + "\tÉ_BACK\\A = déjà vu\n"
            + "\t0xFFFFFFFF =\n}\n";

        var table = Gxt2File.FromOxt(source);
        byte[] bytes = table.Save();
        string exported = Gxt2File.Load(bytes).ToOxt();

        Assert.Equal("Version 2 30\r\n{\r\n\t0x302028D8 = déjà vu\r\n"
            + "\t0xC8FD181B =  leading = trailing  \r\n\t0xFFFFFFFF = \r\n}\r\n", exported);
        Assert.Equal(bytes, Gxt2File.FromOxt(exported).Save());
    }

    [Theory]
    [InlineData("Version 2 29\n{\n}\n")]
    [InlineData("Version 2 30\n0x01 = missing braces")]
    [InlineData("Version 2 30\n{\n0x01 = missing closing brace")]
    [InlineData("Version 2 30\n{\n0xzz = invalid label\n}")]
    [InlineData("Version 2 30\n{\nHELLO = first\n0xC8FD181B = duplicate\n}")]
    [InlineData("Version 2 30\n{\n}\ntrailing content")]
    public void RejectsInvalidOxt(string source) =>
        Assert.Throws<InvalidDataException>(() => Gxt2File.FromOxt(source));

    [Fact]
    public void RejectsLossyMultilineOxtExport()
    {
        var table = new Gxt2File();
        table.Entries.Add((1, "first\nsecond"));

        Assert.Throws<InvalidDataException>(() => table.ToOxt());
        Assert.Equal(table.Entries, Gxt2File.Load(table.Save()).Entries);
    }

    [Fact]
    public void RawTextUsesKnownLabelsAndPreservesMultilineValues()
    {
        var table = new Gxt2File();
        table.Entries.Add((0x12345678, "  first\r\nsecond "));
        table.Entries.Add((0x89ABCDEF, "é"));

        Assert.Equal("Known =   first\r\nsecond \r\n\r\n0x89ABCDEF = é\r\n\r\n",
            table.ToRawText(hash => hash == 0x12345678 ? "Known" : null));
        Assert.Equal("", new Gxt2File().ToRawText());
    }

    [Fact]
    public void RawTextSortsByLabelLikeOpenIvAndReadsBack()
    {
        var table = new Gxt2File();
        uint named = Gxt2File.FromRawText("APAIR_AAAA = x").Entries[0].Hash;
        table.Entries.Add((named, "named"));
        table.Entries.Add((0x7C05F323, "291"));
        table.Entries.Add((0x01F6B853, " ~z~text "));

        string text = table.ToRawText(hash => hash == named ? "APAIR_AAAA" : null, sortByLabel: true);
        // Unnamed hashes sort before names, and each entry is followed by a blank line.
        Assert.Equal("0x01F6B853 =  ~z~text \r\n\r\n0x7C05F323 = 291\r\n\r\nAPAIR_AAAA = named\r\n\r\n", text);
        Assert.Equal(table.Entries.ToHashSet(), Gxt2File.FromRawText(text).Entries.ToHashSet());
        Assert.Throws<InvalidDataException>(() => Gxt2File.FromRawText("0x1 = a\r\n0x00000001 = b"));
        Assert.Throws<InvalidDataException>(() => Gxt2File.FromRawText("no separator"));
    }
}
