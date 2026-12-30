using System.Security.Cryptography;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Mods;
using static OpenSix.Core.Tests.Rpf9SyntheticArchive;

namespace OpenSix.Core.Tests;

/// <summary>Files of the game's archives changed without copies of those (<see cref="Gta6ModsArchive"/>, <see cref="Gta6ModsEdits"/>).</summary>
public sealed class Gta6ModsArchiveTests : Gta6MadeUpGame
{
    public static IEnumerable<object[]> EveryFile => from kind in new[] { "plain", "deflated", "chunked", "stored", "resource" } from secret in new[] { "", " secret" }
        from nested in new[] { false, true } select new object[] { kind + secret, nested };

    [Theory]
    [MemberData(nameof(EveryFile))]
    public void AFileOfEveryKindIsReplacedByABiggerOneAndRestored(string name, bool nested)
    {
        byte[] stock = MakeGame();
        var before = Contents(Path.Combine(Game, "data.rpf"), asLoaded: false);
        string archive = Gta6ModsArchive.Ready(Game, Mods, "data.rpf", Keys);
        Assert.Equal(Archive, archive);
        int[] location;
        using (var game = Open(Path.Combine(Game, "data.rpf"), asLoaded: false))
        {
            int inner = IndexOf(game, "inner");
            using var holder = game.OpenNested(game.Entries[inner]);
            location = nested ? [inner, IndexOf(holder, "nested/" + name)] : [IndexOf(game, "top/" + name)];
        }
        bool isResource = name.StartsWith("resource", StringComparison.Ordinal);
        byte[] bigger = Data(isResource ? 0x68000 : 400_001, 77);

        var edit = Gta6ModsEdits.Replace(Mods, archive, location, bigger, Keys, isResource ? GrownPages : null);

        string changed = string.Join(' ', location);
        var after = Contents(archive, asLoaded: true);
        Assert.Equal((Convert.ToHexString(bigger), "edits"), after[changed]);
        using (var loaded = Open(archive, asLoaded: true))
        using (var holder = nested ? loaded.OpenNested(loaded.Entries[location[0]]) : null)
        {
            var inside = holder ?? loaded;
            var entry = inside.Entries[location[^1]];
            Assert.Equal(before[changed].Data, Convert.ToHexString(inside.Extract(entry.Original!)));
            Assert.Equal((entry.Path, entry.IsNamed), (entry.Original!.Path, entry.Original.IsNamed));
            Assert.All(inside.Entries.Where(other => other != entry), other => Assert.Null(other.Original));
        }
        after[changed] = before[changed];
        Assert.Equal(before, after);
        // Installers see the game's own, so that a change they make doesn't take the user's with it.
        Assert.Equal(before, Contents(archive, asLoaded: false));
        Assert.Equal(AsThePluginReads(), ReadAll(archive));
        Assert.Equal(stock, File.ReadAllBytes(Path.Combine(Game, "data.rpf")));
        Assert.False(File.Exists(archive));
        Assert.Equal(nested ? $"0x{Rpf9Names.Hash("inner"):X16}/0x{Rpf9Names.Hash("nested/" + name):X16}" : $"0x{Rpf9Names.Hash("top/" + name):X16}", edit.Path);
        Assert.Equal(before[changed].Data, Convert.ToHexString(Extract(location)));
        Assert.Equal(Convert.ToHexString(SHA256.HashData(Extract(location))), edit.Original);

        Gta6ModsEdits.Remove(Mods, edit);

        Assert.Equal(before, Contents(archive, asLoaded: true));
        Assert.Equal(stock, ReadAll(archive));
        Assert.Empty(Gta6ModsEdits.Load(Mods));
        Assert.Empty(Rpf9Manifest.Read(Mods));
        Assert.Empty(Directory.GetFiles(Path.Combine(Mods, Rpf9Overlay.PieceFolder)));
        Assert.Empty(Directory.GetFiles(Path.Combine(Mods, Gta6ModsEdits.DataFolder)));
    }

