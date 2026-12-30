using System.Security.Cryptography;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Mods;
using static OpenSix.Core.Tests.Rpf9SyntheticArchive;

namespace OpenSix.Core.Tests;

/// <summary>Mods folders with full copies of the game's archives converted to do without them (<see cref="Gta6LegacyCopies"/>).</summary>
public sealed class Gta6LegacyCopiesTests : Gta6MadeUpGame
{
    const string Package = "package:test", Older = "package:older";
    const ulong OtherId = 0xA100000000000009;

    string Old => Path.Combine(Mods, Gta6ModsPaths.Legacy, "data.rpf");

    string Own => Path.Combine(Game, "data.rpf");

    public override void Dispose()
    {
        Gta6LegacySwitch.Move = WholeFile.Move;
        base.Dispose();
    }

    void UseLoader(string? version) => Gta6TestLoader.Put(Mods, Path.Combine(root, "runner"), version);

    // As OpenSix 0.9 left it: a copy with a mod's and the user's data behind the game's, in which somebody changed every file.
    void MakeLegacy(Entry[]? inCopy = null)
    {
        MakeGame();
        UseLoader("0.9.1");
        File.WriteAllBytes(Archive, Build(TopId, inCopy ?? [.. EveryKindChanged("top"), Nested("inner", NestedId, EveryKindChanged("nested"))]));
        Assert.Equal(Table(Own), Table(Archive));
        var (inner, resource) = (IndexOfInner(), 8);
        Gta6ModsEdits.Replace(Mods, Archive, [new([0], Data(400, 201)), new([resource + 1], Data(0x68000, 202), GrownPages), new([inner, 4], Data(90000, 203)), new([inner, 5], Data(90000, 203))], Keys,
            Package, Rpf9ManifestLayer.Packages);
        Gta6ModsEdits.Replace(Mods, Archive, [new([0], Data(500, 204)), new([inner, resource], Data(0x68000, 205), GrownPages)], Keys);
        UseLoader(ModsFolder.NeededLoader.ToString());
    }

    int IndexOfInner()
    {
        using var game = Open(Own, asLoaded: false);
        return IndexOf(game, "inner");
    }

    static byte[] Table(string path)
    {
        using var file = File.OpenRead(path);
        var data = new byte[Rpf9Header.Parse(File.ReadAllBytes(path)).PayloadStart];
        file.ReadExactly(data);
        return data;
    }

    static Dictionary<string, string> DataOf(string path, bool asLoaded = true) => Contents(path, asLoaded).ToDictionary(file => file.Key, file => file.Value.Data);

