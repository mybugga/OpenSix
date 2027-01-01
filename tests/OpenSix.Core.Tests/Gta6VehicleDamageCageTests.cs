using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Port;

namespace OpenSix.Core.Tests;

/// <summary>A vehicle's damage values: where its cage puts a vertex once its panel is dented (issue 4, 2027-01-01).</summary>
public sealed class Gta6VehicleDamageCageTests
{
    static string Gta6Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    sealed class Gta6GameFactAttribute : FactAttribute
    {
        public Gta6GameFactAttribute()
        {
            if (!File.Exists(Path.Combine(Gta6Folder, "levels.rpf")) || !File.Exists(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName)))
                Skip = "The GTA VI Xbox Series files are not available.";
        }
    }

    // Two boxes side by side along x, sharing four corners; no side square to another, as a donor's.
    static Gta6VehicleDamageCage TwoBoxes()
    {
        var points = new List<Vector3>();
        for (int x = 0; x < 3; x++)
            for (int y = 0; y < 2; y++)
                for (int z = 0; z < 2; z++)
                    points.Add(new Vector3(x * 0.4f + y * 0.05f, y * 0.3f + x * 0.02f, z * 0.1f + x * y * 0.03f));
        return new Gta6VehicleDamageCage([.. points], [0, 1, 2, 3, 4, 5, 6, 7, 4, 5, 6, 7, 8, 9, 10, 11]);
    }

    static byte[] Value(int box, Vector3 at)
    {
        var value = new byte[8];
        BinaryPrimitives.WriteUInt16LittleEndian(value, (ushort)box);
        for (int k = 0; k < 3; k++)
            BinaryPrimitives.WriteUInt16LittleEndian(value.AsSpan(2 + k * 2), (ushort)MathF.Round(at[k] * 65535));
        return value;
    }

    static (int Box, Vector3 At) Parts(byte[] value) => (BinaryPrimitives.ReadUInt16LittleEndian(value), new Vector3(
        BinaryPrimitives.ReadUInt16LittleEndian(value.AsSpan(2)), BinaryPrimitives.ReadUInt16LittleEndian(value.AsSpan(4)), BinaryPrimitives.ReadUInt16LittleEndian(value.AsSpan(6))) / 65535);

    [Fact]
    public void ABoxPutsAVertexBackAtItsOwnPlace()
    {
        var cage = TwoBoxes();
        foreach (var at in new[] { new Vector3(0.2f, 0.7f, 0.4f), new Vector3(0, 1, 0.5f), new Vector3(0.99f, 0.01f, 1), Vector3.Zero, Vector3.One })
            for (int box = 0; box < 2; box++)
            {
                var point = cage.Place(box, at);
                var (found, off) = cage.Find(box, point);
                Assert.InRange(off, 0, 1e-5f);
                Assert.InRange(Vector3.Distance(found, at), 0, 1e-3f);
            }
    }

    [Fact]
    public void APointOutsideIsHeldAtTheNearestFaceAndNeverWrapsRound()
    {
        var cage = TwoBoxes();
        // 24 cm past the end of the second box, as the Supra's bonnet past the Penumbra's: its values once ran over 65535
        // and came out at the box's other end.
        var face = cage.Place(1, new Vector3(1, 0.5f, 0.5f));
        var value = Value(1, new Vector3(0.9f, 0.5f, 0.5f));
        float off = cage.Seat(value, face + new Vector3(0.24f, 0, 0), [0, 1], _ => 0);
        var (box, at) = Parts(value);
        Assert.Equal(1, box);
        Assert.Equal(1, at.X);
        Assert.InRange(off, 0.2f, 0.2401f);
        Assert.InRange(Vector3.Distance(cage.Place(box, at), face), 0, 0.06f);
    }

    [Fact]
    public void AVertexTakesTheBoxThatHoldsItButOnlyOneItMayHave()
    {
        var cage = TwoBoxes();
        var point = cage.Place(1, new Vector3(0.5f, 0.5f, 0.5f));
        var wrong = Value(0, new Vector3(0.9f, 0.5f, 0.5f));
        var moved = (byte[])wrong.Clone();
        Assert.InRange(cage.Seat(moved, point, [0, 1], _ => 0), 0, 1e-4f);
        Assert.Equal(1, Parts(moved).Box);
        // (Box 1 is another panel's: the vertex would go with that panel when it opens.)
        var kept = (byte[])wrong.Clone();
        Assert.InRange(cage.Seat(kept, point, [0], _ => 0), 0.1f, 1);
        Assert.Equal(0, Parts(kept).Box);
        // (Right already: left as it is, to the bit.)
        var right = Value(1, new Vector3(0.5f, 0.5f, 0.5f));
        var same = (byte[])right.Clone();
        cage.Seat(same, point, [0, 1], _ => 0);
        Assert.Equal(right, same);
    }

    [Fact]
    public void APartThatDoesNotDentKeepsItsBoneAndTakesItsOwnPlace()
    {
        var value = new byte[] { 0x0C, 0x80, 0, 0, 0, 0, 0, 0 };
        TwoBoxes().Seat(value, new Vector3(0.7722f, 1.8142f, -0.1106f), [0, 1], _ => 0);
        // (A Penumbra FF headlight's own numbers.)
        Assert.Equal([0x0C, 0x80], value[..2]);
        Assert.InRange(BinaryPrimitives.ReadUInt16LittleEndian(value.AsSpan(2)), 0x98B1, 0x98B6);
        Assert.InRange(BinaryPrimitives.ReadUInt16LittleEndian(value.AsSpan(4)), 0xBA0A, 0xBA10);
        Assert.InRange(BinaryPrimitives.ReadUInt16LittleEndian(value.AsSpan(6)), 0x7C74, 0x7C7B);
        // (The cube ends 4 m out: a longer vehicle's ends are held there.)
        Gta6VehicleDamageCage.SeatUndented(value, new Vector3(0, 9, -9));
        Assert.Equal([0xFF, 0xFF, 0, 0], value[4..]);
    }

    // How far off its own place a body's cage puts each vertex of its closest level that has values for it.
    static IEnumerable<float> OffTheirPlaces(byte[] data, ulong flags, uint kind, Gta6VehicleDamageCage cage)
    {
        var resource = new Gta6Resource(data, flags);
        var geometries = Gta6DrawableFile.Load(data, flags, kind).Drawables[0].Model.Lods[0];
        int index = 0;
        foreach (long model in resource.PointerArray(resource.PointerAt(resource.PointerAt(0x18) + 0x50)))
            foreach (long at in resource.PointerArray(model + 0x08))
            {
                var positions = geometries[index++].Positions();
                long buffer = resource.PointerAt(at + 0x08), first = resource.PointerAt(buffer + 0x18);
                var (elements, _) = Gta6DrawableGeometry.ReadDeclaration(resource, buffer);
                int stride = Gta6GeometryWriter.Layout.Read(resource, buffer, resource.PointerAt(at + 0x40)).Find(33)?.Stride ?? 0;
                if (stride != 8)
                    continue;
                int offset = elements.First(e => e.Slot == 33).Offset;
                for (int v = 0; v < positions.Length; v++)
                    if (Parts(resource.Slice(first + offset + v * 8L, 8).ToArray()) is var (box, place) && box < cage.Count)
                        yield return Vector3.Distance(cage.Place(box, place), positions[v]);
            }
    }

    [Gta6GameFact]
    public void TheGamesOwnCarsArePutAtTheirOwnPlacesByTheirCage()
    {
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
        using var levels = Rpf9Archive.Open(Path.Combine(Gta6Folder, "levels.rpf"), keys, Rpf9Names.Shared());
        using var archive = levels.OpenNested(levels.Entries.First(e => e.IsArchive && e.NameHash == Rpf9Names.Hash("levels/americas/vehicles/vehicles_cars_coupe")));
        (byte[] Data, ulong Flags, uint Kind) Body(string name)
        {
            var entry = archive.Entries.First(e => e.IsResource && e.NameHash == Rpf9Names.Hash(name));
            return (archive.Extract(entry), entry.ResourceFlags!.Value, entry.Flags & 0xFF);
        }
        var whole = Body("penumbraff");
        var cage = Gta6VehicleDamageCage.Read(whole.Data, whole.Flags, whole.Kind);
        Assert.NotNull(cage);
        Assert.Equal(208, cage.Count);
        var close = Body("penumbraff_hi");
        Assert.Null(Gta6VehicleDamageCage.Read(close.Data, close.Flags, close.Kind));
        var off = OffTheirPlaces(close.Data, close.Flags, close.Kind, cage).Order().ToList();
        Assert.True(off.Count > 100_000);
        Assert.InRange(off[off.Count * 99 / 100], 0, 0.0005f);
        Assert.InRange(off[^1], 0, 0.05f);
    }
}