    [Fact]
    public void TheMadeUpArchiveHasEveryKindOfFile()
    {
        MakeGame();
        using var game = Open(Path.Combine(Game, "data.rpf"), asLoaded: false);
        using var nested = game.OpenNested(game.Entries[IndexOf(game, "inner")]);
        Assert.Equal((11, 10), (game.Entries.Count, nested.Entries.Count));
        foreach (var (archive, folder) in new[] { (game, "top"), (nested, "nested") })
            foreach (var (name, compression, chunks) in new[] { ("plain", Rpf9Compression.None, false), ("deflated", Rpf9Compression.Deflate, false), ("chunked", Rpf9Compression.Zlib, true),
                ("stored", Rpf9Compression.None, true), ("resource", Rpf9Compression.Zlib, true) })
                foreach (bool secret in new[] { false, true })
                {
                    var entry = archive.Entries[IndexOf(archive, $"{folder}/{name}{(secret ? " secret" : "")}")];
                    Assert.Equal((name, compression, chunks, secret, name == "resource"),
                        (name, entry.Compression, archive.TablePlace(entry).ChunkRowAt >= 0, entry.IsEncrypted, entry.IsResource));
                }
    }

    // An archive in the game's that is too far from its end for the records of its resources: read a second time, behind the
    // room for mods' data.
    [Fact]
    public void AFarArchiveIsReadAtASecondPlaceWhenItsFilesChange()
    {
        const long reach = 0x60000, room = 0x8000;
        byte[] stock = Build(TopId, [Nested("far", FarId, EveryKind("far")), Plain("filler", Data(0x60000, 20)), Nested("near", NestedId, EveryKind("near"))]);
        File.WriteAllBytes(Path.Combine(Game, "data.rpf"), stock);
        var before = Contents(Path.Combine(Game, "data.rpf"), asLoaded: false);
        string archive = Rpf9Overlay.Begin(Mods, "data.rpf", Path.Combine(Game, "data.rpf"), Keys, reach, room);
        Assert.Equal(before, Contents(archive, asLoaded: true));
        int far, near, file;
        long farAt;
        using (var game = Open(Path.Combine(Game, "data.rpf"), asLoaded: false))
        {
            (far, near) = (IndexOf(game, "far"), IndexOf(game, "near"));
            farAt = game.Entries[far].Offset;
            using var holder = game.OpenNested(game.Entries[far]);
            file = IndexOf(holder, "far/resource");
        }
        Assert.Equal((0, 2), (far, near));

        byte[] bigger = Data(0x68000, 21);
        var edit = Gta6ModsEdits.Replace(Mods, archive, [far, file], bigger, Keys, GrownPages);
        var other = Gta6ModsEdits.Replace(Mods, archive, [near, file], bigger, Keys, GrownPages);

        var after = Contents(archive, asLoaded: true);
        Assert.Equal((Convert.ToHexString(bigger), "edits"), after[$"{far} {file}"]);
        Assert.Equal((Convert.ToHexString(bigger), "edits"), after[$"{near} {file}"]);
        (after[$"{far} {file}"], after[$"{near} {file}"]) = (before[$"{far} {file}"], before[$"{near} {file}"]);
        Assert.Equal(before, after);
        Assert.Equal(AsThePluginReads(), ReadAll(archive));
        // The list has the game read the archive there, and the records of its files count from there. Nobody else sees that line.
        Assert.Equal([edit.Line, other.Line], Rpf9Manifest.AllLines(Mods));
        string moved = Assert.Single(File.ReadAllLines(Rpf9Manifest.Find(Mods, "edits")!.Path), line => line.StartsWith($"redirect {TopId:X16}", StringComparison.Ordinal));
        var place = Rpf9PayloadRange.Of(moved)!;
        Assert.InRange(place.Offset, Rpf9Redirect.DataEnd(Path.Combine(Game, "data.rpf")) + room, long.MaxValue);
        Assert.Equal(stock.AsSpan((int)farAt, (int)place.Length).ToArray(), ReadAll(archive).AsSpan((int)place.Offset, (int)place.Length).ToArray());
        var range = Rpf9PayloadRange.Of(edit.Line)!;
        Assert.Equal(edit.At, place.Offset + range.Offset);
        Assert.InRange(range.Offset, place.Length, reach - 1);
        Assert.Empty(Gta6ModsRewind.Validate(Mods, Keys, [archive]));

        Assert.Throws<ArgumentException>(() => Rpf9Overlay.Append(archive, bigger, farAt, reach));
        Assert.Contains("mods fill the room", Assert.Throws<InvalidOperationException>(() => Rpf9Overlay.Append(archive, new byte[reach], place.Offset, reach)).Message, StringComparison.OrdinalIgnoreCase);
        // A real copy can't hold it, as its data goes to the end.
        Assert.Throws<NotSupportedException>(() => Rpf9Overlay.WriteCopy(archive));
        Gta6ModsEdits.Remove(Mods, edit);
        Assert.Equal((Convert.ToHexString(bigger), "edits"), Contents(archive, asLoaded: true)[$"{near} {file}"]);
        Rpf9Overlay.WriteCopy(archive);
        Assert.True(File.Exists(archive));
        after = Contents(archive, asLoaded: true);
        Assert.Equal((Convert.ToHexString(bigger), "edits"), after[$"{near} {file}"]);
        after[$"{near} {file}"] = before[$"{near} {file}"];
        Assert.Equal(before, after);
    }

