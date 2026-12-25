using System.Text;
using System.Text.Json.Nodes;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Port;

namespace OpenSix.Core.Tests;

/// <summary>The undo pieces mod packages are uninstalled with: replacements under an owner, animations, texture blocks.</summary>
public class Gta6PackageUndoTests : IDisposable
{
    const ulong TopId = 0xC3C3C3C3C3C3C3C3, NestedId = 0xD4D4D4D4D4D4D4D4;
    const string PackageOwner = "package:test";
    static Rpf9Keys Keys => Rpf9ArchiveTests.Synthetic.Value;

    readonly string mods = Directory.CreateTempSubdirectory("opensix-mods-").FullName;

    public void Dispose() => Directory.Delete(mods, recursive: true);

    static byte[] Data(int length, int seed)
    {
        var data = new byte[length];
        new Random(seed).NextBytes(data);
        return data;
    }

    /// <summary>An archive of two named files stored as they are (each replaceable by its record alone).</summary>
    internal static byte[] TwoFiles(ulong id = TopId)
    {
        byte[] a = Encoding.ASCII.GetBytes("<?xml version=\"1.0\"?><a />"), b = Encoding.ASCII.GetBytes("<?xml version=\"1.0\"?><b />");
        return Rpf9ArchiveTests.BuildArchive(6, id, new Rpf9ArchiveTests.Payload(a, a.Length, Path: "data/a.xml"),
            new Rpf9ArchiveTests.Payload(b, b.Length, Path: "data/b.xml"));
    }

    static byte[] ReadAt(string archive, string line, int length)
    {
        var range = Rpf9PayloadRange.Of(line)!;
        using var file = File.OpenRead(archive);
        var data = new byte[length];
        file.Position = range.Offset;
        file.ReadExactly(data);
        return data;
    }

    [Fact]
    public void APackagesReplacementsLiveBesideTheUsersAndGoWithTheirOwner()
    {
        string archive = Path.Combine(mods, "data.rpf");
        File.WriteAllBytes(archive, TwoFiles());
        long stock = Rpf9Redirect.DataEnd(archive);
        byte[] userData = Data(100, 2);

        var first = Gta6ModsEdits.Replace(mods, archive, [0], Data(200, 1), Keys, owner: PackageOwner, layer: Rpf9ManifestLayer.Packages).Edit;
        var user = Gta6ModsEdits.Replace(mods, archive, [0], userData, Keys).Edit;
        Gta6ModsEdits.Replace(mods, archive, [1], Data(300, 3), Keys, owner: PackageOwner, layer: Rpf9ManifestLayer.Packages);

        Assert.Equal(3, Gta6ModsEdits.Load(mods).Count);
        Assert.Equal(user.Data, Gta6ModsEdits.Find(mods, archive, [0])!.Data);
        Assert.Equal(first.Data, Gta6ModsEdits.Find(mods, archive, [0], PackageOwner)!.Data);
        Assert.StartsWith("50-", Path.GetFileName(Rpf9Manifest.Find(mods, PackageOwner)!.Path), StringComparison.Ordinal);
        Assert.Equal(2, Rpf9Manifest.Find(mods, PackageOwner)!.Lines.Count());
        Assert.Equal([user.Line], Rpf9Manifest.Find(mods, Gta6ModsEdits.Owner)!.Lines);
        Assert.Equal([PackageOwner, Gta6ModsEdits.Owner], Rpf9Manifest.Conflicts(mods).Single().Owners);
        // The user's rows are written as before packages: no owner or layer.
        var rows = JsonNode.Parse(File.ReadAllText(Path.Combine(mods, Gta6ModsPaths.Edits)))!.AsArray().OfType<JsonObject>().ToList();
        Assert.False(rows.Single(row => (string?)row["data"] == user.Data).ContainsKey("owner"));
        Assert.Equal(PackageOwner, (string?)rows.First(row => row.ContainsKey("owner"))!["owner"]);

        // Taking the package's edits back cuts its data out and moves the user's (appended after it) back in its place.
        Gta6ModsEdits.RemoveOwner(mods, PackageOwner, Keys);

        Assert.Null(Rpf9Manifest.Find(mods, PackageOwner));
        var left = Assert.Single(Gta6ModsEdits.Load(mods));
        Assert.Equal(user.Data, left.Data);
        Assert.Equal(userData, ReadAt(archive, left.Line, userData.Length));
        Assert.Equal([left.Line], Rpf9Manifest.Find(mods, Gta6ModsEdits.Owner)!.Lines);
        Assert.Empty(Gta6ModsRewind.Validate(mods, Keys, [archive]));
        Assert.Equal(((stock + 0xFFF) & ~0xFFFL) + 112, Rpf9Redirect.DataEnd(archive));
        Assert.Single(Directory.GetFiles(Path.Combine(mods, Gta6ModsPaths.EditData)));

        Gta6ModsEdits.Remove(mods, left);
        Assert.Empty(Rpf9Manifest.Read(mods));
        Assert.Empty(Directory.GetFiles(Path.Combine(mods, Gta6ModsPaths.EditData)));
    }

    string MakeAnim() => MakeAnim(Path.Combine(mods, "anim.rpf"));

    /// <summary>Writes an anim.rpf with one clip archive stored in it, and gives that archive's path.</summary>
    internal static string MakeAnim(string anim)
    {
        byte[] nested = Rpf9ArchiveTests.BuildArchive(2, NestedId, new Rpf9ArchiveTests.Payload(new byte[64], 64, 0));
        File.WriteAllBytes(anim, Rpf9ArchiveTests.BuildArchive(6, TopId, new Rpf9ArchiveTests.Payload(nested, nested.Length, 0)));
        using var archive = Rpf9Archive.Open(anim, Keys);
        return archive.Entries.Single().Path;
    }

