using System.Globalization;
using System.IO.Compression;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Packages;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Mods;

namespace OpenSix.Core.Tests;

/// <summary>Mods read from their packages, with no copies of the game's archives (<see cref="Rpf9Overlay"/>).</summary>
[Collection(nameof(Gta6PackageInstaller.RunningRunner))]
public class Gta6DirectPackageTests : IDisposable
{
    static Rpf9Keys Keys => Rpf9ArchiveTests.Synthetic.Value;
    static readonly string EntryA = $"0x{Rpf9Names.Hash("data/a.xml"):X16}", EntryB = $"0x{Rpf9Names.Hash("data/b.xml"):X16}";
    const string OtherId = "6b29fc40-ca47-1067-b31d-00dd010662da";

    readonly string root = Directory.CreateTempSubdirectory("opensix-direct-test-").FullName;
    string Game => Path.Combine(root, "game");
    string Mods => Path.Combine(Game, "mods");
    string Archive => Path.Combine(Mods, "data.rpf");

    public Gta6DirectPackageTests()
    {
        Gta6PackageInstaller.RunningRunner = () => null;
        Directory.CreateDirectory(Game);
        File.WriteAllBytes(Path.Combine(Game, "data.rpf"), Gta6PackageUndoTests.TwoFiles());
    }

    public void Dispose()
    {
        Gta6PackageInstaller.RunningRunner = ModsFolder.FindRunningRunner;
        Directory.Delete(root, recursive: true);
    }

    static byte[] Data(int length, int seed)
    {
        var data = new byte[length];
        new Random(seed).NextBytes(data);
        return data;
    }

    void Install(string name, string? id, params (string Entry, byte[] Data)[] files)
    {
        var manifest = Gta6ModPackageTests.Manifest([.. files.Select((f, i) => new Gta6PackageReplaceItem("data.rpf", f.Entry, $"content/{i}.xml"))]);
        manifest.Name = name;
        if (id != null)
            manifest.Id = id;
        var map = new Dictionary<string, string>();
        for (int i = 0; i < files.Length; i++)
        {
            string file = map[$"content/{i}.xml"] = Path.Combine(root, $"{name}-{i}.xml");
            File.WriteAllBytes(file, files[i].Data);
        }
        string path = Path.Combine(root, name + Gta6ModPackage.Extension);
        Gta6ModPackageWriter.Write(path, manifest, map);
        using var package = Gta6ModPackage.Open(path);
        Gta6PackageInstaller.Install(package, Game, Mods, Keys);
    }

    // What the plugin gives the game for a manifest file's "data" lines, read from the files they name.
    List<(long Place, byte[] Data, string File)> PluginData()
    {
        var found = new List<(long, byte[], string)>();
        foreach (string line in Rpf9Manifest.Read(Mods).SelectMany(file => File.ReadAllLines(file.Path)))
        {
            string[] fields = line.Split(' ');
            if (fields[0] == "source")
                Assert.Equal(new FileInfo(Path.Combine(Mods, "opensix", fields[1])).Length, Hex(fields[2]));
            if (fields[0] != "data")
                continue;
            Assert.Equal("data.rpf", fields[1]);
            using var file = File.OpenRead(Path.Combine(Mods, "opensix", fields[4]));
            var data = new byte[Hex(fields[3])];
            file.Position = Hex(fields[5]);
            file.ReadExactly(data);
            found.Add((Hex(fields[2]), data, fields[4]));
        }
        return found;

        static long Hex(string text) => long.Parse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
    }

    byte[] ReadBack(string line)
    {
        var range = Rpf9PayloadRange.Of(line)!;
        using var archive = Rpf9Overlay.OpenRead(Archive);
        var data = new byte[range.Length];
        archive.Position = range.Offset;
        archive.ReadExactly(data);
        return data;
    }