    [Fact]
    public void TheUsersChangeOfAFileWinsAndAModsShowsOnceItIsRestored()
    {
        MakeGame();
        var stock = Contents(Path.Combine(Game, "data.rpf"), asLoaded: false);
        string archive = Gta6ModsArchive.Ready(Game, Mods, "data.rpf", Keys);
        byte[] mine = Data(900, 30), mods = Data(800, 31), kept = Data(700, 32);
        var own = Gta6ModsEdits.Replace(Mods, archive, [0], mine, Keys);
        Gta6ModsEdits.Replace(Mods, archive, [0], mods, Keys, owner: "package:test", layer: Rpf9ManifestLayer.Packages);
        // What was changed inside a Legacy copy counts as the archive's own: installers build on it.
        var legacy = Gta6ModsEdits.Replace(Mods, archive, [0], kept, Keys, owner: Gta6ModsEdits.LegacyOwner, layer: Rpf9ManifestLayer.Base);

        (string, string?) Loaded() => Contents(archive, asLoaded: true)["0"];
        (string, string?) Own() => Contents(archive, asLoaded: false)["0"];
        Assert.Equal((Convert.ToHexString(mine), "edits"), Loaded());
        Assert.Equal((Convert.ToHexString(kept), "legacy"), Own());
        Assert.Equal([own, legacy], Gta6ModsEdits.Users(Mods, archive, [0]), (a, b) => a!.Data == b!.Data);
        Assert.All(Gta6ModsEdits.Load(Mods), edit => Assert.Equal(own.Original, edit.Original));
        Assert.Equal("you", Gta6ModsOwners.Describe(Mods, "legacy"));

        Gta6ModsEdits.Remove(Mods, own);
        Assert.Equal((Convert.ToHexString(mods), "package:test"), Loaded());
        Gta6ModsEdits.RemoveOwner(Mods, "package:test", Keys);
        Assert.Equal((Convert.ToHexString(kept), "legacy"), Loaded());
        Gta6ModsEdits.Remove(Mods, legacy);
        Assert.Equal(stock["0"], Loaded());
        Assert.Equal(stock["0"], Own());
    }

