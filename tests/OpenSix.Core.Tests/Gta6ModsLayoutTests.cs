using System.Buffers.Binary;
using System.Text.Json;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6.Port;

namespace OpenSix.Core.Tests;

public class Gta6ModsLayoutTests
{
    const ulong NestedId = 0xA1A1A1A1A1A1A1A1, TopId = 0xB2B2B2B2B2B2B2B2;
    static Rpf9Keys Keys => Rpf9ArchiveTests.Synthetic.Value;
    static readonly JsonSerializerOptions Camel = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    // A mods folder with a packs.rpf copy that holds one archive stored as it is.
    static (string Mods, string Packs, long NestedStart) MakePacks()
    {
        string mods = Directory.CreateTempSubdirectory("opensix-mods-").FullName, packs = Path.Combine(mods, "packs.rpf");
        byte[] inner = Rpf9ArchiveTests.BuildArchive(2, NestedId, new Rpf9ArchiveTests.Payload(new byte[64], 64, 0));
        File.WriteAllBytes(packs, Rpf9ArchiveTests.BuildArchive(6, TopId, new Rpf9ArchiveTests.Payload(inner, inner.Length, 0)));
        var starts = Gta6ModsRewind.NestedStarts(packs, Keys);
        Assert.Equal(0, starts[TopId]);
        return (mods, packs, starts[NestedId]);
    }

    static byte[] Data(int length, int seed)
    {
        var data = new byte[length];
        new Random(seed).NextBytes(data);
        return data;
    }

