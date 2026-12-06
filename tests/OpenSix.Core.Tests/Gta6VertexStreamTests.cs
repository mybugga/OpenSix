using System.Text;
using System.Xml.Linq;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.Core.Tests;

public class Gta6VertexStreamTests
{
    static string Gta6Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    sealed class Gta6DataFactAttribute : FactAttribute
    {
        public Gta6DataFactAttribute()
        {
            if (!File.Exists(Path.Combine(Gta6Folder, "levels.rpf")) || !File.Exists(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName)))
                Skip = "The GTA VI Xbox Series files are not available.";
        }
    }

    static readonly Lazy<Rpf9Keys> Keys = new(() => Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!);

    static Rpf9Archive Open(string name) => Rpf9Archive.Open(Path.Combine(Gta6Folder, name), Keys.Value);

    static Rpf9Entry Find(Rpf9Archive archive, string path) =>
        archive.Entries.Where(entry => entry.NameHash == Rpf9Names.Hash(path)).OrderByDescending(entry => entry.IsArchive || entry.IsResource).First();

    static Gta6DrawableFile LoadDrawable(Rpf9Archive archive, Rpf9Entry entry) =>
        Gta6DrawableFile.Load(archive.Extract(entry), entry.ResourceFlags!.Value, entry.Flags);

    static Dictionary<ulong, Gta6VertexStreams> LoadStreams(Rpf9Archive archive) =>
        archive.Entries.Where(entry => entry.IsResource && entry.Flags == Gta6VertexStreams.ResourceKind)
            .ToDictionary(entry => entry.NameHash!.Value, entry => Gta6VertexStreams.Load(archive.Extract(entry), entry.ResourceFlags!.Value));

    // A static car shell keeps most of its body panels in vertex stream resources beside it: its model names 39 of them,
    // and each streamed cluster's triangles index one of their vertex buffers.
    [Gta6DataFact]
    public void CompletesAStaticCarWithItsVertexStreams()
    {
        using var levels = Open("levels.rpf");
        using var cars = levels.OpenNested(Find(levels, "levels/americas/props/vehicles_static/am_cars"));
        var streams = LoadStreams(cars);
        Assert.Equal(39, streams.Count);
        Assert.All(streams.Values, stream => Assert.All(stream.Buffers, buffer =>
        {
            Assert.True(buffer.VertexCount > 0);
            Assert.Equal("Position", buffer.Elements[0].Semantic);
        }));

        var shell = LoadDrawable(cars, Find(cars, "prop_am_sport_elegy_shell_01b"));
        Assert.Equal(39, shell.StreamHashes.Count);
        Assert.All(shell.StreamHashes, hash => Assert.Contains(hash, streams.Keys));
        var drawable = shell.Drawables.Single();
        int before = drawable.Model.Lods[0].Count, triangles = drawable.Model.Lods[0].Sum(geometry => geometry.Indices.Length);
        int clusters = drawable.StreamedClusters.Count;
        Assert.True(clusters > 100, $"{clusters} clusters");

        Assert.Equal(clusters, shell.AttachVertexStreams(hash => streams.GetValueOrDefault(hash)));
        Assert.Empty(shell.Issues);
        // The streamed body panels have about three times the triangles of the geometries kept in the drawable; the one
        // geometry with only streamed clusters drops its coarse stand-in.
        Assert.Equal(before + clusters - 1, drawable.Model.Lods[0].Count);
        Assert.True(drawable.Model.Lods[0].Sum(geometry => geometry.Indices.Length) > 3 * triangles);
        Assert.Equal(drawable.Model.Lods[0].Count, drawable.GeometryBounds[0].Count);

        // One stream on its own: the clusters drawn from it, with the shell's shaders.
        ulong first = shell.StreamHashes.First();
        var part = shell.StreamOnly(first, streams[first], "part")!;
        Assert.Equal(drawable.StreamedClusters.Count(cluster => cluster.StreamHash == first), part.Drawables.Single().Model.Lods.Sum(lod => lod.Count));
    }

    // Every stream of the cargo ship and boat props is used by a drawable beside it, and each buffer by some cluster.
    [Gta6DataFact]
    public void EveryBoatStreamBelongsToADrawable()
    {
        using var levels = Open("levels.rpf");
        using var boats = levels.OpenNested(Find(levels, "levels/americas/props/vehicles_static/am_boats"));
        var streams = LoadStreams(boats);
        Assert.Equal(572, streams.Count);
        var used = new HashSet<(ulong, int)>();
        int drawables = 0;
        foreach (var entry in boats.Entries.Where(entry => entry.IsResource && Gta6DrawableFile.IsDrawableKind(entry.Flags)))
        {
            var file = LoadDrawable(boats, entry);
            if (file.StreamHashes.Count == 0)
                continue;
            drawables++;
            int clusters = file.Drawables.Sum(drawable => drawable.StreamedClusters.Count);
            Assert.Equal(clusters, file.AttachVertexStreams(hash => streams.GetValueOrDefault(hash)));
            foreach (var cluster in file.Drawables.SelectMany(drawable => drawable.StreamedClusters))
                used.Add((cluster.StreamHash, cluster.BufferIndex));
        }
        Assert.True(drawables > 40, $"{drawables} drawables");
        Assert.Equal(streams.Sum(stream => stream.Value.Buffers.Count), used.Count);
    }

    [Gta6DataFact]
    public void DescribesAStreamAsXml()
    {
        using var levels = Open("levels.rpf");
        using var cars = levels.OpenNested(Find(levels, "levels/americas/props/vehicles_static/am_cars"));
        var entry = cars.Entries.First(entry => entry.IsResource && entry.Flags == Gta6VertexStreams.ResourceKind);
        var streams = Gta6VertexStreams.Load(cars.Extract(entry), entry.ResourceFlags!.Value);
        var xml = XDocument.Parse(Encoding.UTF8.GetString(streams.ToXml("owner.zft")));
        Assert.Equal(streams.Buffers.Count, xml.Root!.Elements("VertexBuffer").Count());
        Assert.Contains(xml.Descendants("Element"), element => (string?)element.Attribute("format") == "PACKED_NORMAL");
    }
}
