using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Port;

namespace OpenSix.Core.Tests;

/// <summary>The ped texture databases as they were before mods, in the backups folder: made again when someone deleted them, never from a changed file.</summary>
public sealed class Gta6TextureBackupTests : IDisposable
{
    const int Page = 4096, Fillers = 57;

    readonly string folder = Directory.CreateTempSubdirectory("opensix-ttdb-").FullName;

    string Game => Path.Combine(folder, "game");
    string Mods => Path.Combine(Game, "mods");
    static IEnumerable<string> Databases => Gta6TextureBackups.All.Select(Gta6TextureBackups.Database);
    string Original(string database) => Path.Combine(Mods, Gta6ModsPaths.TextureBackup(database, Gta6AddonParts.BeforeAddonsSuffix));

    // Every database, and its copy with something in it written over in place, which nothing notes: that has to stay.
    readonly Dictionary<string, byte[]> before = [];

    public Gta6TextureBackupTests()
    {
        Directory.CreateDirectory(Mods);
        File.WriteAllBytes(Path.Combine(Game, "packs.rpf"), Gta6PackageUndoTests.TwoFiles());
        File.Copy(Path.Combine(Game, "packs.rpf"), Path.Combine(Mods, "packs.rpf"));
        foreach (string database in Databases)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(Game, database))!);
            File.WriteAllBytes(Path.Combine(Game, database), MadeUp(before.Count));
            byte[] painted = MadeUp(before.Count);
            painted.AsSpan(Painted, 100).Fill(0xAB);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(Mods, database))!);
            File.WriteAllBytes(Path.Combine(Mods, database), painted);
            before[database] = painted;
        }
        Gta6ModsLayout.Prepare(Mods);
    }

    public void Dispose() => Directory.Delete(folder, recursive: true);

    const int Painted = 512 + 5 * Page + 40;

    // A database whose block table has no room left: the first texture added moves the data down. Its blocks: the index,
    // fillers, and a BC7 texture new ones can be modelled on. That one takes little room as it is black, or as much as any
    // picture needs.
    internal static byte[] MadeUp(int seed, int? picture = null, int filled = Fillers)
    {
        const int size = 64, levels = 4;
        var layout = new Gta6SwizzleLayout(size, size, 1, levels, 16, compressed: true, volume: false);
        int pages = (int)((layout.TotalSize + Page - 1) / Page);
        var index = new byte[Page];
        "ETPF"u8.CopyTo(index);
        index[5] = 2;
        BinaryPrimitives.WriteInt32LittleEndian(index.AsSpan(8), 1);
        // 2D, BC7 sRGB, 4 KB tiles, every mip kept with the tail.
        BinaryPrimitives.WriteUInt64LittleEndian(index.AsSpan(16), size - 1 | (ulong)(size - 1) << 14 | (ulong)levels << 28 | 99UL << 35 | 1UL << 53 | 1UL << 56);
        BinaryPrimitives.WriteUInt64LittleEndian(index.AsSpan(24), (ulong)(1 + filled));
        BinaryPrimitives.WriteUInt64LittleEndian(index.AsSpan(32), 0x1234);
        var fillers = new byte[filled * Page];
        new Random(seed).NextBytes(fillers);
        var blocks = new byte[pages * Page];
        if (picture is { } look)
            new Random(look).NextBytes(blocks);
        using var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.SmallestSize, leaveOpen: true))
            zlib.Write(blocks);
        int padding = (int)((256 - packed.Length % 256) % 256);
        packed.Write(new byte[padding]);

        const int dataStart = 512;
        int rows = filled + 3;
        var file = new byte[dataStart];
        "RDS5"u8.CopyTo(file);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(4), rows);
        BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(8), (ulong)(1 + filled + pages) * Page);
        void Row(int row, long offset, int codec, int page, int pad) => BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(16 + row * 8),
            (ulong)(offset / 256) | (ulong)codec << 24 | (ulong)page << 30 | (ulong)pad << 52);
        for (int i = 0; i <= filled; i++)
            Row(i, dataStart + i * Page, 0, i, 0);
        long texture = dataStart + (1 + filled) * Page;
        Row(filled + 1, texture, 0x20, 1 + filled, padding);
        Row(filled + 2, texture + packed.Length, 0, 1 + filled + pages, 0);
        return [.. file, .. index, .. fillers, .. packed.ToArray()];
    }

    // A clothing pack with a texture in every database.
    string Pack(string name) => Pack(folder, name);

    internal static string Pack(string folder, string name)
    {
        var names = Gta6TextureBackups.All.Select(shard => Enumerable.Range(0, 1000).Select(i => $"colour{i}").First(texture => Rpf9Names.Hash($"{name}__{texture}") % 4 == (ulong)shard)).ToList();
        string file = Path.Combine(folder, name + Gta6ModelPack.Extension);
        var pixels = new byte[64 * 64 * 4];
        new Random(name.Length).NextBytes(pixels);
        Gta6ModelPack.Write(file, new Gta6PackManifest
        {
            Name = name,
            Textures = [.. names.Select(texture => new Gta6PackTexture(texture, $"textures/{texture}.bgra", 64, 64, false, 0, "metapeds_uppr"))],
            Garments = [new Gta6PackGarment("part", "Shirt", "top", "male", "donor", null, [])],
        }, names.ToDictionary(texture => $"textures/{texture}.bgra", _ => pixels));
        return file;
    }

    // Installs only the packs' textures, one pack after the other, and notes the packs as installed.
    void Add(int packs)
    {
        var state = new Gta6AddonState();
        foreach (string name in Enumerable.Range(1, packs).Select(i => new string('a', i)))
        {
            string file = Pack(name), stored = Path.Combine(Mods, Gta6AddonInstaller.PacksFolder, Path.GetFileName(file));
            using (var pack = Gta6ModelPack.Open(file))
                Gta6AddonInstaller.AddTextures(Game, Mods, [pack], [], default);
            Directory.CreateDirectory(Path.GetDirectoryName(stored)!);
            File.Copy(file, stored);
            state.Packs.Add(new(name, "", Path.Combine(Gta6AddonInstaller.PacksFolder, Path.GetFileName(file))));
        }
        string saved = Path.Combine(Mods, Gta6AddonInstaller.StateFile);
        Directory.CreateDirectory(Path.GetDirectoryName(saved)!);
        File.WriteAllText(saved, JsonSerializer.Serialize(state, Gta6PortOptions.Json));
    }

    void DeleteBackups() => Directory.Delete(Path.Combine(Mods, Gta6ModsPaths.Backups), recursive: true);

    Dictionary<string, string> Everything() => Directory.GetFiles(Mods, "*", SearchOption.AllDirectories)
        .ToDictionary(file => file, file => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file))));

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void DeletedRecordsAreMadeAgainAsTheyWere(int packs)
    {
        Add(packs);
        var records = Everything();
        Assert.All(Databases, database =>
        {
            Assert.Equal(before[database], File.ReadAllBytes(Original(database)));
            Assert.Equal(packs, Gta6TexturePack.BlocksAdded(Path.Combine(Game, database), Path.Combine(Mods, database)));
        });
        DeleteBackups();

        var log = new List<string>();
        Gta6TextureBackups.Recover(Game, Mods, log, Gta6TextureBackups.All);
        Assert.Equal(records, Everything());
        Assert.Equal(4, log.Count);
        // Nothing is missing now.
        Gta6TextureBackups.Recover(Game, Mods, log, Gta6TextureBackups.All);
        Assert.Equal(4, log.Count);

        // Another pack goes in beside them, and all of them out again.
        using (var pack = Gta6ModelPack.Open(Pack("another")))
            Gta6AddonInstaller.AddTextures(Game, Mods, [pack], log, default);
        foreach (string database in Databases)
        {
            Assert.Equal(packs + 1, Gta6TexturePack.BlocksAdded(Path.Combine(Game, database), Path.Combine(Mods, database)));
            Gta6TextureBackups.Restore(Game, Mods, database, log);
            Assert.Equal(before[database], File.ReadAllBytes(Path.Combine(Mods, database)));
        }
    }

    [Fact]
    public void AChangedFileIsNotTakenForTheOriginal()
    {
        Add(2);
        var records = Everything();
        string[] all = [.. Databases];
        File.Delete(Original(all[0]));
        // As an older version left it: the changed copy kept as the original.
        File.Copy(Path.Combine(Mods, all[1]), Original(all[1]), overwrite: true);
        // Half of one.
        File.WriteAllBytes(Original(all[2]), before[all[2]][..^300]);
        var log = new List<string>();
        Gta6TextureBackups.Recover(Game, Mods, log, Gta6TextureBackups.All);
        Assert.Equal(records, Everything());
        Assert.Equal(3, log.Count);
        // What was written over is still that, further down.
        byte[] written = [.. Enumerable.Repeat((byte)0xAB, 100)];
        foreach (string database in all)
        {
            Assert.Equal(before[database], File.ReadAllBytes(Original(database)));
            Assert.True(File.ReadAllBytes(Path.Combine(Mods, database)).AsSpan().IndexOf(written) > Painted);
            Gta6TextureBackups.Restore(Game, Mods, database, log);
            Assert.Equal(before[database], File.ReadAllBytes(Path.Combine(Mods, database)));
        }
    }

    [Fact]
    public void CopiesWithoutAddonTexturesNeedNoRecords()
    {
        var files = Everything();
        var log = new List<string>();
        Gta6TextureBackups.Recover(Game, Mods, log, Gta6TextureBackups.All);
        Assert.Empty(log);
        Assert.Equal(files, Everything());
    }

    [Fact]
    public void TheLastPackLeavesTheDatabasesAsBeforeThoughTheBackupsAreGone()
    {
        Add(1);
        DeleteBackups();
        var log = Gta6AddonInstaller.Uninstall("a", Game, Mods, Rpf9ArchiveTests.Synthetic.Value);
        Assert.Equal(4, log.Count(line => line.Contains("was made again")));
        Assert.All(Databases, database => Assert.Equal(before[database], File.ReadAllBytes(Path.Combine(Mods, database))));
        Assert.Empty(Gta6AddonInstaller.Load(Mods).Packs);
    }

    [Fact]
    public void SeveralPacksComeOutAtOnce()
    {
        Add(3);
        var keys = Rpf9ArchiveTests.Synthetic.Value;
        var files = Everything();
        Assert.Equal("b is not installed.", Assert.Throws<InvalidOperationException>(() => Gta6AddonInstaller.Uninstall(["a", "b"], Game, Mods, keys)).Message);
        Assert.Equal(files, Everything());

        var log = Gta6AddonInstaller.Uninstall(["aaa", "a", "aa"], Game, Mods, keys);

        Assert.Equal(["aaa uninstalled.", "a uninstalled.", "aa uninstalled."], log.TakeLast(3));
        Assert.Single(log, line => line.StartsWith("No addon packs installed", StringComparison.Ordinal));
        Assert.All(Databases, database => Assert.Equal(before[database], File.ReadAllBytes(Path.Combine(Mods, database))));
        Assert.Empty(Gta6AddonInstaller.Load(Mods).Packs);
        Assert.Empty(Directory.GetFiles(Path.Combine(Mods, Gta6AddonInstaller.PacksFolder)));
    }

    // Stopped when the packs were off the list and nothing was rebuilt yet: the next time does that.
    [Fact]
    public void AnInterruptedUninstallOfPacksIsFinishedTheNextTime()
    {
        Add(2);
        var keys = Rpf9ArchiveTests.Synthetic.Value;
        File.WriteAllText(Path.Combine(Mods, Gta6AddonInstaller.StateFile), JsonSerializer.Serialize(new Gta6AddonState(), Gta6PortOptions.Json));
        Assert.Equal(["a", "aa"], Gta6AddonInstaller.Removable(Mods).Order());

        Gta6AddonInstaller.Uninstall(["a", "aa"], Game, Mods, keys);

        Assert.All(Databases, database => Assert.Equal(before[database], File.ReadAllBytes(Path.Combine(Mods, database))));
        Assert.Empty(Gta6AddonInstaller.Removable(Mods));
        Assert.Equal("a is not installed.", Assert.Throws<InvalidOperationException>(() => Gta6AddonInstaller.Uninstall("a", Game, Mods, keys)).Message);
    }

    [Fact]
    public void ACopyThatIsNotTheGamesIsRefusedBeforeAnythingIsWritten()
    {
        Add(2);
        DeleteBackups();
        foreach (string database in Databases)
            File.WriteAllBytes(Path.Combine(Mods, database), File.ReadAllBytes(Path.Combine(Mods, database))[..^300]);
        var files = Everything();
        string pack = Pack("another");
        var keys = Rpf9ArchiveTests.Synthetic.Value;
        foreach (Action change in (Action[])[() => Gta6AddonInstaller.Install(pack, Game, Mods, keys), () => Gta6AddonInstaller.Rebuild(Game, Mods, keys)])
        {
            string told = Assert.Throws<InvalidDataException>(change).Message;
            Assert.Contains("Nothing was changed. Delete ", told);
            Assert.Contains("pack-rebuild", told);
            Assert.Equal(files, Everything());
        }
    }

    sealed class AtStage(string stage, Action act) : IProgress<Gta6ImportProgress>
    {
        public void Report(Gta6ImportProgress value)
        {
            if (value.Message == stage)
                act();
        }
    }

    // Without a line, what is installed is out of the game.
    void ListEntry() => Rpf9Manifest.Write(Mods, Rpf9ManifestLayer.Peds, Gta6AddonInstaller.Owner,
        [new Rpf9ManifestSection("a", [new Rpf9Redirect(1, 0, -1, new byte[24], 3, []).ToLine()])]);

    // The archives are only made up: listing the textures, after all of them went in, fails.
    [Theory]
    [InlineData("another", true)]
    [InlineData("another", false)]
    [InlineData("a", false)]
    public void ClothesThatDontGetInLeaveTheModsFolderAsItWas(string name, bool cancel)
    {
        Add(1);
        ListEntry();
        Gta6ClothingInstall.SaveCatalog(Mods, [new Gta6PackGarment("part", "Shirt", "top", "male", "donor", null, [new("a__shirt_a", "Shirt A", "colour", null)])]);
        string archive = Path.Combine(Mods, "packs.rpf"), pack = Pack(name);
        // Another version of the one installed.
        File.WriteAllBytes(Path.Combine(Mods, Gta6AddonInstaller.PacksFolder, "a.o6ped"), File.ReadAllBytes(Pack("aa")));
        var files = Everything();
        long most = 0;
        using var cancellation = new CancellationTokenSource();
        void Work()
        {
            Rpf9Redirect.Append(archive, new byte[5000], new byte[Rpf9Archive.RecordSize], 0);
            most = new FileInfo(archive).Length;
            if (cancel)
                cancellation.Cancel();
        }
        void Install() => Gta6AddonInstaller.Install(pack, Game, Mods, Rpf9ArchiveTests.Synthetic.Value, new AtStage("Adding the textures", Work), cancellation.Token);
        if (cancel)
            Assert.Throws<OperationCanceledException>(Install);
        else
            Assert.Contains("texture registry", Assert.Throws<InvalidDataException>(Install).Message);
        Assert.True(most > new FileInfo(archive).Length);
        Assert.Equal(files, Everything());
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public void TexturesAreTakenBackExactly(bool copied, int packs)
    {
        if (packs > 0)
            Add(packs);
        if (!copied)
            foreach (string database in Databases)
                File.Delete(Path.Combine(Mods, database));
        var files = Everything();
        using var pack = Gta6ModelPack.Open(Pack("another"));
        using (var undo = new Gta6ChangeUndo(Mods))
        {
            Gta6AddonInstaller.AddTextures(Game, Mods, [pack], [], default, undo);
            Assert.All(Databases, database => Assert.Equal(packs + 1, Gta6TexturePack.BlocksAdded(Path.Combine(Game, database), Path.Combine(Mods, database))));
        }
        Assert.Equal(files, Everything());
        using (var undo = new Gta6ChangeUndo(Mods))
        {
            Gta6AddonInstaller.AddTextures(Game, Mods, [pack], [], default, undo);
            undo.Keep();
        }
        Assert.All(Databases, database => Assert.Equal(packs + 1, Gta6TexturePack.BlocksAdded(Path.Combine(Game, database), Path.Combine(Mods, database))));
    }

    // Leaves each database's index room for only so many more textures.
    void Narrow(int room)
    {
        foreach (string database in Databases)
        {
            foreach (string file in new[] { Path.Combine(Game, database), Path.Combine(Mods, database) })
            {
                byte[] data = File.ReadAllBytes(file);
                BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(512 + 12), Page - 16 - 24 * (1 + room));
                File.WriteAllBytes(file, data);
                Assert.Equal(room, Gta6TexturePack.RoomLeft(file));
                before[database] = data;
            }
        }
    }

    HashSet<ulong> Hashes(params string[] packs) => [.. packs.SelectMany(name =>
    {
        using var pack = Gta6ModelPack.Open(Pack(name));
        return pack.Manifest.Textures.Select(texture => Rpf9Names.Hash($"{name}__{texture.Name}")).ToList();
    })];

    [Fact]
    public void TexturesAreMadeAnewOnlyWhenThatMakesRoom()
    {
        Narrow(3);
        Add(2);
        Assert.All(Databases, database => Assert.Equal(1, Gta6TexturePack.RoomLeft(Path.Combine(Mods, database))));
        string? Why(HashSet<ulong> staying, HashSet<ulong> arriving, HashSet<ulong> left) => Gta6TextureRoom.WhyRebuild(Mods, staying, arriving, left);
        Assert.Null(Why(Hashes("aa"), Hashes("another"), Hashes("a")));

        using (var pack = Gta6ModelPack.Open(Pack("another")))
            Gta6AddonInstaller.AddTextures(Game, Mods, [pack], [], default);
        Assert.Contains("no room", Why(Hashes("aa", "another"), Hashes("last"), Hashes("a")));
        // The same clothes again take the place they have.
        Assert.Null(Why(Hashes("aa", "another"), Hashes("a"), Hashes("a")));
        // All of it is needed: made anew it would be as full.
        Assert.Null(Why(Hashes("a", "aa", "another"), Hashes("last"), []));
        // Some are of nothing OpenSix knows, so they would be lost.
        Assert.Null(Why(Hashes("aa", "another"), Hashes("last"), []));
    }

    [Fact]
    public void TexturesNoClothesUseAreKeptOnlyUpToAPoint()
    {
        Add(3);
        long unused = Databases.Sum(database =>
        {
            var pack = Gta6TexturePack.Open(Path.Combine(Mods, database));
            return Hashes("a", "aa").Where(hash => pack.Find(hash) != null).Sum(hash => pack.StoredRange(hash).Length);
        });
        string? Why(long most) => Gta6TextureRoom.WhyRebuild(Mods, Hashes("aaa"), Hashes(), Hashes("a", "aa"), most);
        Assert.True(unused > 0);
        Assert.Null(Why(unused));
        Assert.Contains("taken out", Why(unused - 1));
        // A pack's older textures are left behind too when it goes in again.
        using (var pack = Gta6ModelPack.Open(Pack("aaa")))
            Gta6AddonInstaller.AddTextures(Game, Mods, [pack], [], default);
        Assert.NotNull(Why(unused));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnInstallThatFindsNoRoomMakesTheTexturesAnew(bool room)
    {
        Narrow(room ? 3 : 2);
        Add(2);
        // One of them was taken out.
        string saved = Path.Combine(Mods, Gta6AddonInstaller.StateFile);
        var state = Gta6AddonInstaller.Load(Mods);
        state.Packs.RemoveAll(pack => pack.Name == "aa");
        state.LeftTextures = [.. Hashes("aa")];
        File.WriteAllText(saved, JsonSerializer.Serialize(state, Gta6PortOptions.Json));
        ListEntry();

        var stages = new List<Gta6ImportProgress>();
        // The archives are only made up, so neither way gets to the end.
        Assert.ThrowsAny<Exception>(() => Gta6AddonInstaller.Install(Pack("another"), Game, Mods, Rpf9ArchiveTests.Synthetic.Value, new Stages(stages)));
        Assert.Equal(room, stages.Any(stage => stage.Message == "Adding the clothes' parts"));
        Assert.Equal(!room, stages.Any(stage => stage.Message.EndsWith("can't be cancelled: Taking out the addons' data", StringComparison.Ordinal)));
        Assert.All(stages, stage => Assert.Equal(room, stage.Cancellable));
        Assert.Equal(["a"], Gta6AddonInstaller.Load(Mods).Packs.Select(pack => pack.Name));
        if (!room)
            Assert.All(Databases, database => Assert.Equal(before[database], File.ReadAllBytes(Path.Combine(Mods, database))));
    }

    sealed class Stages(List<Gta6ImportProgress> reached) : IProgress<Gta6ImportProgress>
    {
        public void Report(Gta6ImportProgress value) => reached.Add(value);
    }

    // Everyone's first install: there is no mods folder yet. The made-up archive has no list of peds, so it fails after a while.
    [Fact]
    public void AFirstInstallThatFailsIsNotListedAndCanBeTriedAgain()
    {
        Directory.Delete(Mods, recursive: true);
        string pack = Pack("first");
        Assert.Null(Gta6AddonInstaller.Problem(Mods, [pack]));
        Assert.False(Directory.Exists(Mods));
        for (int attempt = 0; attempt < 2; attempt++)
        {
            Assert.ThrowsAny<Exception>(() => Gta6AddonInstaller.Install(pack, Game, Mods, Rpf9ArchiveTests.Synthetic.Value));
            Assert.False(File.Exists(Path.Combine(Mods, "packs.rpf")));
            Assert.Equal(new FileInfo(Path.Combine(Game, "packs.rpf")).Length, Rpf9Overlay.LengthOf(Path.Combine(Mods, "packs.rpf")));
            Assert.Empty(Gta6AddonInstaller.Load(Mods).Packs);
            Assert.Empty(Gta6PortKind.Clothing.Installed(Mods));
            Assert.Empty(Directory.GetFiles(Path.Combine(Mods, Gta6AddonInstaller.PacksFolder)));
        }
    }
}
