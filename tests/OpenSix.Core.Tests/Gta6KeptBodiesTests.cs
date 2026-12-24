using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Port;

namespace OpenSix.Core.Tests;

/// <summary>Vehicle bodies taken over as they are compressed: only when compressing them anew gives the same.</summary>
public sealed class Gta6KeptBodiesTests : IDisposable
{
    const string Nested = "vehicles/cars.rpf";
    const long All = 1L << 30;

    readonly string mods = Directory.CreateTempSubdirectory("opensix-bodies").FullName;
    readonly Rpf9Keys keys = Rpf9ArchiveTests.Synthetic.Value;

    string Levels => Path.Combine(mods, "levels.rpf");
    string Record => Path.Combine(mods, Gta6ModsPaths.VehicleBodies);

    // The first is noise and more than a stream may hold, so it is divided.
    static readonly Dictionary<string, byte[]> Bodies = new() { ["van"] = Body(1, 0x180000, 256), ["van_hi"] = Body(2, 0x30000, 9), ["bike"] = Body(3, 0x12340, 40) };

    static byte[] Body(int seed, int length, int values)
    {
        var random = new Random(seed);
        return [.. Enumerable.Range(0, length).Select(_ => (byte)random.Next(values))];
    }

    public Gta6KeptBodiesTests()
    {
        byte[] nested = Rpf9ArchiveTests.BuildArchive(3, 0x1111, new Rpf9ArchiveTests.Payload(new byte[48], 48, Path: "donor", Chunks: new byte[16]));
        File.WriteAllBytes(Levels, Rpf9ArchiveTests.BuildArchive(3, 0x3333, new Rpf9ArchiveTests.Payload(nested, nested.Length, Path: Nested, Chunks: [])));
        Install(new Dictionary<string, byte[]>(Bodies), out _);
    }

    public void Dispose() => Directory.Delete(mods, recursive: true);

    // As a rebuild does it: the old ones taken out, the room cleared, every body added and listed.
    byte[] Install(Dictionary<string, byte[]> bodies, out string summary, long limit = All)
    {
        var kept = Gta6KeptBodies.Take(mods, keys, Levels, limit);
        using (var rewind = Gta6ModsRewind.Begin(mods, keys, Levels, owner => owner.StartsWith(Gta6VehicleInstaller.OwnerPrefix, StringComparison.Ordinal)))
        {
            using var archives = new Gta6NestedArchives(Levels, keys);
            foreach (var vehicle in bodies.GroupBy(b => b.Key.Split('_')[0]))
                Rpf9Manifest.Write(mods, Rpf9ManifestLayer.Vehicles, Gta6VehicleInstaller.OwnerPrefix + vehicle.Key, [],
                    [.. vehicle.Select(b => Add(archives, b.Key, b.Value, kept.Chain(b.Key, b.Value, (ulong)b.Value.Length)))]);
            kept.Write(mods);
            rewind.Finish();
        }
        summary = kept.Summary;
        return File.ReadAllBytes(Levels);
    }

    // (The archive's only entry is a file, whose record a resource like the game's bodies has not.)
    static Rpf9Addition Add(Gta6NestedArchives archives, string name, byte[] data, (byte[], List<(long, long)>) chain)
    {
        var addition = Gta6AddonParts.AddEntry(archives, Nested, a => a.Entries[0], name, chain, (ulong)data.Length, 111);
        return addition with { Rows = [.. addition.Rows.Where(row => row.Column != Rpf9Addition.FileColumn)] };
    }

    // What an install without a record makes: every body compressed.
    (byte[] Levels, List<string> Lines) Anew(Dictionary<string, byte[]> bodies)
    {
        File.Delete(Record);
        var levels = Install(bodies, out string summary);
        Assert.StartsWith("0 of", summary);
        return (levels, [.. Rpf9Manifest.AllLines(mods)]);
    }

    void Check(Dictionary<string, byte[]> bodies, int reused, long limit = All)
    {
        var levels = Install(bodies, out string summary, limit);
        var lines = Rpf9Manifest.AllLines(mods).ToList();
        string record = File.ReadAllText(Record);
        Assert.StartsWith($"{reused} of {bodies.Count} ", summary);
        var anew = Anew(bodies);
        Assert.Equal(anew.Lines, lines);
        Assert.True(anew.Levels.AsSpan().SequenceEqual(levels));
        Assert.Equal(File.ReadAllText(Record), record);
    }

    [Fact]
    public void UnchangedBodiesAreTakenOver() => Check(new(Bodies), 3);

    [Fact]
    public void AChangedBodyIsCompressedAnew()
    {
        var bike = Bodies["bike"].ToArray();
        bike[^1] ^= 1;
        Check(new(Bodies) { ["bike"] = bike }, 2);
    }

    [Fact]
    public void AVehicleTakenOutLeavesTheOthers() => Check(new() { ["bike"] = Bodies["bike"] }, 1);

    [Fact]
    public void AVehiclePutInFrontMovesTheOthers() => Check(new() { ["a"] = Body(9, 0x20000, 30), ["van"] = Bodies["van"], ["bike"] = Bodies["bike"] }, 2);

    [Fact]
    public void ADamagedBodyIsCompressedAnew()
    {
        string line = Rpf9Manifest.Find(mods, Gta6VehicleInstaller.OwnerPrefix + "bike")!.Lines.Single();
        var range = Rpf9PayloadRange.Of(line)!;
        var bytes = File.ReadAllBytes(Levels);
        bytes[Gta6ModsRewind.NestedStarts(Levels, keys)[range.ArchiveId] + range.Offset + range.Length / 2] ^= 0x40;
        File.WriteAllBytes(Levels, bytes);
        Check(new(Bodies), 2);
    }