    [Fact]
    public void APackageIsReadFromItsFileAndNoArchiveIsCopied()
    {
        byte[] a = Data(5000, 1), b = Data(300, 2), stock = File.ReadAllBytes(Path.Combine(Game, "data.rpf"));

        Install("direct", null, (EntryA, a), (EntryB, b));

        Assert.False(File.Exists(Archive));
        var installed = Assert.Single(Gta6PackageInstaller.List(Mods));
        var pieces = PluginData();
        Assert.Equal(2, pieces.Count);
        Assert.All(pieces, piece => Assert.Equal($"packages/{installed.Id}.o6mod", piece.File));
        Assert.Empty(Directory.GetFiles(Path.Combine(Mods, Rpf9Overlay.PieceFolder)));
        Assert.Contains(pieces, piece => piece.Data.AsSpan(0, a.Length).SequenceEqual(a));
        Assert.Contains(pieces, piece => piece.Data.AsSpan(0, b.Length).SequenceEqual(b));
        Assert.Empty(Gta6ModsRewind.Validate(Mods, Keys, [Archive]));
        Assert.Equal(stock, File.ReadAllBytes(Path.Combine(Game, "data.rpf")));
        using (var package = Gta6ModPackage.Open(Path.Combine(Mods, installed.File)))
            Assert.Equal(a, package.Read("content/0.xml"));

        Gta6PackageInstaller.Uninstall("direct", Game, Mods, Keys);

        Assert.Empty(PluginData());
        Assert.Empty(Rpf9Manifest.Read(Mods));
        Assert.Equal(stock.Length, Rpf9Overlay.LengthOf(Archive));
        Assert.False(File.Exists(Path.Combine(Mods, installed.File)));
    }

    [Fact]
    public void APackageTakesOnlyItsOwnDataIn()
    {
        byte[] mine = Data(700, 3);
        var edit = Gta6ModsEdits.Replace(Mods, Gta6ModsArchive.Ready(Game, Mods, "data.rpf", Keys), [1], mine, Keys);

        Install("direct", null, (EntryA, Data(5000, 1)), (EntryB, Data(300, 2)));

        var pieces = PluginData();
        Assert.Equal(3, pieces.Count);
        var own = Assert.Single(pieces, piece => piece.File.StartsWith("pieces/", StringComparison.Ordinal));
        Assert.Equal(mine, own.Data[..mine.Length]);
        Assert.Equal(mine, ReadBack(edit.Line)[..mine.Length]);

        Gta6PackageInstaller.Uninstall("direct", Game, Mods, Keys);

        Assert.Equal(own.Place, Assert.Single(PluginData()).Place);
        Assert.Equal(mine, ReadBack(edit.Line)[..mine.Length]);
    }

    [Fact]
    public void TheArchiveReadsAsALegacyCopyWould()
    {
        Install("direct", null, (EntryA, Data(5000, 1)), (EntryB, Data(300, 2)));
        string direct = Path.Combine(root, "direct.bin");
        using (var input = Rpf9Overlay.OpenRead(Archive))
        using (var output = File.Create(direct))
            input.CopyTo(output, 777);
        var lines = Rpf9Manifest.AllLines(Mods).ToList();
        Directory.Delete(Mods, recursive: true);
        Directory.CreateDirectory(Mods);
        File.Copy(Path.Combine(Game, "data.rpf"), Archive);

        Install("direct", null, (EntryA, Data(5000, 1)), (EntryB, Data(300, 2)));

        Assert.False(Rpf9Overlay.IsDirect(Archive));
        Assert.Equal(File.ReadAllBytes(Archive), File.ReadAllBytes(direct));
        Assert.Equal(lines, Rpf9Manifest.AllLines(Mods));
    }

    [Fact]
    public void OnePackageGoesAndTheOthersDataStays()
    {
        byte[] shared = Data(9000, 3), own = Data(400, 4);
        Install("first", null, (EntryA, shared));
        Install("second", OtherId, (EntryA, shared), (EntryB, own));
        Assert.Equal(3, PluginData().Count);

        Gta6PackageInstaller.Uninstall("first", Game, Mods, Keys);

        var left = PluginData();
        Assert.Equal(2, left.Count);
        Assert.All(left, piece => Assert.True(File.Exists(Path.Combine(Mods, "opensix", piece.File))));
        Assert.Contains(left, piece => piece.Data.AsSpan(0, shared.Length).SequenceEqual(shared));
        Assert.Contains(left, piece => piece.Data.AsSpan(0, own.Length).SequenceEqual(own));
        Assert.Contains(Rpf9Manifest.AllLines(Mods), line => ReadBack(line).AsSpan(0, own.Length).SequenceEqual(own));
        Assert.Empty(Gta6ModsRewind.Validate(Mods, Keys, [Archive]));
    }