    // Every file of a folder, and the empty folders in it.
    static SortedDictionary<string, string> Tree(string folder) => new(Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories)
        .Where(path => File.Exists(path) || !Directory.EnumerateFileSystemEntries(path).Any())
        .ToDictionary(path => Path.GetRelativePath(folder, path), path => File.Exists(path) ? Convert.ToHexString(File.ReadAllBytes(path)) : "empty"));

    static void CopyFolder(string from, string to)
    {
        foreach (string folder in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, folder)));
        foreach (string file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories).Where(file => !file.EndsWith(".lock", StringComparison.Ordinal)))
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)));
    }

    sealed class Told(Action<Gta6ImportProgress> report) : IProgress<Gta6ImportProgress>
    {
        public void Report(Gta6ImportProgress value) => report(value);
    }

    [Fact]
    public void TheGameReadsTheSameWithoutTheCopies()
    {
        MakeLegacy();
        byte[] copy = File.ReadAllBytes(Archive);
        var (loaded, own, stock) = (DataOf(Archive), DataOf(Archive, asLoaded: false), DataOf(Own));
        var tree = Tree(Mods);
        // (Everything in the copy is changed; what mods replace of it shows theirs.)
        Assert.All(own, file => Assert.NotEqual(stock[file.Key], file.Value));
        Assert.All(new[] { "0", "9", $"{IndexOfInner()} 4", $"{IndexOfInner()} 8" }, file => Assert.NotEqual(own[file], loaded[file]));

        var found = Assert.Single(Gta6LegacyCopies.Find(Game, Mods));
        Assert.Equal(("data.rpf", copy.LongLength, Gta6LegacyProblem.None), (found.Name, found.Length, Gta6LegacyCopies.ProblemOf(Game, Mods, found)));
        var log = Gta6LegacyCopies.Convert(Game, Mods, Keys);

        Assert.False(File.Exists(Archive));
        Assert.True(Rpf9Overlay.IsDirect(Archive));
        Assert.Equal(loaded, DataOf(Archive));
        Assert.Equal(own, DataOf(Archive, asLoaded: false));
        Assert.Equal(AsThePluginReads(), ReadAll(Archive));
        Assert.Empty(Gta6ModsRewind.Validate(Mods, Keys, [Archive]));
        Assert.Single(log, line => line.StartsWith("data.rpf: 20 file(s) were changed inside the copy", StringComparison.Ordinal));
        Assert.Empty(Gta6LegacyCopies.Find(Game, Mods));
        Assert.Equal([("data.rpf", copy.LongLength)], Gta6LegacyCopies.Waiting(Mods));
        Assert.Equal(copy, File.ReadAllBytes(Old));
        // Each is the user's to take back, and shows what the game has then.
        var legacy = Gta6ModsEdits.Users(Mods).Where(edit => edit.Owner == Gta6ModsEdits.LegacyOwner).ToList();
        Assert.Equal(20, legacy.Count);
        Assert.All(legacy, edit => Assert.Equal((own[string.Join(' ', edit.Location)], stock[string.Join(' ', edit.Location)]),
            (Convert.ToHexString(File.ReadAllBytes(Path.Combine(Mods, edit.Data))), Convert.ToHexString(Extract([.. edit.Location])))));
        Assert.Throws<InvalidOperationException>(() => Gta6LegacyCopies.Convert(Game, Mods, Keys));

        Gta6LegacyCopies.GoBack(Game, Mods);
        Assert.Equal(tree, Tree(Mods));

        Gta6LegacyCopies.Convert(Game, Mods, Keys);
        Gta6LegacyCopies.DeleteOld(Mods);
        Assert.Empty(Gta6LegacyCopies.Waiting(Mods));
        Assert.False(Directory.Exists(Path.Combine(Mods, Gta6ModsPaths.Legacy)));
        Assert.Contains("no old copies", Assert.Throws<InvalidOperationException>(() => Gta6LegacyCopies.GoBack(Game, Mods)).Message);
        Assert.Equal(loaded, DataOf(Archive));
        // Everything can be taken out as if it had been put in this way.
        Gta6ModsEdits.RemoveOwner(Mods, Package, Keys);
        Gta6ModsEdits.Remove(Mods, [.. Gta6ModsEdits.Users(Mods)]);
        Assert.Equal(stock, DataOf(Archive));
        Assert.Empty(Rpf9Manifest.Read(Mods));
        Assert.Empty(Directory.GetFiles(Path.Combine(Mods, Rpf9Overlay.PieceFolder)));
        Assert.Empty(Directory.GetFiles(Path.Combine(Mods, Gta6ModsEdits.DataFolder)));
        Assert.Equal(File.ReadAllBytes(Own), ReadAll(Archive));
    }

    [Fact]
    public void ACopyWithNothingOfItsOwnNeedsNothing()
    {
        MakeGame();
        // (A folder that has no copies is left alone, as is one that isn't there.)
        foreach (string folder in new[] { Mods, Path.Combine(root, "none") })
        {
            Assert.Contains("no Legacy copies", Assert.Throws<InvalidOperationException>(() => Gta6LegacyCopies.Convert(Game, folder, Keys)).Message);
            Assert.Contains("no old copies", Assert.Throws<InvalidOperationException>(() => Gta6LegacyCopies.GoBack(Game, folder)).Message);
            Gta6LegacyCopies.DeleteOld(folder);
        }
        Assert.Empty(Directory.EnumerateFileSystemEntries(Mods));
        Assert.False(Directory.Exists(Path.Combine(root, "none")));
        File.Copy(Own, Archive);
        // (A byte behind a file's contents, which fills up its place, is nothing of anybody's.)
        using (var copy = Open(Archive, asLoaded: false))
        {
            var entry = copy.Entries[IndexOf(copy, "top/deflated")];
            byte[] contents = copy.Extract(entry);
            using (var file = new FileStream(Archive, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
            {
                file.Position = entry.Offset + entry.StoredSize - 1;
                file.WriteByte(0x5A);
            }
            Assert.Equal(contents, copy.Extract(entry));
        }
        byte[] stored = File.ReadAllBytes(Archive);
        UseLoader(null);
        Assert.Throws<Gta6LoaderException>(() => Gta6LegacyCopies.Convert(Game, Mods, Keys));
        Assert.True(File.Exists(Archive));
        UseLoader(ModsFolder.NeededLoader.ToString());

        Assert.Contains("nothing of its own", Gta6LegacyCopies.Convert(Game, Mods, Keys)[0]);

        Assert.False(Rpf9Overlay.Exists(Archive));
        Assert.False(Directory.Exists(Rpf9Manifest.FolderOf(Mods)));
        Assert.Equal(stored, File.ReadAllBytes(Old));
        // (Deleted in Explorer.)
        File.Delete(Old);
        Assert.Empty(Gta6LegacyCopies.Waiting(Mods));
        Gta6ModsLayout.Prepare(Mods);
        Assert.False(File.Exists(Path.Combine(Mods, Gta6ModsPaths.LegacyState)));
        Assert.Contains("no Legacy copies", Assert.Throws<InvalidOperationException>(() => Gta6LegacyCopies.Convert(Game, Mods, Keys)).Message);
    }

    // At whatever move it stops, the next use of the folder brings it to its end.
    [Fact]
    public void AnInterruptedConversionIsFinished()
    {
        MakeLegacy();
        var before = Tree(Mods);
        List<string> StatesOf(Action action)
        {
            var states = new List<string>();
            Gta6LegacySwitch.Move = (from, to) =>
            {
                if (from.StartsWith(Mods, StringComparison.Ordinal))
                {
                    states.Add(Path.Combine(root, "states", Guid.NewGuid().ToString("N")));
                    CopyFolder(Mods, states[^1]);
                }
                WholeFile.Move(from, to);
            };
            action();
            Gta6LegacySwitch.Move = WholeFile.Move;
            return states;
        }
        void AllBecome(IReadOnlyList<string> states, SortedDictionary<string, string> expected)
        {
            foreach (string state in states)
            {
                Gta6ModsLayout.Prepare(state);
                Assert.Equal(expected, Tree(state));
            }
        }

        var there = StatesOf(() => Gta6LegacyCopies.Convert(Game, Mods, Keys));
        // The lists, the edits, the archive's list and the copy: three of the first out, all but the copy in.
        Assert.Equal(6, there.Count);
        AllBecome(there, Tree(Mods));
        var back = StatesOf(() => Gta6LegacyCopies.GoBack(Game, Mods));
        Assert.Equal(3, back.Count);
        Assert.Equal(before, Tree(Mods));
        AllBecome(back, before);
    }

    [Fact]
    public void WhatCantBeFinishedLeavesTheFolderAsItWas()
    {
        MakeLegacy();
        var before = Tree(Mods);
        for (int failing = 0; failing < 6; failing++)
        {
            int moves = 0;
            Gta6LegacySwitch.Move = (from, to) =>
            {
                if (from.StartsWith(Mods, StringComparison.Ordinal) && moves++ == failing)
                    throw new IOException("Not now.");
                WholeFile.Move(from, to);
            };
            Assert.Equal("Not now.", Assert.Throws<IOException>(() => Gta6LegacyCopies.Convert(Game, Mods, Keys)).Message);
            Assert.Equal(before, Tree(Mods));
        }
        Gta6LegacySwitch.Move = WholeFile.Move;

        // Cancelled as it compares, and stopped for good as it checks what it has written.
        using var cancellation = new CancellationTokenSource();
        Assert.ThrowsAny<OperationCanceledException>(() => Gta6LegacyCopies.Convert(Game, Mods, Keys, new Told(_ => cancellation.Cancel()), cancellation.Token));
        Assert.Equal(before, Tree(Mods));
        string stopped = Path.Combine(root, "stopped");
        Gta6LegacyCopies.Convert(Game, Mods, Keys, new Told(progress =>
        {
            if (progress.Message.StartsWith("Checking", StringComparison.Ordinal))
                CopyFolder(Mods, stopped);
        }));
        Assert.NotEmpty(Directory.GetFiles(Path.Combine(stopped, Rpf9Overlay.PieceFolder)));
        Gta6ModsLayout.Prepare(stopped);
        Assert.NotEqual(before, Tree(Mods));
        Assert.Equal(before, Tree(stopped));
    }

    [Fact]
    public void NobodyElseMayUseTheFolderMeanwhile()
    {
        MakeLegacy();
        var before = Tree(Mods);
        using (File.Open(Archive, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            Assert.Contains("data.rpf is open", Assert.Throws<IOException>(() => Gta6LegacyCopies.Convert(Game, Mods, Keys)).Message);
        Assert.Equal(before, Tree(Mods));
        // Files that somebody else has put where the old copies go.
        Directory.CreateDirectory(Path.GetDirectoryName(Old)!);
        File.WriteAllText(Old, "mine");
        Assert.Contains("knows nothing of", Assert.Throws<InvalidOperationException>(() => Gta6LegacyCopies.Convert(Game, Mods, Keys)).Message);
        Assert.Equal("mine", File.ReadAllText(Old));
        Directory.Delete(Path.GetDirectoryName(Old)!, recursive: true);
        Assert.Equal(before, Tree(Mods));

        // One that doesn't ask (an older OpenSix) is noticed.
        string list = Path.Combine(Rpf9Manifest.FolderOf(Mods), "90-late.txt");
        var progress = new Told(_ =>
        {
            Assert.Contains("is being converted", Assert.Throws<IOException>(() => Gta6ModsLayout.Prepare(Mods)).Message);
            File.WriteAllText(list, "redirect 1 2 - 3 - -");
        });
        Assert.Contains("changed by something else", Assert.Throws<IOException>(() => Gta6LegacyCopies.Convert(Game, Mods, Keys, progress)).Message);
        File.Delete(list);
        Assert.Equal(before, Tree(Mods));
    }

    // Another of the game's archives, with a copy that has a mod's data.
    string MakeOther()
    {
        string other = Path.Combine(Mods, "other.rpf");
        File.WriteAllBytes(Path.Combine(Game, "other.rpf"), Build(OtherId, [Plain("a", Data(100, 1)), Plain("b", Data(200, 2))]));
        UseLoader("0.9.1");
        File.Copy(Path.Combine(Game, "other.rpf"), other);
        Gta6ModsEdits.Replace(Mods, other, [0], Data(300, 3), Keys, owner: "mine", layer: Rpf9ManifestLayer.Packages);
        UseLoader(ModsFolder.NeededLoader.ToString());
        return other;
    }

    [Fact]
    public void ACopyOfAnotherVersionOrWithAChangedTableStays()
    {
        MakeLegacy();
        string other = MakeOther();
        var (loaded, otherLoaded) = (DataOf(Archive), DataOf(other));
        MakeGame(version: 2);
        byte[] kept = File.ReadAllBytes(Archive);

        var log = Gta6LegacyCopies.Convert(Game, Mods, Keys);

        string stays = Assert.Single(log, line => line.Contains("stays a Legacy copy", StringComparison.Ordinal));
        Assert.Contains("data.rpf stays a Legacy copy: it is from another version of the game.", stays);
        Assert.Contains("To do without it, delete it. Then, before you start the game, put in again what has data in it: a mod package, your own changes.", stays);
        Assert.False(File.Exists(other));
        Assert.Equal(kept, File.ReadAllBytes(Archive));
        Assert.Equal((loaded, otherLoaded), (DataOf(Archive), DataOf(other)), (a, b) => a.Item1.SequenceEqual(b.Item1) && a.Item2.SequenceEqual(b.Item2));
        Gta6LegacyCopies.DeleteOld(Mods);
        var copy = Assert.Single(Gta6LegacyCopies.Find(Game, Mods));
        Assert.Equal(Gta6LegacyProblem.AnotherVersion, Gta6LegacyCopies.ProblemOf(Game, Mods, copy));
        Assert.Contains("data.rpf stays a Legacy copy", Assert.Throws<InvalidOperationException>(() => Gta6LegacyCopies.Convert(Game, Mods, Keys)).Message);

        // The table's last byte, and that of the archive in it.
        MakeGame();
        long inner;
        using (var game = Open(Own, asLoaded: false))
            inner = game.Entries[IndexOfInner()].Offset;
        foreach (long at in new[] { Table(Own).Length - 1, inner + Rpf9Header.Size + 0x300 })
        {
            byte[] changed = [.. kept];
            changed[at] ^= 1;
            File.WriteAllBytes(Archive, changed);
            Assert.Equal(at > inner ? Gta6LegacyProblem.None : Gta6LegacyProblem.ChangedTable, Gta6LegacyCopies.ProblemOf(Game, Mods, copy));
            Assert.Contains("the list of its files, or of an archive in it, was changed", Assert.Throws<InvalidOperationException>(() => Gta6LegacyCopies.Convert(Game, Mods, Keys)).Message);
            Assert.Equal(changed, File.ReadAllBytes(Archive));
        }
        File.WriteAllBytes(Archive, kept);
        Gta6LegacyCopies.Convert(Game, Mods, Keys);
        Assert.Equal(loaded, DataOf(Archive));
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("something else")]
    [InlineData("the first bytes")]
    [InlineData("half")]
    [InlineData("no end")]
    [InlineData("table")]
    public void ADamagedCopyIsInTheWayOfNoOther(string damage)
    {
        MakeLegacy();
        string other = MakeOther();
        var loaded = DataOf(other);
        byte[] whole = File.ReadAllBytes(Archive), damaged = damage switch
        {
            "empty" => [],
            "something else" => Data(5000, 240),
            "the first bytes" => whole[..0x30],
            "half" => whole[..(int)(new FileInfo(Own).Length / 2)],
            "no end" => whole[..^100],
            _ => [.. whole[..0x200], .. Data(2 * (Table(Own).Length - 0x200), 241).Take(Table(Own).Length - 0x200), .. whole[Table(Own).Length..]],
        };
        File.WriteAllBytes(Archive, damaged);
        // (Where the archives in it start can still be read of a damaged table.)
        var problems = Gta6ModsRewind.Validate(Mods, Keys, [Archive, other]);
        Assert.Equal(damage == "table" ? 0 : 1, problems.Count(problem => problem.Contains("data.rpf", StringComparison.Ordinal)));
        var copy = Gta6LegacyCopies.Find(Game, Mods).Single(copy => copy.Name == "data.rpf");
        Assert.Equal(damage == "table" ? Gta6LegacyProblem.ChangedTable : Gta6LegacyProblem.Damaged, Gta6LegacyCopies.ProblemOf(Game, Mods, copy));
        Assert.Equal(["a mod package", "your own changes"], Gta6LegacyCopies.ModsIn(Game, Mods, Keys, copy));

        var log = Gta6LegacyCopies.Convert(Game, Mods, Keys);

        string stays = Assert.Single(log, line => line.Contains("stays a Legacy copy", StringComparison.Ordinal));
        Assert.StartsWith($"data.rpf stays a Legacy copy: {(damage == "table" ? "the list of its files, or of an archive in it, was changed" : "it is damaged or incomplete")}.", stays);
        Assert.Contains("put in again what has data in it: a mod package, your own changes.", stays);
        Assert.Equal(damaged, File.ReadAllBytes(Archive));
        Assert.True(Rpf9Overlay.IsDirect(other));
        Assert.Equal(loaded, DataOf(other));
        Assert.Equal(problems, Gta6ModsRewind.Validate(Mods, Keys, [Archive, other]));
        Gta6LegacyCopies.GoBack(Game, Mods);
        Assert.Equal(loaded, DataOf(other));
    }

    [Fact]
    public void ADamagedOldCopyIsNotGoneBackTo()
    {
        MakeLegacy();
        Gta6LegacyCopies.Convert(Game, Mods, Keys);
        var loaded = DataOf(Archive);
        File.WriteAllBytes(Old, File.ReadAllBytes(Old)[..^100]);

        Assert.Contains("The old copy of data.rpf is damaged", Assert.Throws<InvalidOperationException>(() => Gta6LegacyCopies.GoBack(Game, Mods)).Message);

        Assert.Equal(loaded, DataOf(Archive));
        Gta6LegacyCopies.DeleteOld(Mods);
        Assert.Equal(loaded, DataOf(Archive));
    }

    // A disk error in a file that nobody changed, and in one that a mod has replaced.
    [Fact]
    public void AFileThatCantBeReadInTheCopyIsTheGamesAgain()
    {
        MakeLegacy();
        int deflated;
        using (var copy = Open(Archive, asLoaded: false))
        {
            deflated = IndexOf(copy, "top/deflated");
            using var file = new FileStream(Archive, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
            foreach (var entry in new[] { copy.Entries[deflated], copy.Entries[0] })
            {
                file.Position = entry.Offset;
                file.Write([.. Enumerable.Repeat((byte)0xEE, (int)entry.StoredSize)]);
            }
        }
        var loaded = DataOf(Archive);
        loaded[$"{deflated}"] = Convert.ToHexString(Extract([deflated]));

        var log = Gta6LegacyCopies.Convert(Game, Mods, Keys);

        Assert.Single(log, line => line.EndsWith("was changed inside the copy, but what is there can't be read, by the game either. The game's own is used again.", StringComparison.Ordinal));
        Assert.Equal(loaded, DataOf(Archive));
    }

    [Fact]
    public void AnArchiveOfTheGameThatCantBeReadIsTold()
    {
        MakeLegacy();
        byte[] whole = File.ReadAllBytes(Own), copy = File.ReadAllBytes(Archive);
        byte[] unreadable = [.. Enumerable.Repeat((byte)0xEE, Table(Own).Length - Rpf9Header.Size)];
        foreach (string file in new[] { Own, Archive })
            using (var damaged = new FileStream(file, FileMode.Open, FileAccess.Write))
            {
                damaged.Position = Rpf9Header.Size;
                damaged.Write(unreadable);
            }

        Assert.Contains("The list of files of data.rpf can't be read", Assert.Throws<InvalidDataException>(() => Gta6LegacyCopies.Convert(Game, Mods, Keys)).Message);

        // (Nothing of it is still open.)
        File.WriteAllBytes(Own, whole);
        File.WriteAllBytes(Archive, copy);
        Gta6LegacyCopies.Convert(Game, Mods, Keys);
    }

    [Fact]
    public void AnArchiveTooFarFromTheEndIsReadAtItsSecondPlace()
    {
        const long reach = 0x60000, room = 0x8000;
        Entry[] Entries(Func<string, Entry[]> kinds) => [Nested("far", FarId, kinds("far")), Plain("filler", Data(0x60000, 20)), Nested("near", NestedId, kinds("near"))];
        File.WriteAllBytes(Own, Build(TopId, Entries(EveryKind)));
        UseLoader("0.9.1");
        File.WriteAllBytes(Archive, Build(TopId, Entries(EveryKindChanged)));
        foreach (int holder in new[] { 0, 2 })
            Gta6ModsEdits.Replace(Mods, Archive, [new([holder, 8], Data(0x68000, 21 + holder), GrownPages), new([holder, 0], Data(700, 22))], Keys, Package, Rpf9ManifestLayer.Packages);
        // A second record for data that the game has itself.
        var stock = Contents(Own, asLoaded: false);
        using (var game = Open(Own, asLoaded: false))
        using (var far = game.OpenNested(game.Entries[0]))
        {
            var moved = far.RedirectTo(far.Entries[1]) with { RecordAt = far.TablePlace(far.Entries[0]).RecordAt };
            Rpf9Manifest.Write(Mods, Rpf9ManifestLayer.Dev, "dev:same", [moved]);
        }
        UseLoader(ModsFolder.NeededLoader.ToString());
        var loaded = DataOf(Archive);

        Gta6LegacyCopies.Convert(Game, Mods, Keys, reach, room);

        Assert.Equal(loaded, DataOf(Archive));
        Assert.Equal(AsThePluginReads(), ReadAll(Archive));
        Assert.Contains(Rpf9Manifest.Read(Mods).SelectMany(file => File.ReadAllLines(file.Path)), line => line.StartsWith($"redirect {TopId:X16}", StringComparison.Ordinal));
        Gta6ModsEdits.Remove(Mods, [.. Gta6ModsEdits.Users(Mods)]);
        Gta6ModsEdits.RemoveOwner(Mods, Package, Keys);
        Rpf9Manifest.Remove(Mods, "dev:same");
        Assert.Equal(stock, Contents(Archive, asLoaded: true));
    }

    [Fact]
    public void WhatWasInAnArchiveTooFarFromTheEndStaysAtItsSecondPlace()
    {
        const long reach = 0x60000, room = 0x8000;
        File.WriteAllBytes(Own, Build(TopId, [Nested("far", FarId, EveryKind("far")), Plain("filler", Data(0x60000, 20)), Nested("near", NestedId, EveryKind("near"))]));
        UseLoader(ModsFolder.NeededLoader.ToString());
        byte[] first = Data(0x68000, 25), mine = Data(700, 26), older = Data(0x68000, 27), olderNear = Data(800, 28);
        Rpf9Overlay.Begin(Mods, "data.rpf", Own, Keys, reach, room);
        Gta6ModsEdits.Replace(Mods, Archive, [new([0, 8], first, GrownPages), new([2, 0], mine)], Keys);
        // (In a copy, where the made-up limits don't count, as with the archives that aren't too far.)
        PutCopyOver(new([0, 9], older, GrownPages), new([2, 1], olderNear));

        Gta6LegacyCopies.Convert(Game, Mods, Keys, reach, room);

        AssertHas(("0 8", first), ("2 0", mine), ("0 9", older), ("2 1", olderNear));
        Assert.Equal(AsThePluginReads(), ReadAll(Archive));
        Assert.Empty(Gta6ModsRewind.Validate(Mods, Keys, [Archive]));
    }

    [Fact]
    public void AnImportedPedStaysOneAndAMadeUpNameIsNotTakenTwice()
    {
        MakeLegacy();
        int inner = IndexOfInner();
        var import = new Gta6ImportManifest();
        using (var game = Open(Own, asLoaded: false))
        {
            import.Slots.Add(new("data.rpf", game.Entries[2].Offset, 16, "body"));
            import.Slots.Add(new("packs.rpf", 100, 20, "hair"));
            using var nested = game.OpenNested(game.Entries[inner]);
            import.Slots.Add(new("data.rpf", game.Entries[inner].Offset + nested.Entries[3].Offset + 32, 16, "head"));
        }
        import.Save(Mods);
        UseLoader("0.9.1");
        Gta6ModsEdits.Replace(Mods, Archive, [1], Data(600, 210), Keys, owner: Gta6AddonPeds.Owner, layer: Rpf9ManifestLayer.Base);
        UseLoader(ModsFolder.NeededLoader.ToString());
        var (loaded, own) = (DataOf(Archive), DataOf(Archive, asLoaded: false));

        Gta6LegacyCopies.Convert(Game, Mods, Keys);

        Assert.Equal(loaded, DataOf(Archive));
        Assert.Equal(own, DataOf(Archive, asLoaded: false));
        var edits = Gta6ModsEdits.Load(Mods).ToLookup(Gta6ModsEdits.OwnerOf, edit => string.Join(' ', edit.Location));
        Assert.Equal(["2", $"{inner} 3"], edits[Gta6PedImporter.Owner]);
        Assert.Equal(["1"], edits[Gta6AddonPeds.Owner]);
        Assert.Equal(17, edits[Gta6ModsEdits.LegacyOwner].Count());
        Assert.DoesNotContain("1", edits[Gta6ModsEdits.LegacyOwner]);
        Assert.Equal("packs.rpf", Assert.Single(Gta6ImportManifest.Load(Mods).Slots).File);
    }

    // Data that is in the copy no more, a list somebody wrote, additions, and other files in the lists' folder.
    [Fact]
    public void EveryLineAndEveryFileOfTheListsIsLookedAfter()
    {
        MakeLegacy();
        UseLoader("0.9.1");
        using (var copy = Open(Archive, asLoaded: false))
        {
            var stored = Gta6StoredEntry.Of(copy, copy.Entries[0], Data(900, 220));
            var (redirect, at) = stored.AppendTo(Archive, 0);
            var addition = new Rpf9Addition(TopId, 3, [], [(Rpf9Addition.NameColumn, BitConverter.GetBytes(Rpf9Names.Hash("top/new"))), (Rpf9Addition.FileColumn, redirect.Record)]);
            Rpf9Manifest.Write(Mods, Rpf9ManifestLayer.AssetAddons, "addition", [], [addition]);
            byte[] beyond = [.. redirect.Record];
            Rpf9Redirect.SetOffset(beyond, at + (1 << 24));
            Rpf9Manifest.Write(Mods, Rpf9ManifestLayer.Dev, "dev:lost", [redirect with { Record = beyond }, redirect]);
        }
        using (var game = Open(Own, asLoaded: false))
            File.WriteAllText(Path.Combine(Rpf9Manifest.FolderOf(Mods), "95-mine.txt"), "# my own\n" + game.RedirectTo(game.Entries[3]).ToLine() + "\n");
        File.WriteAllText(Path.Combine(Rpf9Manifest.FolderOf(Mods), "readme.md"), "notes");
        UseLoader(ModsFolder.NeededLoader.ToString());

        var log = Gta6LegacyCopies.Convert(Game, Mods, Keys);

        Assert.Contains("dev:lost: the data of 1 change(s) isn't in the copies any more", string.Join('\n', log));
        string line = Assert.Single(Rpf9Manifest.Find(Mods, "addition")!.Lines);
        var range = Rpf9PayloadRange.Of(line)!;
        Assert.Equal(line[..line.IndexOf('=', StringComparison.Ordinal)], $"add {TopId:X16} 03 - {Rpf9Addition.NameColumn:X16}");
        Assert.Equal(Data(900, 220), ReadAll(Archive).AsSpan((int)range.Offset, 900).ToArray());
        Assert.Equal(range.Offset, Rpf9PayloadRange.Of(Assert.Single(Rpf9Manifest.Find(Mods, "dev:lost")!.Lines))!.Offset);
        Assert.Equal("notes", File.ReadAllText(Path.Combine(Rpf9Manifest.FolderOf(Mods), "readme.md")));
        // (Its line has the game read what the archive itself has there, which was changed in the copy.)
        Assert.Contains(File.ReadAllLines(Path.Combine(Rpf9Manifest.FolderOf(Mods), "95-mine.txt")), text => text.StartsWith("data ", StringComparison.Ordinal));
        Assert.Equal(AsThePluginReads(), ReadAll(Archive));
    }

    [Fact]
    public void EditsThatWaitAreKeptAndOlderOnesGetTheirWay()
    {
        MakeLegacy();
        var edits = Gta6ModsEdits.Load(Mods);
        var waiting = edits[0] with { Data = edits[1].Data, Waits = true, Owner = null, Layer = null };
        // (OpenSix before 0.10 noted neither the way to a file nor what it was.)
        File.WriteAllText(Path.Combine(Mods, Gta6ModsPaths.Edits), Gta6ModsEdits.TextOf([waiting, .. edits.Select(edit => edit with { Path = null, Original = null })]));

        Gta6LegacyCopies.Convert(Game, Mods, Keys);

        var after = Gta6ModsEdits.Load(Mods);
        Assert.Equal(Gta6ModsEdits.TextOf([waiting]), Gta6ModsEdits.TextOf(after.Where(edit => edit.Waits)));
        Assert.Equal(edits.Select(edit => (edit.Path, Convert.ToHexString(SHA256.HashData(Extract(edit.Location))))), after.Take(edits.Count).Select(edit => (edit.Path, edit.Original)));
        Assert.DoesNotContain(waiting.Line, Rpf9Manifest.AllLines(Mods));
    }

    [Fact]
    public void AListThatNothingChangesInStaysAsItWasWritten()
    {
        MakeGame();
        File.Copy(Own, Archive);
        Directory.CreateDirectory(Rpf9Manifest.FolderOf(Mods));
        string list = Path.Combine(Rpf9Manifest.FolderOf(Mods), "95-mine.txt");
        using (var game = Open(Own, asLoaded: false))
            File.WriteAllText(list, "# my own\n" + game.RedirectTo(game.Entries[3]).ToLine() + "\n");
        string text = File.ReadAllText(list);

        Gta6LegacyCopies.Convert(Game, Mods, Keys);
        Assert.Equal(text, File.ReadAllText(list));
        Assert.False(Rpf9Overlay.Exists(Archive));
    }

    [Fact]
    public void ACopyThatWasMadeSinceIsNotWrittenOver()
    {
        MakeLegacy();
        var before = Tree(Mods);
        Gta6LegacyCopies.Convert(Game, Mods, Keys);
        new ModsFolder(Game).CopyToMods("data.rpf");
        var now = Tree(Mods);

        Assert.Contains("data.rpf", Assert.Throws<InvalidOperationException>(() => Gta6LegacyCopies.GoBack(Game, Mods)).Message);

        Assert.Equal(now, Tree(Mods));
        File.Delete(Archive);
        Gta6LegacyCopies.GoBack(Game, Mods);
        Assert.Equal(before, Tree(Mods));
    }

    // OpenSix before 0.10, used on a folder that has no copies: it makes one, and puts its data where that of others lies without
    // one. The mod loader reads the copy, and leaves the others out.
    void PutCopyOver(params Gta6NewContents[] older)
    {
        File.Copy(Own, Archive);
        var lines = new List<string>();
        foreach (var (location, data, flags, _) in older)
        {
            using var copy = Open(Archive, asLoaded: false);
            using var nested = location.Count == 1 ? null : copy.OpenNested(copy.Entries[location[0]]);
            var stored = Gta6StoredEntry.Of(nested ?? copy, (nested ?? copy).Entries[location[^1]], data, flags);
            lines.Add(stored.AppendTo(Archive, location.Count == 1 ? 0 : copy.Entries[location[0]].Offset).Redirect.ToLine());
        }
        File.WriteAllLines(Path.Combine(Rpf9Manifest.FolderOf(Mods), Rpf9Manifest.FileName(Rpf9ManifestLayer.Packages, Older)), ["# owner " + Older, .. lines]);
    }

    void AssertHas(params (string File, byte[] Data)[] expected)
    {
        var loaded = DataOf(Archive);
        Assert.Equal(expected.Select(x => (x.File, Convert.ToHexString(x.Data))), expected.Select(x => (x.File, loaded[x.File])));
    }

    [Fact]
    public void WhatWasThereBeforeAnOlderOpenSixMadeACopyIsKeptToo()
    {
        MakeGame();
        UseLoader(ModsFolder.NeededLoader.ToString());
        int inner = IndexOfInner();
        byte[] mods = Data(300, 301), mine = Data(5000, 302), nested = Data(90000, 303), older = Data(20000, 304), olderNested = Data(700, 305);
        var stock = DataOf(Own);
        Gta6ModsArchive.Ready(Game, Mods, "data.rpf", Keys);
        Gta6ModsEdits.Replace(Mods, Archive, [new([0], mods), new([inner, 4], nested)], Keys, Package, Rpf9ManifestLayer.Packages);
        Gta6ModsEdits.Replace(Mods, Archive, [new([1], mine)], Keys);
        Assert.Null(Gta6LegacyCopies.PutOver(Mods));
        PutCopyOver(new([2], older), new([inner, 0], olderNested));
        var before = Tree(Mods);

        // Nothing can be changed in between. What is shown is what the game has now.
        string told = Gta6LegacyCopies.PutOver(Mods)!;
        Assert.StartsWith("data.rpf: there is a full copy in the mods folder now", told, StringComparison.Ordinal);
        Assert.Equal(told, Assert.Throws<InvalidOperationException>(() => Gta6ModsEdits.Replace(Mods, Archive, [new([3], mine)], Keys)).Message);
        Assert.Equal(told, Assert.Throws<InvalidOperationException>(() => Gta6ModsEdits.Remove(Mods, [.. Gta6ModsEdits.Users(Mods)])).Message);
        Assert.Equal(before, Tree(Mods));
        AssertHas(("2", older), ($"{inner} 0", olderNested), ("0", Convert.FromHexString(stock["0"])), ("1", Convert.FromHexString(stock["1"])));
        Assert.Empty(Gta6ModsRewind.Validate(Mods, Keys, [Archive]));
        Assert.Equal([Gta6ModsOwners.Describe(Mods, Older)], Gta6LegacyCopies.ModsIn(Game, Mods, Keys, Assert.Single(Gta6LegacyCopies.Find(Game, Mods))));

        Gta6LegacyCopies.Convert(Game, Mods, Keys);

        (string, byte[])[] all = [("0", mods), ("1", mine), ("2", older), ($"{inner} 0", olderNested), ($"{inner} 4", nested)];
        AssertHas(all);
        Assert.Equal(AsThePluginReads(), ReadAll(Archive));
        Assert.Empty(Gta6ModsRewind.Validate(Mods, Keys, [Archive]));
        Assert.DoesNotContain(Gta6ModsEdits.Load(Mods), edit => edit.Waits || edit.Owner == Gta6ModsEdits.LegacyOwner);
        Assert.Null(Gta6LegacyCopies.PutOver(Mods));
        Gta6LegacyCopies.GoBack(Game, Mods);
        Assert.Equal(before, Tree(Mods));

        // Or the copy is deleted: then it is as it was before.
        File.Delete(Archive);
        Rpf9Manifest.Remove(Mods, Older);
        AssertHas(("0", mods), ("1", mine), ($"{inner} 4", nested), ("2", Convert.FromHexString(stock["2"])));
        PutCopyOver(new([2], older), new([inner, 0], olderNested));
        Gta6LegacyCopies.Convert(Game, Mods, Keys);
        AssertHas(all);
        Gta6ModsEdits.RemoveOwner(Mods, Package, Keys);
        AssertHas(("0", Convert.FromHexString(stock["0"])), ("1", mine), ("2", older));
        Gta6ModsEdits.Remove(Mods, [.. Gta6ModsEdits.Users(Mods)]);
        Rpf9Manifest.Remove(Mods, Older);
        Assert.Equal(stock, DataOf(Archive));
    }

    // Two owners' lines for data of the same size at the same place are the same text, and don't mean the same.
    [Fact]
    public void LinesThatReadTheSameAreToldApart()
    {
        MakeGame();
        UseLoader(ModsFolder.NeededLoader.ToString());
        byte[] mine = Data(300, 311), older = Data(300, 312);
        Gta6ModsArchive.Ready(Game, Mods, "data.rpf", Keys);
        string line = Gta6ModsEdits.Replace(Mods, Archive, [new([0], mine)], Keys).Single().Line;
        PutCopyOver(new Gta6NewContents([0], older));
        Assert.Equal(line, Assert.Single(Rpf9Manifest.Find(Mods, Older)!.Lines));

        Gta6LegacyCopies.Convert(Game, Mods, Keys);

        AssertHas(("0", mine));
        Assert.Equal(line, Assert.Single(Gta6ModsEdits.Load(Mods)).Line);
        Assert.NotEqual(line, Assert.Single(Rpf9Manifest.Find(Mods, Older)!.Lines));
        Gta6ModsEdits.Remove(Mods, [.. Gta6ModsEdits.Users(Mods)]);
        AssertHas(("0", older));
    }

    // OpenSix before 0.10 writes the list of the user's changes from its records with each that it makes, all of them as if they were
    // in the copy, and leaves out of the records what it doesn't know: that one waits, for example.
    void ReplaceAsBefore(int[] location, byte[] data, ulong? flags = null)
    {
        if (!File.Exists(Archive))
            PutCopyOver();
        Gta6ModsEdit made;
        using (var copy = Open(Archive, asLoaded: false))
        {
            using var nested = location.Length == 1 ? null : copy.OpenNested(copy.Entries[location[0]]);
            var archive = nested ?? copy;
            string file = Path.Combine(Gta6ModsEdits.DataFolder, $"{Guid.NewGuid():N}.bin");
            Directory.CreateDirectory(Path.Combine(Mods, Gta6ModsEdits.DataFolder));
            File.WriteAllBytes(Path.Combine(Mods, file), data);
            var (redirect, at) = Gta6StoredEntry.Of(archive, archive.Entries[location[^1]], data, flags).AppendTo(Archive, location.Length == 1 ? 0 : copy.Entries[location[0]].Offset);
            made = new("data.rpf", location, archive.Entries[location[^1]].Path, file, flags, at, redirect.ToLine());
        }
        List<Gta6ModsEdit> edits = [.. Gta6ModsEdits.Load(Mods).Where(edit => edit.Owner != null || !edit.Location.SequenceEqual(location)), made];
        edits = [.. edits.Select(edit => new Gta6ModsEdit(edit.Archive, edit.Location, edit.Name, edit.Data, edit.Flags, edit.At, edit.Line, edit.Kind, edit.Owner, edit.Layer))];
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(Mods, Gta6ModsPaths.Edits))!);
        File.WriteAllText(Path.Combine(Mods, Gta6ModsPaths.Edits), Gta6ModsEdits.TextOf(edits));
        Gta6ModsEdits.DeleteUnused(Mods, edits);
        File.WriteAllLines(Path.Combine(Rpf9Manifest.FolderOf(Mods), Rpf9Manifest.FileName(Rpf9ManifestLayer.Edits, Gta6ModsEdits.Owner)),
            ["# owner " + Gta6ModsEdits.Owner, .. edits.Where(edit => edit.Owner == null).Select(edit => edit.Line)]);
    }

    [Fact]
    public void OnesOwnChangesAreToldApartByWhatIsInThem()
    {
        MakeGame();
        UseLoader(ModsFolder.NeededLoader.ToString());
        int inner = IndexOfInner(), resource = 8;
        var stock = DataOf(Own);
        byte[][] first = [Data(300, 341), Data(0x68000, 342), Data(90000, 343)], later = [Data(5000, 344), Data(0x68000, 345), Data(200, 346)];
        Gta6ModsArchive.Ready(Game, Mods, "data.rpf", Keys);
        Gta6ModsEdits.Replace(Mods, Archive, [new([0], first[0]), new([resource + 1], first[1], GrownPages), new([inner, 4], first[2])], Keys);
        // (Two wait since an update: the file of one is no longer in the game, that of the other is somewhere else in it.)
        var made = Gta6ModsEdits.Load(Mods);
        Gta6ModsEdits.Replace(Mods, Archive, [new([3], first[0]), new([5], first[2])], Keys);
        // (What their lines have there now is nothing of anybody's, or of the game's.)
        long end = Rpf9Redirect.DataEnd(Own);
        var waiting = Gta6ModsEdits.Load(Mods).Where(edit => edit.Location is [3] or [5]).Zip(new[] { (Location: new[] { inner, 500 }, Place: end + 0x1010), ([6], end - 0x20000) }, (edit, now) => edit with
        {
            Location = now.Location, Line = Rpf9PayloadRange.WithOffset(edit.Line, now.Place), Waits = true,
        }).ToList();
        File.WriteAllText(Path.Combine(Mods, Gta6ModsPaths.Edits), Gta6ModsEdits.TextOf([.. made, .. waiting]));

        ReplaceAsBefore([3], later[0]);
        ReplaceAsBefore([inner, resource], later[1], GrownPages);
        ReplaceAsBefore([inner, 4], later[2]);

        // The game reads the wrong data for the first now.
        Assert.NotEqual(Convert.ToHexString(first[0]), DataOf(Archive)["0"]);
        Assert.Contains("data.rpf: there is a full copy", Assert.Throws<InvalidOperationException>(() => Gta6ModsEdits.Replace(Mods, Archive, [new([1], first[0])], Keys)).Message);
        var before = Tree(Mods);
        var log = Gta6LegacyCopies.Convert(Game, Mods, Keys);

        (string, byte[])[] all = [("0", first[0]), ($"{resource + 1}", first[1]), ("3", later[0]), ($"{inner} {resource}", later[1]), ($"{inner} 4", later[2])];
        AssertHas(all);
        Assert.Empty(Gta6ModsRewind.Validate(Mods, Keys, [Archive]));
        Assert.Equal((stock["5"], stock["6"]), (DataOf(Archive)["5"], DataOf(Archive)["6"]));
        Assert.Equal(waiting.Select(edit => edit.Data), Gta6ModsEdits.Load(Mods).Where(edit => edit.Waits).Select(edit => edit.Data));
        Assert.Contains(log, line => line.StartsWith("data.rpf: 2 file(s) that were changed before aren't in the copy", StringComparison.Ordinal));
        Gta6LegacyCopies.GoBack(Game, Mods);
        Assert.Equal(before, Tree(Mods));
        Gta6LegacyCopies.Convert(Game, Mods, Keys);
        Gta6ModsEdits.Replace(Mods, Archive, [new([1], later[2])], Keys);
        AssertHas([.. all, ("1", later[2])]);
        Assert.Equal(AsThePluginReads(), ReadAll(Archive));
        Gta6ModsEdits.Remove(Mods, [.. Gta6ModsEdits.Users(Mods)]);
        Assert.Equal(stock, DataOf(Archive));
    }

    // (What is compared to tell them apart is what they were given as, for a file of any kind.)
    [Fact]
    public void OnesOwnChangesOfEveryKindInACopyStay()
    {
        MakeGame();
        UseLoader(ModsFolder.NeededLoader.ToString());
        File.Copy(Own, Archive);
        Directory.CreateDirectory(Rpf9Manifest.FolderOf(Mods));
        int inner = IndexOfInner();
        var given = Enumerable.Range(0, 10).SelectMany(i => new[] { (Location: new[] { i < inner ? i : i + 1 }, IsResource: i >= 8), ([inner, i], i >= 8) })
            .Select((file, i) => (file.Location, Data: Data(file.IsResource ? 0x68000 : 1000 + i, 350 + i), Flags: file.IsResource ? GrownPages : (ulong?)null)).ToList();
        foreach (var (location, data, flags) in given)
            ReplaceAsBefore(location, data, flags);

        Gta6LegacyCopies.Convert(Game, Mods, Keys);

        AssertHas([.. given.Select(file => (string.Join(' ', file.Location), file.Data))]);
        Assert.Equal(given.Count, Gta6ModsEdits.Users(Mods).Count(edit => !edit.Waits));
    }

    // What was changed inside the copy is the later change of a file that was changed below the mods before.
    [Fact]
    public void TheLaterChangeBelowTheModsCounts()
    {
        MakeGame();
        UseLoader(ModsFolder.NeededLoader.ToString());
        byte[] first = Data(400, 321), other = Data(500, 322);
        Gta6ModsArchive.Ready(Game, Mods, "data.rpf", Keys);
        Gta6ModsEdits.Replace(Mods, Archive, [new([0], first), new([2], other)], Keys, Gta6ModsEdits.LegacyOwner, Rpf9ManifestLayer.Base);
        byte[] changed = Build(TopId, [EveryKindChanged("top")[0], .. EveryKind("top").Skip(1), Nested("inner", NestedId, EveryKind("nested"))]);
        File.WriteAllBytes(Archive, changed);
        string now = DataOf(Archive, asLoaded: false)["0"];
        var before = Tree(Mods);

        Gta6LegacyCopies.Convert(Game, Mods, Keys);

        AssertHas(("0", Convert.FromHexString(now)), ("2", other));
        Assert.Equal(["0", "2"], Gta6ModsEdits.Users(Mods).Select(edit => string.Join(' ', edit.Location)).Order());
        // (The earlier one is kept for as long as there is a way back.)
        Gta6LegacyCopies.GoBack(Game, Mods);
        Assert.Equal(before, Tree(Mods));
        Gta6LegacyCopies.Convert(Game, Mods, Keys);
        Gta6ModsEdits.Replace(Mods, Archive, [new([3], first)], Keys);
        AssertHas(("0", Convert.FromHexString(now)), ("2", other), ("3", first));
        Assert.Equal(AsThePluginReads(), ReadAll(Archive));
        Assert.Equal(3, Directory.GetFiles(Path.Combine(Mods, Gta6ModsEdits.DataFolder)).Length);
    }

    [Fact]
    public void ACopyThatCantBeConvertedDoesntMixUpWhatWasThereBefore()
    {
        MakeGame();
        UseLoader(ModsFolder.NeededLoader.ToString());
        byte[] mine = Data(300, 331);
        Gta6ModsArchive.Ready(Game, Mods, "data.rpf", Keys);
        Gta6ModsEdits.Replace(Mods, Archive, [new([0], mine)], Keys);
        PutCopyOver(new Gta6NewContents([2], Data(600, 332)));
        // (Another copy, which could be.)
        File.WriteAllBytes(Path.Combine(Game, "other.rpf"), Build(OtherId, EveryKind("other")));
        File.WriteAllBytes(Path.Combine(Mods, "other.rpf"), Build(OtherId, EveryKindChanged("other")));
        using (var damaged = new FileStream(Archive, FileMode.Open, FileAccess.Write))
            damaged.SetLength(new FileInfo(Own).Length - 1);
        var before = Tree(Mods);

        string why = Assert.Throws<InvalidOperationException>(() => Gta6LegacyCopies.Convert(Game, Mods, Keys)).Message;

        Assert.StartsWith("data.rpf stays a Legacy copy: it is damaged or incomplete. To do without it, delete it.", why, StringComparison.Ordinal);
        Assert.EndsWith("nothing can be converted until then.", why, StringComparison.Ordinal);
        Assert.Equal(before, Tree(Mods));
        File.Delete(Archive);
        Gta6LegacyCopies.Convert(Game, Mods, Keys);
        AssertHas(("0", mine));
    }

    // (A copy that somebody made anew, for example.)
    [Fact]
    public void OnesOwnChangesThatACopyHasLostWaitToBePutInAgain()
    {
        MakeLegacy();
        var mine = Gta6ModsEdits.Load(Mods).Where(edit => edit.Owner == null).ToDictionary(edit => string.Join(' ', edit.Location), edit => Convert.ToHexString(File.ReadAllBytes(Path.Combine(Mods, edit.Data))));
        File.Copy(Own, Archive, overwrite: true);

        var log = Gta6LegacyCopies.Convert(Game, Mods, Keys);

        Assert.Contains(log, line => line.StartsWith("data.rpf: 2 file(s) that were changed before aren't in the copy, and wait to be put in again: ", StringComparison.Ordinal));
        Assert.Contains("a mod package: the data of 4 change(s) isn't in the copies any more, so they are left out. Install that again.", log);
        Assert.All(Gta6ModsEdits.Load(Mods), edit => Assert.True(edit.Waits));
        Assert.Empty(Rpf9Manifest.AllLines(Mods));
        Assert.Equal(6, Gta6GameUpdate.PutBack(Game, Mods, Keys).Files.PutIn.Count);
        var loaded = DataOf(Archive);
        Assert.All(mine, file => Assert.Equal(file.Value, loaded[file.Key]));
    }

    [Fact]
    public void ThereIsNoGoingBackOnceSomethingChanged()
    {
        MakeLegacy();
        var before = Tree(Mods);
        Gta6LegacyCopies.Convert(Game, Mods, Keys);
        var edit = Gta6ModsEdits.Replace(Mods, Archive, [3], Data(800, 230), Keys);
        Assert.Contains("know nothing of that", Assert.Throws<InvalidOperationException>(() => Gta6LegacyCopies.GoBack(Game, Mods)).Message);
        Gta6ModsEdits.Remove(Mods, edit);
        MakeGame(version: 2);
        Assert.Contains("a game update?", Assert.Throws<InvalidOperationException>(() => Gta6LegacyCopies.GoBack(Game, Mods)).Message);
        MakeGame();
        string kept = Path.Combine(root, "kept");
        File.Move(Path.Combine(Mods, Gta6ModsPaths.Legacy, Gta6ModsPaths.Edits), kept);
        Assert.Contains("are gone", Assert.Throws<InvalidOperationException>(() => Gta6LegacyCopies.GoBack(Game, Mods)).Message);
        File.Move(kept, Path.Combine(Mods, Gta6ModsPaths.Legacy, Gta6ModsPaths.Edits));
        Gta6LegacyCopies.GoBack(Game, Mods);
        Assert.Equal(before, Tree(Mods));
    }
}