    // An older OpenSix installs without touching the record, which then tells of what was there before.
    [Fact]
    public void AfterAnOlderToolTheRecordDoesNoHarm()
    {
        string record = File.ReadAllText(Record);
        Install(new() { ["van"] = Body(7, 0x50000, 90), ["bike"] = Bodies["bike"] }, out _);
        File.WriteAllText(Record, record);
        Check(new(Bodies), 1);
    }

    /// <param name="listed">How many vehicles' lists the ended install still wrote; the next one's data was in the archive already.</param>
    [Theory]
    [InlineData(0, false, 0)]
    [InlineData(1, false, 2)]
    [InlineData(2, false, 3)]
    [InlineData(2, true, 3)]
    public void AfterAnInstallThatWasEndedTheNextIsWhole(int listed, bool recorded, int reused)
    {
        var other = Body(5, 0x4000, 200);
        using (var archives = new Gta6NestedArchives(Levels, keys))
            Rpf9Manifest.Write(mods, Rpf9ManifestLayer.User, "other", [], [Add(archives, "other", other, Gta6AddonParts.Chain(other, (ulong)other.Length))]);
        byte[] Others()
        {
            var range = Rpf9PayloadRange.Of(Rpf9Manifest.Find(mods, "other")!.Lines.Single())!;
            return File.ReadAllBytes(Levels).AsSpan((int)(Gta6ModsRewind.NestedStarts(Levels, keys)[range.ArchiveId] + range.Offset), (int)range.Length).ToArray();
        }
        var before = Others();

        // (Neither finished nor disposed, as when the process ends.)
        var kept = Gta6KeptBodies.Take(mods, keys, Levels, All);
        Gta6ModsRewind.Begin(mods, keys, Levels, owner => owner.StartsWith(Gta6VehicleInstaller.OwnerPrefix, StringComparison.Ordinal));
        using (var archives = new Gta6NestedArchives(Levels, keys))
            foreach (var vehicle in Bodies.GroupBy(b => b.Key.Split('_')[0]).Take(listed + 1))
            {
                var additions = vehicle.Select(b => Add(archives, b.Key, b.Value, kept.Chain(b.Key, b.Value, (ulong)b.Value.Length))).ToList();
                if (listed-- > 0)
                    Rpf9Manifest.Write(mods, Rpf9ManifestLayer.Vehicles, Gta6VehicleInstaller.OwnerPrefix + vehicle.Key, [], additions);
            }
        if (recorded)
            kept.Write(mods);

        Gta6ModsLayout.Prepare(mods);
        Assert.Equal(before, Others());
        Assert.Empty(Gta6ModsRewind.Validate(mods, keys, [Levels]));
        Check(new(Bodies), reused);
        Assert.Equal(before, Others());
    }

    // The page flags say where a body is divided; its bytes alone don't.
    [Fact]
    public void ABodyWithOtherFlagsIsCompressedAnew()
    {
        const ulong early = 0x10000 | 0x2F0000UL << 32, late = 0x2F0000 | 0x10000UL << 32;
        var data = Body(4, 0x300000, 20);
        void Put(ulong flags)
        {
            var kept = Gta6KeptBodies.Take(mods, keys, Levels, All);
            var chain = kept.Chain("bus", data, flags);
            var expected = Gta6AddonParts.Chain(data, flags);
            Assert.Equal(expected.Streams, chain.Streams);
            Assert.True(expected.Chain.AsSpan().SequenceEqual(chain.Chain));
            using var archives = new Gta6NestedArchives(Levels, keys);
            Rpf9Manifest.Write(mods, Rpf9ManifestLayer.Vehicles, Gta6VehicleInstaller.OwnerPrefix + "bus", [], [Add(archives, "bus", data, chain)]);
            kept.Write(mods);
        }
        Assert.NotEqual(Gta6AddonParts.Chain(data, early).Streams, Gta6AddonParts.Chain(data, late).Streams);
        Put(early);
        Put(late);
        Put(late);
    }

    [Fact]
    public void ARecordWithANameTwiceDoesNoHarm()
    {
        string text = File.ReadAllText(Record), line = text.Split('\n').Single(l => l.Contains("\"bike\"")).TrimEnd();
        File.WriteAllText(Record, text.Replace(line, line.TrimEnd(',') + ",\n" + line.Replace("bike", "BIKE")));
        Check(new(Bodies), 3);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("\"\"")]
    [InlineData("\"0123456789ABCDEF\"")]
    public void ARecordWithAnEntryThatSaysNothingDoesNoHarm(string value)
    {
        string text = File.ReadAllText(Record), line = text.Split('\n').Single(l => l.Contains("\"bike\"")).TrimEnd();
        File.WriteAllText(Record, text.Replace(line, $"\"bike\": {value}{(line.EndsWith(',') ? "," : "")}"));
        Check(new(Bodies), 2);
    }

    [Fact]
    public void ARecordOfOtherVehiclesDoesNoHarm()
    {
        File.WriteAllText(Record, File.ReadAllText(Record).Replace("van", "bus").Replace("bike", "boat"));
        Check(new(Bodies), 0);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{ \"rule\": ")]
    public void WithoutAReadableRecordAllAreCompressedAnew(string text)
    {
        File.WriteAllText(Record, text);
        Check(new(Bodies), 0);
    }

    [Fact]
    public void BodiesOfAnotherRuleOrRuntimeAreCompressedAnew()
    {
        string text = File.ReadAllText(Record);
        Assert.Contains(".NET ", text);
        File.WriteAllText(Record, text.Replace(".NET ", ".NET 1"));
        Check(new(Bodies), 0);
    }

    [Fact]
    public void NoMoreThanTheLimitIsHeld() => Check(new(Bodies), 2, limit: 0x100000);
}