    [Fact]
    public void ManyFilesGoInAtOnceOrNoneOfThem()
    {
        MakeGame();
        string archive = Gta6ModsArchive.Ready(Game, Mods, "data.rpf", Keys);
        int inner;
        using (var game = Open(archive, asLoaded: false))
            inner = IndexOf(game, "inner");
        List<Gta6NewContents> contents = [new([0], Data(500, 40)), new([inner, 0], Data(600, 41)), new([1], Data(700, 42)), new([inner, 1], Data(800, 43))];

        // (A resource has the size that its page flags say.)
        Assert.Throws<InvalidDataException>(() => Gta6ModsEdits.Replace(Mods, archive, [.. contents, new([inner, 8], Data(100, 44))], Keys));
        Assert.Empty(Gta6ModsEdits.Load(Mods));
        Assert.Empty(Rpf9Manifest.Read(Mods));
        Assert.False(Directory.Exists(Path.Combine(Mods, Rpf9Overlay.PieceFolder)));

        var edits = Gta6ModsEdits.Replace(Mods, archive, contents, Keys);
        Assert.Equal(contents.Select(content => content.Location), edits.Select(edit => edit.Location));
        var loaded = Contents(archive, asLoaded: true);
        Assert.Equal(contents.Select(content => (Convert.ToHexString(content.Data), (string?)"edits")), contents.Select(content => loaded[string.Join(' ', content.Location)]));

        // One of them anew, then all but that one out again.
        var again = Gta6ModsEdits.Replace(Mods, archive, [0], Data(900, 45), Keys);
        Assert.Equal(4, Gta6ModsEdits.Load(Mods).Count);
        Gta6ModsEdits.Remove(Mods, [.. edits.Skip(1)]);
        Assert.Equal(again.Line, Assert.Single(Rpf9Manifest.AllLines(Mods)));
        Assert.Single(Directory.GetFiles(Path.Combine(Mods, Rpf9Overlay.PieceFolder)));
    }

    // Also when the new one is as long as the old: no old data is taken for the new version's.
    [Fact]
    public void AfterAGameUpdateTheArchiveShowsItsOwnFiles()
    {
        MakeGame();
        string archive = Gta6ModsArchive.Ready(Game, Mods, "data.rpf", Keys);
        var edit = Gta6ModsEdits.Replace(Mods, archive, [0], Data(500, 50), Keys);
        Gta6ModsEdits.Replace(Mods, archive, [1], Data(500, 51), Keys, owner: Gta6ModsEdits.LegacyOwner, layer: Rpf9ManifestLayer.Base);
        Assert.Empty(Rpf9Overlay.Problems(archive));

        byte[] updated = MakeGame(version: 2);
        var stock = Contents(Path.Combine(Game, "data.rpf"), asLoaded: false);
        Assert.Equal(stock, Contents(archive, asLoaded: true));
        Assert.Equal(stock, Contents(archive, asLoaded: false));
        Assert.Contains("a game update?", Assert.Single(Rpf9Overlay.Problems(archive)));

        Gta6ModsArchive.Ready(Game, Mods, "data.rpf", Keys);
        Assert.Equal(updated, ReadAll(archive));
        Assert.Empty(Rpf9Overlay.Problems(archive));
        Assert.Empty(Rpf9Manifest.Read(Mods));
        Assert.Equal([true, true], Gta6ModsEdits.Users(Mods).Select(each => each.Waits));
        // The same file given anew takes the place of the one that waited.
        var again = Gta6ModsEdits.Replace(Mods, archive, edit.Location, Data(500, 52), Keys);
        Assert.Equal((Convert.ToHexString(Data(500, 52)), "edits"), Contents(archive, asLoaded: true)["0"]);
        Assert.Equal(AsThePluginReads(), ReadAll(archive));
        Assert.Equal([(true, Gta6ModsEdits.LegacyOwner), (false, null)], Gta6ModsEdits.Load(Mods).Select(each => (each.Waits, each.Owner)));
        Gta6ModsEdits.Remove(Mods, [.. Gta6ModsEdits.Load(Mods).Where(each => each.Waits)]);
        Assert.Equal(again.Data, Assert.Single(Gta6ModsEdits.Load(Mods)).Data);
        Assert.Equal(Data(500, 52), File.ReadAllBytes(Assert.Single(Directory.GetFiles(Path.Combine(Mods, Gta6ModsEdits.DataFolder)))));
    }

