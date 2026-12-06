using System.Text;
using System.Xml.Linq;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

public class Gta6ResourceMetadataTests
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

    // Entries are found by the hash of their path without its extension, so the tests don't need the user's name list.
    // A nested archive shares its hash with the .psin manifest beside it; the archive comes first.
    static Rpf9Entry Find(Rpf9Archive archive, string path) =>
        archive.Entries.Where(entry => entry.NameHash == Rpf9Names.Hash(path)).OrderByDescending(entry => entry.IsArchive || entry.IsResource).First();

    static Gta6Pso Load(Rpf9Archive archive, Rpf9Entry entry)
    {
        Assert.True(entry.IsResource && Gta6Pso.IsMetadataResourceKind(entry.Flags), $"#{entry.Index} kind {entry.Flags}");
        var data = archive.Extract(entry);
        Assert.True(Gta6Pso.IsResourceHeader(data));
        return Gta6Pso.LoadResource(data, entry.ResourceFlags!.Value);
    }

    static XElement Xml(Gta6Pso pso)
    {
        var document = Gta6PsoXml.Write(pso, new Gta6PsoNames());
        Assert.True(document.Issues.Count == 0, string.Join("; ", document.Issues.Take(3)));
        return XDocument.Parse(Encoding.UTF8.GetString(document.Xml).TrimStart('﻿')).Root!;
    }

    [Gta6DataFact]
    public void DecodesMapPlacementsAndArchetypes()
    {
        using var levels = Open("levels.rpf");

        // A map: CMapData, as in GTA V (the structure and member hashes are GTA V's names). Its one entity is an
        // ip_slod_imposter (a 64-bit archetype hash), and some data blocks lie in the resource's graphics section.
        using (var slod = levels.OpenNested(Find(levels, "levels/americas/map/environment/island_01/city/airport/ap_ip_slod")))
        {
            var entry = slod.Entries.First(entry => entry.Flags == 73);
            var map = Load(slod, entry);
            Assert.Equal(GtaHash.JoaatCaseSensitive("CMapData"), map.Blocks[map.RootIndex - 1].TypeHash);
            long systemSize = (long)(entry.ResourceFlags!.Value & 0xFFFFFFF0);
            Assert.Contains(map.Blocks, block => block.Offset >= systemSize);
            var document = Gta6PsoXml.Write(map, new Gta6PsoNames(paths: ["ip_slod_imposter.zdr"]));
            Assert.Empty(document.Issues);
            Assert.Contains(">ip_slod_imposter<", Encoding.UTF8.GetString(document.Xml));
        }

        // An archetype file from a props metadata archive: CMapTypes with CBaseArchetypeDef archetypes.
        using var aircon = levels.OpenNested(Find(levels, "levels/americas/props/building/am_aircon_metadata"));
        var types = Load(aircon, Find(aircon, "am_aircon"));
        Assert.Equal(GtaHash.JoaatCaseSensitive("CMapTypes"), types.Blocks[types.RootIndex - 1].TypeHash);
        Assert.Contains(types.Blocks, block => block.TypeHash == GtaHash.JoaatCaseSensitive("CBaseArchetypeDef"));
        Assert.True(Xml(types).Descendants().Count() > 100);
    }

    [Gta6DataFact]
    public void DecodesSignFontMetadata()
    {
        using var data = Open("data.rpf");
        using var fonts = data.OpenNested(Find(data, "data/fonts/signfonts_metadata"));
        var pso = Load(fonts, Find(fonts, "signfonts/agfanadiannecondstd"));
        Assert.Equal(11u, Find(fonts, "signfonts/agfanadiannecondstd").Flags);
        Assert.NotEmpty(Xml(pso).Elements());
    }

    // The language archives hold the subtitles as text databases: a swiss-table map from label hash to an entry whose
    // char* holds the UTF-8 text, which is not encrypted or compressed beyond the resource itself.
    [Gta6DataFact]
    public void ReadsSubtitlesFromTextDatabases()
    {
        using var data = Open("data.rpf");
        using var american = data.OpenNested(Find(data, "data/lang/american_final"));
        int files = 0, lines = 0;
        foreach (var entry in american.Entries.Where(entry => entry.IsResource && entry.Flags == Gta6Pso.TextDatabaseKind))
        {
            var pso = Load(american, entry);
            var table = Gta6TextDatabase.TryRead(pso);
            Assert.NotNull(table);
            Assert.All(table.Entries, line => Assert.DoesNotContain('�', line.Text));
            Assert.Equal(table.Entries.Count, table.Entries.Select(line => line.Hash).Distinct().Count());
            lines += table.Entries.Count;
            files++;
        }
        Assert.True(files > 50, $"{files} text databases");
        Assert.True(lines > 10000, $"{lines} lines");

        var first = Gta6TextDatabase.TryRead(Load(american, american.Entries.First(entry => entry.IsResource && entry.Flags == Gta6Pso.TextDatabaseKind)))!;
        string text = first.ToText();
        Assert.Contains(" = Hey! Eyes open!\r\n\r\n", text);
        Assert.StartsWith("0x", text);

        // Other metadata is not a text database.
        using var fonts = data.OpenNested(Find(data, "data/fonts/signfonts_metadata"));
        Assert.Null(Gta6TextDatabase.TryRead(Load(fonts, Find(fonts, "signfonts/agfanadiannecondstd"))));
    }

    // Every metadata resource in the animation scenes, the character kits, a share of the map and the language
    // archives decodes without an unreadable field; no other resource type carries the 0DRP header.
    [Gta6DataFact]
    public void DecodesMetadataResourcesAcrossArchives()
    {
        var counts = new Dictionary<uint, int>();
        foreach (var (name, every) in new[] { ("anim.rpf", 1), ("packs.rpf", 1), ("navmeshes.rpf", 40), ("data.rpf", 4), ("levels.rpf", 60) })
        {
            using var archive = Open(name);
            var sources = new List<Rpf9Archive> { archive };
            sources.AddRange(archive.Entries.Where(entry => entry.IsArchive).Where((_, index) => index % every == 0).Select(archive.OpenNested));
            try
            {
                foreach (var source in sources)
                    foreach (var entry in source.Entries.Where(entry => entry.IsResource).GroupBy(entry => entry.Flags).SelectMany(group => group.Take(25)))
                    {
                        bool metadata = Gta6Pso.IsResourceHeader(source.ReadResourceSystemData(entry, 0x60));
                        Assert.True(metadata == Gta6Pso.IsMetadataResourceKind(entry.Flags), $"{name} {entry.Path}: kind {entry.Flags}");
                        if (!metadata)
                            continue;
                        var pso = Gta6Pso.LoadResource(source.Extract(entry), entry.ResourceFlags!.Value);
                        var document = Gta6PsoXml.Write(pso, new Gta6PsoNames());
                        Assert.True(document.Issues.Count == 0, $"{name} {entry.Path}: {string.Join("; ", document.Issues.Take(3))}");
                        counts[entry.Flags] = counts.GetValueOrDefault(entry.Flags) + 1;
                    }
            }
            finally
            {
                foreach (var source in sources.Skip(1))
                    source.Dispose();
            }
        }
        foreach (uint kind in (uint[])[11, 73, 74, 87, 108, 111, 113, 115])
            Assert.True(counts.GetValueOrDefault(kind) > 0, $"no resources of kind {kind}");
    }

    [Fact]
    public void RejectsResourcesWithoutMetadata()
    {
        var data = new byte[0x100];
        Assert.False(Gta6Pso.IsResourceHeader(data));
        "0DRP"u8.CopyTo(data.AsSpan(0x10));
        data[0x14] = 0x7A;
        Assert.True(Gta6Pso.IsResourceHeader(data));
        // A header whose tables point outside the resource.
        data[0x20] = 1;
        data[0x4C] = 1;
        BitConverter.TryWriteBytes(data.AsSpan(0x38), 0x50001000UL);
        Assert.Throws<InvalidDataException>(() => Gta6Pso.LoadResource(data, 0x100));
        Assert.Throws<InvalidDataException>(() => Gta6Pso.LoadResource(data, 0x80));
    }
}