    // Appends data for an entry of the nested archive and gives the redirect line pointing at it.
    static string AppendFor(string packs, long nestedStart, byte[] data, int recordAt)
    {
        var record = new byte[Rpf9Archive.ResourceRecordSize];
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(8), (uint)(data.Length / 16));
        Rpf9Redirect.Append(packs, data, record, nestedStart);
        return new Rpf9Redirect(NestedId, recordAt, recordAt + 0x40, record, 2, new byte[8]).ToLine();
    }

    static byte[] ReadAt(string packs, long nestedStart, string line)
    {
        var range = Rpf9PayloadRange.Of(line)!;
        using var file = File.OpenRead(packs);
        var data = new byte[range.Length];
        file.Position = nestedStart + range.Offset;
        file.ReadExactly(data);
        return data;
    }

    static void WriteEdit(string mods, string line, long at)
    {
        Directory.CreateDirectory(Path.Combine(mods, Gta6ModsPaths.State));
        File.WriteAllText(Path.Combine(mods, Gta6ModsPaths.Edits), JsonSerializer.Serialize(
            new[] { new Gta6ModsEdit("packs.rpf", [0, 1], "thing.zft", @"opensix\edits\a.bin", null, at, line) }, Camel));
        Gta6ModsEdits.WriteManifest(mods);
    }

    [Fact]
    public void RebuildingOneOwnerMovesTheOthersDataAndTheirLines()
    {
        var (mods, packs, nested) = MakePacks();
        byte[] peds = Data(4096, 1), edit = Data(8192, 2), dev = Data(1024, 3);
        string pedsLine = AppendFor(packs, nested, peds, 0x100);
        string editLine = AppendFor(packs, nested, edit, 0x200);
        string devLine = AppendFor(packs, nested, dev, 0x300);
        long pedsAt = nested + Rpf9PayloadRange.Of(pedsLine)!.Offset;
        Rpf9Manifest.Write(mods, Rpf9ManifestLayer.Peds, "peds", [new Rpf9ManifestSection("models", [pedsLine])]);
        WriteEdit(mods, editLine, nested + Rpf9PayloadRange.Of(editLine)!.Offset);
        Rpf9Manifest.Write(mods, Rpf9ManifestLayer.Dev, "dev:parts", [new Rpf9ManifestSection("dev:parts", [devLine])]);

        using (var rewind = Gta6ModsRewind.Begin(mods, Keys, packs, owner => owner == "peds"))
        {
            Assert.Equal(pedsAt, rewind.Cut);
            Assert.Equal(pedsAt, Rpf9Redirect.DataEnd(packs));
            Assert.Null(Rpf9Manifest.Find(mods, "peds"));
            string rebuilt = AppendFor(packs, nested, Data(6000 / 16 * 16, 4), 0x100);
            Rpf9Manifest.Write(mods, Rpf9ManifestLayer.Peds, "peds", [new Rpf9ManifestSection("models", [rebuilt])]);
            rewind.Finish();
        }

        Assert.Empty(Gta6ModsRewind.Validate(mods, Keys, [packs]));
        string movedEdit = Rpf9Manifest.Find(mods, Gta6ModsEdits.Owner)!.Lines.Single();
        string movedDev = Rpf9Manifest.Find(mods, "dev:parts")!.Lines.Single();
        Assert.NotEqual(editLine, movedEdit);
        Assert.Equal(edit, ReadAt(packs, nested, movedEdit));
        Assert.Equal(dev, ReadAt(packs, nested, movedDev));
        var listed = Gta6ModsEdits.Load(mods).Single();
        Assert.Equal(movedEdit, listed.Line);
        Assert.Equal(nested + Rpf9PayloadRange.Of(movedEdit)!.Offset, listed.At);
        Assert.False(Directory.Exists(Path.Combine(mods, Gta6ModsPaths.Rewind)));
    }

    [Fact]
    public void CuttingAnArchiveBackWithoutTheRewindIsCaught()
    {
        var (mods, packs, nested) = MakePacks();
        string pedsLine = AppendFor(packs, nested, Data(4096, 1), 0x100);
        string editLine = AppendFor(packs, nested, Data(8192, 2), 0x200);
        Rpf9Manifest.Write(mods, Rpf9ManifestLayer.Peds, "peds", [new Rpf9ManifestSection("models", [pedsLine])]);
        Rpf9Manifest.Write(mods, Rpf9ManifestLayer.Edits, "edits", [new Rpf9ManifestSection("edits", [editLine])]);

        // What the old installers did: cut back to where their own data started and append anew.
        Rpf9Redirect.Truncate(packs, nested + Rpf9PayloadRange.Of(pedsLine)!.Offset);
        string rebuilt = AppendFor(packs, nested, Data(20480, 3), 0x100);
        Rpf9Manifest.Write(mods, Rpf9ManifestLayer.Peds, "peds", [new Rpf9ManifestSection("models", [rebuilt])]);

        Assert.Contains(Gta6ModsRewind.Validate(mods, Keys, [packs]), problem => problem.Contains("overlaps", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFailedRebuildThatKeepsTheOldLeavesBothOwnersAsTheyWere(bool interrupted)
    {
        var (mods, packs, nested) = MakePacks();
        byte[] sounds = Data(4096, 1), more = Data(2048, 2), dev = Data(1024, 3);
        string first = AppendFor(packs, nested, sounds, 0x100), devLine = AppendFor(packs, nested, dev, 0x300), second = AppendFor(packs, nested, more, 0x200);
        Rpf9Manifest.Write(mods, Rpf9ManifestLayer.WeaponSounds, "sounds", [new Rpf9ManifestSection("a", [first]), new Rpf9ManifestSection("b", [second])]);
        Rpf9Manifest.Write(mods, Rpf9ManifestLayer.Dev, "dev:parts", [new Rpf9ManifestSection("dev:parts", [devLine])]);

        // Fails after its data and lines were written, or stops there (no Finish, no Dispose).
        var rewind = Gta6ModsRewind.BeginKeepingOld(mods, Keys, packs, "sounds");
        Rpf9Manifest.Write(mods, Rpf9ManifestLayer.WeaponSounds, "sounds", [new Rpf9ManifestSection("a", [AppendFor(packs, nested, Data(40960, 4), 0x100)])]);
        if (interrupted)
            Gta6ModsLayout.Prepare(mods);
        else
            rewind.Dispose();

        var file = Rpf9Manifest.Find(mods, "sounds")!;
        Assert.Equal(["a", "b"], file.Sections.Select(section => section.Group));
        Assert.Equal(Rpf9ManifestLayer.WeaponSounds, Rpf9Manifest.LayerOf(file.Path));
        Assert.Equal([sounds, more], file.Lines.Select(line => ReadAt(packs, nested, line)));
        Assert.Equal(dev, ReadAt(packs, nested, Rpf9Manifest.Find(mods, "dev:parts")!.Lines.Single()));
        Assert.Empty(Gta6ModsRewind.Validate(mods, Keys, [packs]));
        Assert.False(Directory.Exists(Path.Combine(mods, Gta6ModsPaths.Rewind)));
    }

    [Fact]
    public void AFailedFirstInstallThatKeepsTheOldLeavesNothing()
    {
        var (mods, packs, nested) = MakePacks();
        long end = Rpf9Redirect.DataEnd(packs);

        using (Gta6ModsRewind.BeginKeepingOld(mods, Keys, packs, "sounds"))
            Rpf9Manifest.Write(mods, Rpf9ManifestLayer.WeaponSounds, "sounds", [new Rpf9ManifestSection("a", [AppendFor(packs, nested, Data(4096, 4), 0x100)])]);

        Assert.Null(Rpf9Manifest.Find(mods, "sounds"));
        Assert.Equal(end, Rpf9Redirect.DataEnd(packs));
    }

    [Fact]
    public void ARebuildThatKeepsTheOldUntilItFinishesEndsWithTheNew()
    {
        var (mods, packs, nested) = MakePacks();
        byte[] rebuilt = Data(20480, 4), dev = Data(1024, 3);
        string old = AppendFor(packs, nested, Data(4096, 1), 0x100), devLine = AppendFor(packs, nested, dev, 0x300);
        Rpf9Manifest.Write(mods, Rpf9ManifestLayer.WeaponSounds, "sounds", [new Rpf9ManifestSection("a", [old])]);
        Rpf9Manifest.Write(mods, Rpf9ManifestLayer.Dev, "dev:parts", [new Rpf9ManifestSection("dev:parts", [devLine])]);

        using (var rewind = Gta6ModsRewind.BeginKeepingOld(mods, Keys, packs, "sounds"))
        {
            Rpf9Manifest.Write(mods, Rpf9ManifestLayer.WeaponSounds, "sounds", [new Rpf9ManifestSection("a", [AppendFor(packs, nested, rebuilt, 0x100)])]);
            rewind.Finish();
        }

        Assert.Equal(rebuilt, ReadAt(packs, nested, Rpf9Manifest.Find(mods, "sounds")!.Lines.Single()));
        Assert.Equal(dev, ReadAt(packs, nested, Rpf9Manifest.Find(mods, "dev:parts")!.Lines.Single()));
        Assert.Empty(Gta6ModsRewind.Validate(mods, Keys, [packs]));
    }

    [Fact]
    public void AnInterruptedRebuildIsFinishedTheNextTime()
    {
        var (mods, packs, nested) = MakePacks();
        byte[] edit = Data(8192, 2);
        string pedsLine = AppendFor(packs, nested, Data(4096, 1), 0x100);
        string editLine = AppendFor(packs, nested, edit, 0x200);
        Rpf9Manifest.Write(mods, Rpf9ManifestLayer.Peds, "peds", [new Rpf9ManifestSection("models", [pedsLine])]);
        WriteEdit(mods, editLine, nested + Rpf9PayloadRange.Of(editLine)!.Offset);

        // The rebuild starts, appends part of its data and stops (no Finish, no Dispose).
        Gta6ModsRewind.Begin(mods, Keys, packs, owner => owner == "peds");
        AppendFor(packs, nested, Data(12288, 5), 0x100);

        Gta6ModsLayout.Prepare(mods);
        Gta6ModsLayout.Prepare(mods);

        string movedEdit = Rpf9Manifest.Find(mods, Gta6ModsEdits.Owner)!.Lines.Single();
        Assert.Equal(edit, ReadAt(packs, nested, movedEdit));
        Assert.Empty(Gta6ModsRewind.Validate(mods, Keys, [packs]));
        Assert.False(Directory.Exists(Path.Combine(mods, Gta6ModsPaths.Rewind)));
    }

    [Fact]
    public void AnOwnerWithNoDataYetCutsNothing()
    {
        var (mods, packs, nested) = MakePacks();
        string editLine = AppendFor(packs, nested, Data(4096, 2), 0x200);
        Rpf9Manifest.Write(mods, Rpf9ManifestLayer.Edits, "edits", [new Rpf9ManifestSection("edits", [editLine])]);
        long end = Rpf9Redirect.DataEnd(packs);

        using (var rewind = Gta6ModsRewind.Begin(mods, Keys, packs, owner => owner == "peds"))
            Assert.Equal(end, rewind.Cut);

        Assert.Equal(end, Rpf9Redirect.DataEnd(packs));
        Assert.Equal([editLine], Rpf9Manifest.Find(mods, "edits")!.Lines);
    }

    [Fact]
    public void AnOldStyleFolderMovesIntoOpensixAndItsManifestSplitsByOwner()
    {
        string mods = Directory.CreateTempSubdirectory("opensix-mods-").FullName;
        string L(int n) => $"redirect 1122334455667788 {n:X} 80 {new string('0', 40)} 02 0000000000000000";
        Directory.CreateDirectory(Path.Combine(mods, "opensix-addons"));
        File.WriteAllBytes(Path.Combine(mods, "opensix-addons", "cj.o6ped"), [1, 2, 3]);
        File.WriteAllText(Path.Combine(mods, "opensix-addons.json"),
            """{ "version": 1, "regionStart": 4096, "packs": [ { "name": "cj", "donor": "ex_dtchdt_m_00", "file": "opensix-addons\\cj.o6ped" } ] }""");
        Directory.CreateDirectory(Path.Combine(mods, "opensix-edits"));
        File.WriteAllBytes(Path.Combine(mods, "opensix-edits", "a.bin"), [9]);
        File.WriteAllText(Path.Combine(mods, "opensix-edits.json"), JsonSerializer.Serialize(
            new[] { new Gta6ModsEdit("data.rpf", [1, 2], "bat.zft", @"opensix-edits\a.bin", null, 8192, L(99)) }, Camel));
        File.WriteAllText(Path.Combine(mods, "opensix-vehicles.txt"), "# new model, donor model\nopensix_akane akane\n");
        File.WriteAllText(Path.Combine(mods, "opensix-vehicles-ownlook.txt"), "research\n");
        File.WriteAllText(Path.Combine(mods, "opensix-redirects.txt.bak-20261210"), "old\n");
        File.WriteAllLines(Path.Combine(mods, "opensix-redirects.txt"),
        [
            "# OpenSix: archive entries the larp plugin redirects or adds at run time.", L(1),
            "# pack models", L(2), "# pack cj", L(3),
            "# pack vehicle:text", L(4), L(99),
            "# pack anim dance", L(5), "# pack asset-addons", L(6), "# pack mystery", L(7),
        ]);

        var log = Gta6ModsLayout.Prepare(mods);

        Assert.NotEmpty(log);
        Assert.Empty(Directory.EnumerateFileSystemEntries(mods, "opensix-*"));
        Assert.True(File.Exists(Path.Combine(mods, Gta6ModsPaths.Packs, "cj.o6ped")));
        Assert.True(File.Exists(Path.Combine(mods, Gta6ModsPaths.VehicleNames)));
        Assert.True(File.Exists(Path.Combine(mods, Gta6ModsPaths.Dev, "vehicles-ownlook.txt")));
        Assert.Equal(Path.Combine(Gta6ModsPaths.Packs, "cj.o6ped"), Gta6AddonInstaller.Load(mods).Packs.Single().File);
        Assert.Equal(Path.Combine(Gta6ModsPaths.EditData, "a.bin"), Gta6ModsEdits.Load(mods).Single().Data);

        var owners = Rpf9Manifest.Read(mods).ToDictionary(f => f.Owner, f => f.Lines.ToList());
        Assert.Equal([L(2), L(3)], owners["peds"]);
        Assert.Equal([L(4)], owners["vehicle:text"]);
        Assert.Equal([L(5)], owners["anim dance"]);
        Assert.Equal([L(6)], owners["asset-addons"]);
        Assert.Equal([L(1), L(7)], owners["dev:legacy"]);
        Assert.Equal([L(99)], owners[Gta6ModsEdits.Owner]);
        Assert.Equal(["models", "cj"], Rpf9Manifest.Find(mods, "peds")!.Sections.Select(s => s.Group));
        Assert.Equal("# pack asset-addons", File.ReadAllLines(Rpf9Manifest.Find(mods, "asset-addons")!.Path)[2]);
        Assert.Equal(2, Directory.EnumerateFiles(Path.Combine(mods, Gta6ModsPaths.Backups, "redirects")).Count());

        // Run again: nothing left to do.
        Assert.Empty(Gta6ModsLayout.Prepare(mods));
    }

    [Fact]
    public void TheMenuCatalogsAndTextureBackupsLeaveTheModsFolderRoot()
    {
        string mods = Directory.CreateTempSubdirectory("opensix-mods-").FullName;
        File.WriteAllText(Path.Combine(mods, "opensix-animation-addons.json"), """{"animations":[]}""");
        File.WriteAllText(Path.Combine(mods, "opensix-asset-addons.json"), """{"props":[]}""");
        string shard = Path.Combine(mods, @"data\ttdb\peds");
        Directory.CreateDirectory(shard);
        File.WriteAllBytes(Path.Combine(shard, "ttdb_peds_0_3.ttpf"), [1]);
        File.WriteAllBytes(Path.Combine(shard, "ttdb_peds_0_3.ttpf.opensix-before-addons"), [2]);
        File.WriteAllText(Path.Combine(shard, "ttdb_peds_0_3.ttpf.opensix-addons"), "100 16");

        Gta6ModsLayout.Prepare(mods);

        Assert.Equal(["data", "opensix"], Directory.GetFileSystemEntries(mods).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal(["ttdb_peds_0_3.ttpf"], Directory.GetFiles(shard).Select(Path.GetFileName));
        Assert.Equal("""{"animations":[]}""", File.ReadAllText(Path.Combine(mods, Gta6ModsPaths.AnimationCatalog)));
        Assert.True(File.Exists(Path.Combine(mods, Gta6ModsPaths.AssetCatalog)));
        string relative = @"data\ttdb\peds\ttdb_peds_0_3.ttpf";
        Assert.Equal([2], File.ReadAllBytes(Gta6ModsPaths.TextureBackup(mods, relative, ".opensix-before-addons")));
        // Nothing needs to know any more how far the textures moved the rest.
        Assert.False(File.Exists(Gta6ModsPaths.TextureBackup(mods, relative, ".opensix-addons")));
        Assert.Empty(Gta6ModsLayout.Prepare(mods));
    }
}