    // Each list written for nothing took as long as reading all of them: two minutes at the end of an install beside 600 lists.
    [Fact]
    public void OnlyListsWhoseDataMovedAreWrittenAgain()
    {
        Install("first", null, (EntryA, Data(5000, 1)));
        string path = Assert.Single(Rpf9Manifest.Read(Mods)).Path;
        var written = DateTime.UtcNow.AddDays(-1);
        File.SetLastWriteTimeUtc(path, written);

        Install("second", OtherId, (EntryB, Data(300, 2)));

        Assert.Equal(written, File.GetLastWriteTimeUtc(path));
        Assert.Equal(2, PluginData().Count);
        Assert.All(PluginData(), piece => Assert.StartsWith("packages/", piece.File));
    }

    [Fact]
    public void FreedPlacesAreUsedAgain()
    {
        for (int i = 0; i < 6; i++)
        {
            Install("first", null, (EntryA, Data(20000, 10 + i)));
            Install("second", OtherId, (EntryB, Data(20000, 20 + i)));
        }

        Assert.Equal(2, PluginData().Count);
        Assert.InRange(Rpf9Overlay.LengthOf(Archive), 0, new FileInfo(Path.Combine(Game, "data.rpf")).Length + 0x1000 + 3 * 0x5000);
    }

    [Fact]
    public void AFailedInstallLeavesNothing()
    {
        Assert.ThrowsAny<Exception>(() => Install("bad", null, (EntryA, Data(100, 1)), ("0x0123456789ABCDEF", Data(100, 2))));

        Assert.Empty(PluginData());
        Assert.Empty(Gta6PackageInstaller.List(Mods));
        Assert.Empty(Directory.GetFiles(Path.Combine(Mods, Rpf9Overlay.PieceFolder)));
    }

    // From the copy in the mods folder, which its data is moved into again.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APackageIsInstalledAgainFromItsOwnCopy(bool openElsewhere)
    {
        byte[] a = Data(5000, 1);
        Install("direct", null, (EntryA, a));
        string stored = Path.Combine(Mods, Assert.Single(Gta6PackageInstaller.List(Mods)).File);

        using (var package = Gta6ModPackage.Open(stored))
        using (openElsewhere ? Gta6ModPackage.Open(stored) : null)
        {
            Gta6PackageInstaller.Install(package, Game, Mods, Keys);
            Assert.Equal(a, package.Read("content/0.xml"));
        }

        var piece = Assert.Single(PluginData());
        Assert.Equal(a, piece.Data[..a.Length]);
        Assert.StartsWith(openElsewhere ? "pieces/" : "packages/", piece.File);
        Assert.Equal(stored, Assert.Single(Directory.GetFiles(Path.GetDirectoryName(stored)!)));
        Assert.True(Assert.Single(Gta6PackageInstaller.List(Mods)).Complete);
        Assert.Empty(Gta6ModsRewind.Validate(Mods, Keys, [Archive]));
    }

    [Fact]
    public void APackageThatCantBeInstalledAgainStaysListed()
    {
        Install("direct", null, (EntryA, Data(5000, 1)));
        string stored = Path.Combine(Mods, Assert.Single(Gta6PackageInstaller.List(Mods)).File);
        using var package = Gta6ModPackage.Open(stored);

        Assert.Throws<OperationCanceledException>(() => Gta6PackageInstaller.Install(package, Game, Mods, Keys, cancellation: new CancellationToken(true)));

        var left = Assert.Single(Gta6PackageInstaller.List(Mods));
        Assert.False(left.Complete);
        Assert.Empty(left.Records);
        Assert.Empty(PluginData());
        Gta6PackageInstaller.Install(package, Game, Mods, Keys);
        Assert.True(Assert.Single(Gta6PackageInstaller.List(Mods)).Complete);
        Assert.Single(PluginData());
        Gta6PackageInstaller.Uninstall("direct", Game, Mods, Keys);
        Assert.False(File.Exists(stored));
    }

