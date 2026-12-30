using System.Buffers.Binary;
using OpenSix.Core.Archives.Rpf9;

namespace OpenSix.Core.Tests;

public class Rpf9ManifestTests
{
    static string MakeMods() => Directory.CreateTempSubdirectory("opensix-mods-").FullName;

    static string Line(string text) => $"redirect 1122334455667788 {text} 80 {new string('0', 40)} 02 0000000000000000";

    [Theory]
    [InlineData(Rpf9ManifestLayer.Peds, "peds", "10-peds.txt")]
    [InlineData(Rpf9ManifestLayer.Vehicles, "vehicle:meta:c2bus", "20-vehicle~meta~c2bus.txt")]
    [InlineData(Rpf9ManifestLayer.Animations, "anim my_dance", "30-anim+my_dance.txt")]
    [InlineData(Rpf9ManifestLayer.Edits, "edits", "80-edits.txt")]
    public void FileNamesFollowTheOwner(Rpf9ManifestLayer layer, string owner, string expected) =>
        Assert.Equal(expected, Rpf9Manifest.FileName(layer, owner));

    [Fact]
    public void OwnersThatWouldShareAFileGetDifferentOnes()
    {
        string upper = Rpf9Manifest.FileName(Rpf9ManifestLayer.Peds, "Miku"), lower = Rpf9Manifest.FileName(Rpf9ManifestLayer.Peds, "miku");
        Assert.NotEqual(upper, lower);
        Assert.StartsWith("10-miku-h", upper);
        Assert.Equal(Rpf9Manifest.FileName(Rpf9ManifestLayer.Dev, "a/b"), Rpf9Manifest.FileName(Rpf9ManifestLayer.Dev, "a/b"));
        Assert.NotEqual(Rpf9Manifest.FileName(Rpf9ManifestLayer.Dev, "a/b"), Rpf9Manifest.FileName(Rpf9ManifestLayer.Dev, "a?b"));
        Assert.True(Rpf9Manifest.FileName(Rpf9ManifestLayer.Dev, new string('x', 200)).Length < 100);
    }

    [Fact]
    public void FilesReadBackInLoadOrderAndAnEmptyOwnerHasNone()
    {
        string mods = MakeMods();
        Rpf9Manifest.Write(mods, Rpf9ManifestLayer.Edits, "edits", [new Rpf9ManifestSection("edits", [Line("1")])]);
        Rpf9Manifest.Write(mods, Rpf9ManifestLayer.Peds, "peds", [new Rpf9ManifestSection("models", [Line("2")]), new Rpf9ManifestSection("cj", [Line("3")])]);
        File.WriteAllText(Path.Combine(Rpf9Manifest.FolderOf(mods), "90-mine.txt"), Line("4") + "\n");

        var files = Rpf9Manifest.Read(mods);

        Assert.Equal(["peds", "edits", "file:90-mine.txt"], files.Select(f => f.Owner));
        Assert.Equal(["models", "cj"], files[0].Sections.Select(s => s.Group));
        Assert.Equal([Line("2"), Line("3"), Line("1"), Line("4")], Rpf9Manifest.AllLines(mods));
        Assert.StartsWith("# owner peds", File.ReadAllText(files[0].Path));
        Assert.Empty(Directory.EnumerateFiles(Rpf9Manifest.FolderOf(mods), "*.tmp"));

        Rpf9Manifest.Write(mods, Rpf9ManifestLayer.Peds, "peds", []);
        Assert.Null(Rpf9Manifest.Find(mods, "peds"));
    }

    // They tell the plugin where data lies, and can be redirects too (archives read at a second place).
    [Fact]
    public void LinesAfterTheHeadingAreThePluginsAlone()
    {
        string mods = MakeMods();
        Rpf9Manifest.Write(mods, Rpf9ManifestLayer.Peds, "peds", [new Rpf9ManifestSection("models", [Line("2")])]);
        string path = Rpf9Manifest.Find(mods, "peds")!.Path;
        File.AppendAllLines(path, ["# where the data above lies", "archive data.rpf 1000 1", "source pieces/a.bin 10", "data data.rpf 2000 10 pieces/a.bin 0", Line("3")]);

        Assert.Equal([Line("2")], Rpf9Manifest.AllLines(mods));
        Assert.Null(Rpf9Changes.Of(Rpf9Manifest.Read(mods)).In(0x1122334455667788)!.GetValueOrDefault(3).Owner);
        Rpf9Manifest.RefreshData(mods);
        Assert.Equal([Line("2")], Rpf9Manifest.AllLines(mods));
        Assert.DoesNotContain(File.ReadAllLines(path), line => line == Line("3"));
    }