    [Fact]
    public void AMovedGameFolderTakesItsChangesAlong()
    {
        byte[] stock = MakeGame();
        string archive = Gta6ModsArchive.Ready(Game, Mods, "data.rpf", Keys);
        byte[] changed = Data(5000, 1);
        Gta6ModsEdits.Replace(Mods, archive, [0], changed, Keys);

        string moved = Path.Combine(root, "elsewhere", "game");
        Directory.CreateDirectory(Path.GetDirectoryName(moved)!);
        Directory.Move(Game, moved);

        archive = Path.Combine(moved, "mods", "data.rpf");
        Assert.Equal((Convert.ToHexString(changed), "edits"), Contents(archive, asLoaded: true)["0"]);
        Assert.Empty(Rpf9Overlay.Problems(archive));
        // Another archive that is where this one was is no concern of it.
        Directory.CreateDirectory(Game);
        File.WriteAllBytes(Path.Combine(Game, "data.rpf"), new byte[stock.Length]);
        Gta6ModsEdits.Replace(Path.Combine(moved, "mods"), archive, [1], changed, Keys);
        Assert.Equal((Convert.ToHexString(changed), "edits"), Contents(archive, asLoaded: true)["1"]);
        Gta6ModsEdits.Remove(Path.Combine(moved, "mods"), [.. Gta6ModsEdits.Load(Path.Combine(moved, "mods"))]);
        Assert.Equal(stock, ReadAll(archive));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("0.9.1")]
    public void AnOldLoaderOrNoneReadsOnlyLegacyCopies(string? version)
    {
        MakeGame();
        Gta6TestLoader.Put(Mods, Path.Combine(root, "runner"), version);
        var error = Assert.Throws<Gta6LoaderException>(() => Gta6ModsArchive.Ready(Game, Mods, "data.rpf", Keys));
        Assert.Contains($"mod loader {ModsFolder.NeededLoader}", error.Message);
        Assert.Contains(version ?? "none is installed", error.Message);
        Assert.False(Rpf9Overlay.Exists(Archive));

        File.Copy(Path.Combine(Game, "data.rpf"), Archive);
        Assert.Equal(Archive, Gta6ModsArchive.Ready(Game, Mods, "data.rpf", Keys));
        Gta6ModsEdits.Replace(Mods, Archive, [0], Data(500, 60), Keys);

        Assert.False(Rpf9Overlay.IsDirect(Archive));
        Assert.Equal((Convert.ToHexString(Data(500, 60)), "edits"), Contents(Archive, asLoaded: true)["0"]);
        Assert.DoesNotContain(File.ReadAllLines(Rpf9Manifest.Find(Mods, "edits")!.Path), line => line.StartsWith("data ", StringComparison.Ordinal));
        Assert.NotNull(Gta6ModsArchive.Problem(Mods, "data.rpf", "packs.rpf"));
        Assert.Null(Gta6ModsArchive.Problem(Mods, "data.rpf"));
    }

    // OpenSix before 0.10 also added to the game's own archives, on request.
    [Fact]
    public void AChangeAnOlderOpenSixMadeInTheGamesOwnArchiveIsShownAndReplaced()
    {
        MakeGame();
        File.WriteAllBytes(Path.Combine(Game, "packs.rpf"), []);
        string own = Path.Combine(Game, "data.rpf");
        var stock = Contents(own, asLoaded: false);
        Gta6StoredEntry stored;
        using (var game = Open(own, asLoaded: false))
            stored = Gta6StoredEntry.Of(game, game.Entries[0], Data(500, 70));
        var (redirect, at) = stored.AppendTo(own, 0);
        Directory.CreateDirectory(Path.Combine(Mods, Path.GetDirectoryName(Gta6ModsEdits.ListName)!));
        File.WriteAllText(Path.Combine(Mods, Gta6ModsEdits.ListName),
            $$"""[{ "archive": "..\\data.rpf", "location": [0], "name": "plain", "data": "opensix\\edits\\gone.bin", "flags": null, "at": {{at}}, "line": "{{redirect.ToLine()}}" }]""");
        Gta6ModsEdits.WriteManifest(Mods);

        (string, string?) Loaded()
        {
            using var archive = Gta6ModsArchive.Open(own, Keys);
            return (Convert.ToHexString(archive.Extract(archive.Entries[0])), archive.Entries[0].ChangedBy);
        }
        Assert.Equal((Convert.ToHexString(Data(500, 70)), "edits"), Loaded());
        Assert.Equal(stock, Contents(own, asLoaded: false));
        var old = Assert.Single(Gta6ModsEdits.Users(Mods, own, [0]));
        Assert.Equal("data.rpf", Gta6ModsEdits.ArchiveOf(old.Archive));

        // A new one takes its place, and lies in the mods folder.
        long length = new FileInfo(own).Length;
        Gta6ModsEdits.Replace(Mods, Gta6ModsArchive.Ready(Game, Mods, "data.rpf", Keys), [0], Data(600, 71), Keys);
        Assert.Equal("data.rpf", Assert.Single(Gta6ModsEdits.Load(Mods)).Archive);
        Assert.Equal((Convert.ToHexString(Data(600, 71)), "edits"), Loaded());
        Assert.Equal(length, new FileInfo(own).Length);

        Gta6ModsEdits.Remove(Mods, [.. Gta6ModsEdits.Users(Mods, own, [0])]);
        Assert.Equal(stock["0"], Loaded());
    }