    [Fact]
    public void ARebuildThatStopsKeepsTheOldData()
    {
        const string owner = "particle test";
        string archive = Gta6ModsArchive.Ready(Game, Mods, "data.rpf", Keys);
        var edit = Gta6ModsEdits.Replace(Mods, archive, [0], Data(200, 1), Keys, owner: owner, layer: Rpf9ManifestLayer.AssetAddons);
        byte[] before = ReadBack(edit.Line);

        using (Gta6ModsRewind.BeginKeepingOld(Mods, Keys, archive, owner))
        {
            Assert.Null(Rpf9Manifest.Find(Mods, owner));
            Rpf9Redirect.Append(archive, Data(500, 2), new byte[Rpf9Archive.RecordSize], 0);
        }

        Assert.Equal(edit.Line, Assert.Single(Rpf9Manifest.Find(Mods, owner)!.Lines));
        Assert.Equal(before, ReadBack(edit.Line));
        Assert.Single(PluginData());
    }

    // Taken out at once, also when that stops: while the package's lines went, and with all of them gone but nothing let go of.
    [Theory]
    [InlineData(null)]
    [InlineData("a line")]
    [InlineData("the end")]
    public void ManyDictionariesGoAtOnceAndTheOthersDataStays(string? stoppedAt)
    {
        string nested = Gta6PackageUndoTests.MakeAnim(Path.Combine(Game, "anim.rpf")), anim = Path.Combine(Mods, "anim.rpf");
        string pieces = Path.Combine(Mods, Rpf9Overlay.PieceFolder), journal = Path.Combine(Mods, Gta6ModsPaths.Rewind, "journal.json");
        void InstallMoves(string name, int count, int seed) => Gta6AnimationImporter.Install(Mods, Keys, [.. Enumerable.Range(0, count).Select(i =>
            new Gta6AnimationAddon($"{name}_{i}", Data(0x300, seed + i), 0x0000010000000200, [($"clip{i}", $"{name} {i}")], nested))]);
        Dictionary<string, string> Read(string name)
        {
            using var archive = Rpf9Overlay.OpenRead(anim);
            var starts = Gta6ModsRewind.NestedStarts(anim, Keys);
            return Rpf9Manifest.Read(Mods).Where(file => file.Owner.StartsWith($"anim {name}_", StringComparison.Ordinal)).ToDictionary(file => file.Owner, file =>
            {
                var range = Rpf9PayloadRange.Of(file.Lines.Single())!;
                var data = new byte[range.Length];
                archive.Position = starts[range.ArchiveId] + range.Offset;
                archive.ReadExactly(data);
                return Convert.ToHexString(data);
            });
        }
        Assert.Equal(anim, Gta6ModsArchive.Ready(Game, Mods, "anim.rpf", Keys));
        InstallMoves("jumps", 40, 1000);
        InstallMoves("kicks", 30, 2000);
        var kicks = Read("kicks");
        Assert.Equal(30, kicks.Values.Distinct().Count());
        Assert.Equal(70, Directory.GetFiles(pieces).Length);
        void Uninstall() => Gta6AnimationImporter.Uninstall(Mods, Keys, [.. Enumerable.Range(0, 40).Select(i => $"jumps_{i}")]);

        if (stoppedAt == "a line")
        {
            // One of the files that have to be changed can't be.
            using (File.Open(Rpf9Manifest.Find(Mods, "anim jumps_20")!.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
                Assert.ThrowsAny<Exception>(Uninstall);
            Assert.InRange(Read("jumps").Count, 1, 39);
        }
        else if (stoppedAt == "the end")
            Gta6ModsRewind.Begin(Mods, Keys, anim, owner => owner.StartsWith("anim jumps_", StringComparison.Ordinal));
        Assert.Equal(stoppedAt != null, File.Exists(journal));
        if (stoppedAt == null)
            Uninstall();
        else
            Gta6ModsLayout.Prepare(Mods);

        Assert.False(File.Exists(journal));
        Assert.False(File.Exists(anim));
        Assert.Empty(Read("jumps"));
        Assert.Equal(kicks, Read("kicks"));
        Assert.Equal(30, Directory.GetFiles(pieces).Length);
        Assert.Empty(Gta6ModsRewind.Validate(Mods, Keys, [anim]));
        Uninstall();
        Assert.Equal(kicks, Read("kicks"));
    }

    [Fact]
    public void ACopyThatIsWantedTakesTheDataOver()
    {
        byte[] a = Data(5000, 1);
        Install("direct", null, (EntryA, a));
        string line = Assert.Single(Rpf9Manifest.AllLines(Mods));

        string copy = new ModsFolder(Game).CopyToMods("data.rpf");

        Assert.True(File.Exists(copy));
        Assert.Empty(PluginData());
        Assert.Equal(line, Assert.Single(Rpf9Manifest.AllLines(Mods)));
        Assert.Equal(a, ReadBack(line).AsSpan(0, a.Length).ToArray());
        Assert.Empty(Gta6ModsRewind.Validate(Mods, Keys, [Archive]));
        Gta6PackageInstaller.Uninstall("direct", Game, Mods, Keys);
        Assert.Empty(Rpf9Manifest.Read(Mods));
    }

    [Theory]
    [InlineData(null, "and none is installed for this game. Install it first.")]
    [InlineData("0.4.0", "yours is 0.4.0. Update it first.")]
    [InlineData("0.8.0", "yours is 0.8.0. Update it first.")]
    public void ALoaderThatCantReadThemChangesNothing(string? version, string problem)
    {
        Gta6TestLoader.Put(Mods, Path.Combine(root, "runner"), version);

        var error = Assert.ThrowsAny<Exception>(() => Install("mod", null, (EntryA, Data(100, 1))));

        Assert.IsType<Gta6LoaderException>(error is Gta6PackageException ? error.InnerException : error);
        Assert.Contains(problem, error.Message);
        Assert.False(File.Exists(Archive));
        Assert.False(Rpf9Overlay.Exists(Archive));
        Assert.Empty(Gta6PackageInstaller.List(Mods));
    }

    [Fact]
    public void AnOldLoaderStillReadsALegacyCopy()
    {
        Gta6TestLoader.Put(Mods, Path.Combine(root, "runner"), "0.8.0");
        File.Copy(Path.Combine(Game, "data.rpf"), Archive);
        byte[] a = Data(100, 1);

        Install("mod", null, (EntryA, a));

        Assert.Empty(PluginData());
        Assert.Equal(a, ReadBack(Assert.Single(Rpf9Manifest.AllLines(Mods))).AsSpan(0, a.Length).ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AfterAGameUpdatePackagesComeOutAndGoInInAnyOrder(bool othersFirst)
    {
        byte[] a = Data(5000, 1), b = Data(300, 2);
        Install("first", null, (EntryA, a));
        Install("second", OtherId, (EntryB, b));
        using (var file = File.OpenWrite(Path.Combine(Game, "data.rpf")))
            file.SetLength(file.Length + 4096);
        Assert.Contains("a game update?", Assert.Single(Rpf9Overlay.Problems(Archive)));
        Assert.Equal(["first", "second"], Gta6GameUpdate.ModsOut(Game, Mods, Keys).Names);
        Assert.Equal(Gta6PackageInstaller.List(Mods).Select(package => package.Id).Order(), Gta6GameUpdate.ModsOut(Game, Mods, Keys).Packages.Order());

        if (othersFirst)
        {
            var log = Gta6PackageInstaller.Uninstall("second", Game, Mods, Keys);
            Assert.StartsWith("data.rpf: the game has another version of it now (an update?). Out of the game until they are installed again: first, second.", log[0], StringComparison.Ordinal);
            Assert.Empty(Rpf9Manifest.Read(Mods));
            Assert.Equal(["first"], Gta6GameUpdate.ModsOut(Game, Mods, Keys).Names);
        }
        Install("first", null, (EntryA, a));

        Assert.Equal(a, ReadBack(Assert.Single(Rpf9Manifest.AllLines(Mods))).AsSpan(0, a.Length).ToArray());
        Assert.Empty(Gta6ModsRewind.Validate(Mods, Keys, [Archive]));
        Assert.Equal(othersFirst ? [] : ["second"], Gta6GameUpdate.ModsOut(Game, Mods, Keys).Names);
        Assert.Equal(othersFirst ? 0 : 1, Gta6GameUpdate.ModsOut(Game, Mods, Keys).Packages.Count);
        if (!othersFirst)
            Gta6PackageInstaller.Uninstall("second", Game, Mods, Keys);
        Install("second", OtherId, (EntryB, b));
        Assert.Equal([a, b], Rpf9Manifest.AllLines(Mods).Select(line => ReadBack(line)).Zip([a, b], (data, own) => data.AsSpan(0, own.Length).ToArray()));
        Assert.Empty(Gta6GameUpdate.ModsOut(Game, Mods, Keys).Names);
        foreach (string name in new[] { "first", "second" })
            Gta6PackageInstaller.Uninstall(name, Game, Mods, Keys);
        Assert.Empty(Rpf9Manifest.Read(Mods));
        Assert.Empty(PluginData());
    }

    // Somebody deletes a Legacy copy that packages were installed in.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PackagesInADeletedCopyComeOutAndGoInAgain(bool othersFirst)
    {
        byte[] a = Data(5000, 1), b = Data(300, 2);
        Directory.CreateDirectory(Mods);
        File.Copy(Path.Combine(Game, "data.rpf"), Archive);
        Install("first", null, (EntryA, a));
        Install("second", OtherId, (EntryB, b));
        Assert.Empty(PluginData());
        Assert.Empty(Gta6GameUpdate.ModsOut(Game, Mods, Keys).Names);

        File.Delete(Archive);

        Assert.Equal(["first", "second"], Gta6GameUpdate.ModsOut(Game, Mods, Keys).Names);
        Assert.Equal(2, Gta6GameUpdate.ModsOut(Game, Mods, Keys).Packages.Count);
        if (othersFirst)
            Gta6PackageInstaller.Uninstall("second", Game, Mods, Keys);
        Install("first", null, (EntryA, a));
        Assert.Equal(a, ReadBack(Assert.Single(Rpf9Manifest.AllLines(Mods))).AsSpan(0, a.Length).ToArray());
        Assert.Equal(othersFirst ? [] : ["second"], Gta6GameUpdate.ModsOut(Game, Mods, Keys).Names);
        Install("second", OtherId, (EntryB, b));
        Assert.Equal([a, b], Rpf9Manifest.AllLines(Mods).Select(line => ReadBack(line)).Zip([a, b], (data, own) => data.AsSpan(0, own.Length).ToArray()));
        Assert.Empty(Gta6GameUpdate.ModsOut(Game, Mods, Keys).Names);
        Assert.Empty(Gta6ModsRewind.Validate(Mods, Keys, [Archive]));
        foreach (string name in new[] { "first", "second" })
            Gta6PackageInstaller.Uninstall(name, Game, Mods, Keys);
        Assert.Empty(Rpf9Manifest.Read(Mods));
        Assert.Empty(PluginData());
        Assert.False(File.Exists(Archive));
    }

    [Fact]
    public void DataInAPackageIsStoredAsItIs()
    {
        Install("direct", null, (EntryA, new byte[50000]));

        using var zip = ZipFile.OpenRead(Path.Combine(Mods, Assert.Single(Gta6PackageInstaller.List(Mods)).File));
        var entry = Assert.Single(zip.Entries, e => e.FullName.StartsWith(Rpf9Overlay.PackageFolder, StringComparison.Ordinal));
        Assert.Equal(entry.Length, entry.CompressedLength);
    }
}