    [Fact]
    public void AnInstalledAnimationComesOutAgain()
    {
        string nested = MakeAnim(), anim = Path.Combine(mods, "anim.rpf");
        long stock = Rpf9Redirect.DataEnd(anim);
        const ulong flags = 0x0000010000000200;
        byte[] dances = Data(0x300, 1), walks = Data(0x300, 2);
        Gta6AnimationImporter.Install(mods, Keys, "my_dances", dances, flags, [("spin", "Spin")], nested);
        Gta6AnimationImporter.Install(mods, Keys, "my_walks", walks, flags, [("strut", "Strut")], nested);
        string walksLine = Rpf9Manifest.Find(mods, "anim my_walks")!.Lines.Single();

        Gta6AnimationImporter.Uninstall(mods, Keys, "my_dances");

        Assert.Null(Rpf9Manifest.Find(mods, "anim my_dances"));
        Assert.NotEqual(walksLine, Rpf9Manifest.Find(mods, "anim my_walks")!.Lines.Single());
        Assert.Empty(Gta6ModsRewind.Validate(mods, Keys, [anim]));
        var catalog = JsonNode.Parse(File.ReadAllText(Path.Combine(mods, Gta6ModsPaths.AnimationCatalog)))!["animations"]!.AsArray();
        Assert.Equal(["my_walks"], catalog.Select(clip => (string?)clip!["dictionary"]));

        Gta6AnimationImporter.Uninstall(mods, Keys, "my_walks");

        Assert.Empty(Rpf9Manifest.Read(mods));
        Assert.Equal(stock, Rpf9Redirect.DataEnd(anim));
        Assert.Empty(JsonNode.Parse(File.ReadAllText(Path.Combine(mods, Gta6ModsPaths.AnimationCatalog)))!["animations"]!.AsArray());
    }

    [Fact]
    public void OtherAnimationsStayInTheListAsTheyAreWritten()
    {
        string nested = MakeAnim(), path = Path.Combine(mods, Gta6ModsPaths.AnimationCatalog);
        const string label = "Tom's \"Rock & Roll\" + <more> é";
        const ulong flags = 0x0000010000000200;
        Gta6AnimationImporter.Install(mods, Keys, "others", Data(0x300, 1), flags, [("spin", label), ("turn", "Turn")], nested);
        string before = File.ReadAllText(path);
        Assert.Contains("""Tom's \"Rock & Roll\" + <more> é""", before);

        Gta6AnimationImporter.Install(mods, Keys, "mine", Data(0x300, 2), flags, [("strut", "Strut & stop")], nested);
        string[] lines = File.ReadAllLines(path);
        // (Its last entry's end has a comma now.)
        Assert.Equal(File.ReadAllLines(path).Length, before.Split('\n').Length + 5);
        Assert.All(before.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Contains(':')), line => Assert.Contains(line, lines));

        Gta6AnimationImporter.Uninstall(mods, Keys, "mine");
        Assert.Equal(before, File.ReadAllText(path));
    }

    [Fact]
    public void ClothesAreListedByTheirLabelsAsTheyAre()
    {
        Gta6ClothingInstall.SaveCatalog(mods, [new Gta6PackGarment("part", "Shirt", "top", "male", "donor", null, [new("a__shirt_a", "Tom's Shirt & Tie", "colour", null)])]);
        string text = File.ReadAllText(Path.Combine(mods, Gta6ModsPaths.ClothingCatalog));
        Assert.Contains("\"label\": \"Tom's Shirt & Tie\"", text);
    }

    [Gta6GameFact]
    public void ATexturesStoredBlocksPutItBack()
    {
        string pack = Path.Combine(mods, "platform.ttpf");
        File.Copy(Path.Combine(Gta6GameFactAttribute.Folder, "data", "ttdb", "ui", "platform.ttpf"), pack);
        byte[] before = File.ReadAllBytes(pack);
        var texture = ReplaceableTexture(pack);
        var (offset, length) = Gta6TexturePack.Open(pack).StoredRange(texture.Hash);
        byte[] saved = before.AsSpan((int)offset, (int)length).ToArray();
        var written = new List<(long Offset, long Length)>();

        var pixels = Enumerable.Repeat(new byte[] { 40, 160, 220, 255 }, texture.Width * texture.Height).SelectMany(p => p).ToArray();
        Gta6TexturePack.ReplaceTexture(pack, texture.Hash, pixels, texture.Width, texture.Height, written: written);

        Assert.NotEqual(before, File.ReadAllBytes(pack));
        Assert.All(written, write => Assert.True(write.Offset >= offset && write.Offset + write.Length <= offset + length));
        using (var file = new FileStream(pack, FileMode.Open, FileAccess.Write))
        {
            file.Position = offset;
            file.Write(saved);
        }
        Assert.Equal(before, File.ReadAllBytes(pack));
    }

    /// <summary>The first single 2D BC1 or BC7 texture of a texture database.</summary>
    internal static Gta6PackedTexture ReplaceableTexture(string pack) =>
        Gta6TexturePack.Open(pack).Textures.First(t => t.DxgiFormat is 71 or 72 or 98 or 99 && t.Dimension == 1 && t.Depth == 1 && !t.IsArray && t.Width >= 16);
}

/// <summary>A test that reads the GTA VI game files (never writes them); skipped without them or OpenSix's GTA VI keys.</summary>
sealed class Gta6GameFactAttribute : FactAttribute
{
    public static string Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    public Gta6GameFactAttribute()
    {
        if (!File.Exists(Path.Combine(Folder, "packs.rpf")) || !File.Exists(Rpf9Keys.DefaultFile))
            Skip = "The GTA VI Xbox Series files or OpenSix's GTA VI keys are not available.";
    }
}