    // The game has the files its data lies in open for as long as it runs.
    [Fact]
    public void WhatTheRunningGameStillReadsGoesTheNextTime()
    {
        MakeGame();
        string archive = Gta6ModsArchive.Ready(Game, Mods, "data.rpf", Keys);
        var edit = Gta6ModsEdits.Replace(Mods, archive, [0], Data(500, 80), Keys);
        string piece = Assert.Single(Directory.GetFiles(Path.Combine(Mods, Rpf9Overlay.PieceFolder)));
        using (File.Open(piece, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Gta6ModsEdits.Remove(Mods, edit);
            Assert.True(File.Exists(piece));
            Assert.Empty(Rpf9Manifest.Read(Mods));

            // Put in again before the game has ended.
            edit = Gta6ModsEdits.Replace(Mods, archive, [0], Data(500, 80), Keys);
            Assert.Equal([piece], Directory.GetFiles(Path.Combine(Mods, Rpf9Overlay.PieceFolder)));
            Assert.Equal((Convert.ToHexString(Data(500, 80)), "edits"), Contents(archive, asLoaded: true)["0"]);
            Gta6ModsEdits.Remove(Mods, edit);
        }

        Rpf9Overlay.Collect(Mods);
        Assert.False(File.Exists(piece));
    }

    [Fact]
    public void ACopyThatIsCancelledLeavesNothing()
    {
        MakeGame();
        Gta6ModsEdits.Replace(Mods, Gta6ModsArchive.Ready(Game, Mods, "data.rpf", Keys), [0], Data(500, 90), Keys);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => new ModsFolder(Game).CopyToMods("data.rpf", cancellation: cancelled.Token));

        Assert.Empty(Directory.GetFiles(Mods));
        Assert.True(Rpf9Overlay.IsDirect(Archive));
    }

    [Fact]
    public void PathsAreNamedFromTheGameFolder()
    {
        File.WriteAllBytes(Path.Combine(Game, "packs.rpf"), []);
        Assert.Equal(Game, Gta6ModsArchive.FindGameRoot(Path.Combine(Game, "data.rpf")));
        Assert.Equal(Game, Gta6ModsArchive.FindGameRoot(Path.Combine(Mods, "data", "ttdb", "x.ttpf")));
        Assert.Equal("data.rpf", Gta6ModsArchive.NameOf(Game, "data.rpf"));
        Assert.Equal("data.rpf", Gta6ModsArchive.NameOf(Game, @"mods\data.rpf"));
        Assert.Equal(@"data\ttdb\x.ttpf", Gta6ModsArchive.NameOf(Game, Path.Combine(Mods, "data", "ttdb", "x.ttpf")));
        Assert.Throws<ArgumentException>(() => Gta6ModsArchive.NameOf(Game, Path.Combine(root, "other", "data.rpf")));
        Assert.Null(Gta6ModsArchive.ChangesFor(Path.Combine(Game, "data.rpf")));
    }
}