    [Fact]
    public void MergeReplacesOnlyTheOwnersOwnLinesForAnEntry()
    {
        string mods = MakeMods();
        Rpf9Manifest.Write(mods, Rpf9ManifestLayer.Peds, "peds", [new Rpf9ManifestSection("models", [Line("40")])]);
        var first = Rpf9Redirect.Parse(Line("40"));
        Rpf9Manifest.Merge(mods, Rpf9ManifestLayer.Dev, "dev:parts", [first]);
        Rpf9Manifest.Merge(mods, Rpf9ManifestLayer.Dev, "dev:parts", [first with { RowKind = 3 }]);

        Assert.Single(Rpf9Manifest.Find(mods, "dev:parts")!.Lines);
        Assert.Equal([Line("40")], Rpf9Manifest.Find(mods, "peds")!.Lines);
        var conflict = Assert.Single(Rpf9Manifest.Conflicts(mods));
        Assert.Equal(["peds", "dev:parts"], conflict.Owners);
    }

    [Fact]
    public void ReplaceLinesKeepsSectionsAndOrder()
    {
        string mods = MakeMods();
        Rpf9Manifest.Write(mods, Rpf9ManifestLayer.Vehicles, "vehicle:a", [new Rpf9ManifestSection("x", [Line("1"), Line("2")]), new Rpf9ManifestSection("y", [Line("3")])]);
        Rpf9Manifest.Write(mods, Rpf9ManifestLayer.Dev, "dev:parts", [new Rpf9ManifestSection("z", [Line("2"), Line("4")])]);
        Rpf9Manifest.ReplaceLines(mods, new Dictionary<string, Dictionary<string, string>>
        {
            ["vehicle:a"] = new() { [Line("2")] = Line("9") },
            ["dev:parts"] = new() { [Line("4")] = Line("8") },
            ["vehicle:gone"] = new() { [Line("1")] = Line("7") },
        });
        Assert.Equal([Line("2"), Line("8")], Rpf9Manifest.Find(mods, "dev:parts")!.Lines);
        Assert.Equal(2, Rpf9Manifest.Read(mods).Count);
        var file = Rpf9Manifest.Find(mods, "vehicle:a")!;
        Assert.Equal([Line("1"), Line("9")], file.Sections[0].Lines);
        Assert.Equal([Line("3")], file.Sections[1].Lines);
        Assert.Equal(Rpf9ManifestLayer.Vehicles, Rpf9Manifest.LayerOf(file.Path));
    }

    [Fact]
    public void PayloadRangesComeFromResourceFileAndAddLines()
    {
        var resource = new byte[20];
        BinaryPrimitives.WriteUInt64LittleEndian(resource, 0x1234);
        BinaryPrimitives.WriteUInt32LittleEndian(resource.AsSpan(8), 3);
        BinaryPrimitives.WriteUInt32LittleEndian(resource.AsSpan(12), 0x100);
        BinaryPrimitives.WriteUInt32LittleEndian(resource.AsSpan(16), 74);
        string redirect = new Rpf9Redirect(0xAA, 0x40, 0x80, resource, 2, new byte[8]).ToLine();
        Assert.Equal(new Rpf9PayloadRange(0xAA, 0x1000, 48), Rpf9PayloadRange.Of(redirect));

        string moved = Rpf9PayloadRange.WithOffset(redirect, 0x5000);
        Assert.Equal(new Rpf9PayloadRange(0xAA, 0x5000, 48), Rpf9PayloadRange.Of(moved));
        var parsed = Rpf9Redirect.Parse(moved);
        Assert.Equal(0x1234UL, BinaryPrimitives.ReadUInt64LittleEndian(parsed.Record));
        Assert.Equal(74u, BinaryPrimitives.ReadUInt32LittleEndian(parsed.Record.AsSpan(16)));

        // A file record keeps the bits above its 40-bit offset.
        var file = new byte[24];
        BinaryPrimitives.WriteUInt64LittleEndian(file, 0xAB00_0000_0000_0010UL);
        BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(8), 2);
        string fileLine = new Rpf9Redirect(0xBB, 0x40, -1, file, 0, []).ToLine();
        Assert.Equal(new Rpf9PayloadRange(0xBB, 0x100, 32), Rpf9PayloadRange.Of(fileLine));
        var movedFile = Rpf9Redirect.Parse(Rpf9PayloadRange.WithOffset(fileLine, 0x2000)).Record;
        Assert.Equal(0xAB00_0000_0000_0200UL, BinaryPrimitives.ReadUInt64LittleEndian(movedFile));

        string add = new Rpf9Addition(0xCC, 2, new byte[8], [(Rpf9Addition.NameColumn, new byte[8]), (Rpf9Addition.ResourceColumn, resource)]).ToLine();
        Assert.Equal(new Rpf9PayloadRange(0xCC, 0x1000, 48), Rpf9PayloadRange.Of(add));
        Assert.Equal(new Rpf9PayloadRange(0xCC, 0x3000, 48), Rpf9PayloadRange.Of(Rpf9PayloadRange.WithOffset(add, 0x3000)));
        Assert.Null(Rpf9PayloadRange.Of("# pack peds"));
    }
}
