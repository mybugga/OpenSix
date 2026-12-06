using System.Text;
using System.Xml.Linq;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.Core.Tests;

public class Gta6RayTracingBvhTests
{
    static string Gta6Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    sealed class Gta6DataFactAttribute : FactAttribute
    {
        public Gta6DataFactAttribute()
        {
            if (!File.Exists(Path.Combine(Gta6Folder, "pack", "core_bvh4", "core_bvh4.rpf")) || !File.Exists(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName)))
                Skip = "The GTA VI Xbox Series files are not available.";
        }
    }

    static readonly Lazy<Rpf9Keys> Keys = new(() => Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!);

    static Rpf9Archive Open(string name) => Rpf9Archive.Open(Path.Combine(Gta6Folder, name), Keys.Value);

    // Entries are found by the hash of their path without its extension, so the tests don't need the user's name list.
    static Rpf9Entry Find(Rpf9Archive archive, string path, uint? kind = null) => archive.Entries
        .Where(entry => entry.NameHash == Rpf9Names.Hash(path) && (kind == null || entry.IsResource && entry.Flags == kind))
        .OrderByDescending(entry => entry.IsArchive || entry.IsResource).First();

    static Gta6RayTracingBvh Load(Rpf9Archive archive, Rpf9Entry entry) => Gta6RayTracingBvh.Load(archive.Extract(entry), entry.ResourceFlags!.Value);

    // A prop's BVH sits in the _bvh archive of pack/core_bvh4 under the drawable's own name (same archive name hash as
    // the .zdr in levels.rpf). It is stored dehydrated: the tree and its leaves' triangle indices, no positions.
    [Gta6DataFact]
    public void DecodesADrawableBvh()
    {
        using var pack = Open(Path.Combine("pack", "core_bvh4", "core_bvh4.rpf"));
        using var aircon = pack.OpenNested(Find(pack, "levels/americas/props/building/am_aircon_bvh"));
        var entry = Find(aircon, "mint_aircon_ceiling_01a_batchlod", Gta6RayTracingBvh.DrawableKind);
        var bvh = Load(aircon, entry);

        var structure = Assert.Single(bvh.Structures);
        Assert.True(structure.IsDehydrated);
        Assert.Empty(structure.Issues);
        Assert.Equal(14, structure.Leaves.Count);
        Assert.Equal(28, structure.TriangleCount);
        Assert.Equal(7, structure.BoxNodes.Count);
        Assert.DoesNotContain(structure.BoxNodes, box => box.Full);
        Assert.Equal(4, structure.Depth);
        Assert.Equal(new[] { (0, 5), (0, 1), (0, 1) }, structure.Levels);
        Assert.All(structure.Leaves, leaf => Assert.True(leaf.Depth > 0));
        // The leaves pair up every triangle of the one geometry: 0..27, each once.
        Assert.Equal(Enumerable.Range(0, 28).Select(i => (uint)i), structure.Leaves.SelectMany(leaf => new[] { leaf.Triangle0, leaf.Triangle1!.Value }).Order());
        Assert.All(structure.Leaves, leaf => Assert.Equal(0u, leaf.Geometry));
        Assert.Equal(-0.36f, structure.BoundsMin.X, 0.01f);
        Assert.Equal(0.175f, structure.BoundsMax.Z, 0.01f);
        Assert.Equal(new[] { 1f, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0 }, structure.Transform);

        var xml = XDocument.Parse(Encoding.UTF8.GetString(bvh.ToXml("mint_aircon_ceiling_01a_batchlod.zbdr")).TrimStart('﻿')).Root!;
        Assert.Equal(14, xml.Descendants("Leaf").Count());
        Assert.Equal(7, xml.Descendants("Box16").Count());

        // The full model's BVH mixes float (128-byte) and half (64-byte) box nodes.
        var full = Assert.Single(Load(aircon, Find(aircon, "mint_aircon_ceiling_01a", Gta6RayTracingBvh.DrawableKind)).Structures);
        Assert.Equal(137, full.Leaves.Count);
        Assert.Equal(235, full.TriangleCount);
        Assert.Equal(17, full.BoxNodes.Count(box => box.Full));
        Assert.Equal(41, full.BoxNodes.Count(box => !box.Full));
        Assert.Equal(7, full.Depth);

        // A fragment's BVH has the same layout.
        var fragment = Load(aircon, Find(aircon, "prop_am_aircon_l_01a", Gta6RayTracingBvh.FragmentKind));
        Assert.Empty(Assert.Single(fragment.Structures).Issues);
        Assert.True(fragment.Structures[0].Leaves.Count > 1000);
    }

    // Some props hold several structures (one per part, each with its own transform), one after another.
    [Gta6DataFact]
    public void DecodesAResourceWithTwoStructures()
    {
        using var pack = Open(Path.Combine("pack", "shared_minigame000_bvh4", "shared_minigame000_bvh4.rpf"));
        using var td = pack.OpenNested(Find(pack, "levels/americas/props/minigame/td_bvh"));
        var bvh = Load(td, Find(td, "td_resi_wall_fan_1", Gta6RayTracingBvh.DrawableKind));
        Assert.Equal(2, bvh.Structures.Count);
        Assert.All(bvh.Structures, structure => Assert.Empty(structure.Issues));
        Assert.NotEqual(bvh.Structures[0].Transform, bvh.Structures[1].Transform);
        Assert.Equal(2, XDocument.Parse(Encoding.UTF8.GetString(bvh.ToXml()).TrimStart('﻿')).Root!.Elements("AccelerationStructure").Count());
    }

    // Edge cases: parts stored without a structure (size 0), and a one-triangle tree whose root is its leaf.
    [Gta6DataFact]
    public void DecodesEmptyPartsAndOneLeafTrees()
    {
        using var pack = Open(Path.Combine("pack", "core_bvh4", "core_bvh4.rpf"));
        using var suv = pack.OpenNested(Find(pack, "levels/americas/vehicles/vehicles_cars_suv_bvh"));
        var bullbar = Load(suv, Find(suv, "granger_bullbar_heavy_02_sirens_integrated_mid", Gta6RayTracingBvh.DrawableKind));
        Assert.Equal(new[] { false, false, true, false, true }, bullbar.Structures.Select(structure => structure.IsEmpty));
        Assert.Equal(41, bullbar.Structures[1].TriangleCount);

        using var vfx = pack.OpenNested(Find(pack, "levels/americas/props/vfx/vfx_props_bvh"));
        var dummy = Assert.Single(Load(vfx, Find(vfx, "vfx_winddisturber_dummy", Gta6RayTracingBvh.DrawableKind)).Structures);
        Assert.Single(dummy.Leaves);
        Assert.Empty(dummy.BoxNodes);
        Assert.Equal(1, dummy.Depth);
    }

    // A BVH dictionary holds no BVH: it maps each drawable of a dictionary to a .zbdr beside it in the archive.
    [Gta6DataFact]
    public void DecodesABvhDictionary()
    {
        using var pack = Open(Path.Combine("pack", "core_bvh4", "core_bvh4.rpf"));
        using var merged = pack.OpenNested(Find(pack, "levels/americas/map/environment/island_01/city/airport/ap_merged_bvh"));
        var dictionaries = merged.Entries.Where(entry => entry.IsResource && entry.Flags == Gta6RayTracingBvh.DictionaryKind).Take(40).ToList();
        Assert.NotEmpty(dictionaries);
        var bvhs = merged.Entries.Where(entry => entry.IsResource && entry.Flags == Gta6RayTracingBvh.DrawableKind).ToDictionary(entry => entry.NameHash!.Value);
        int entries = 0, found = 0;
        foreach (var entry in dictionaries)
        {
            var dictionary = Gta6RayTracingBvhDictionary.Load(merged.Extract(entry), entry.ResourceFlags!.Value);
            Assert.NotEmpty(dictionary.Entries);
            foreach (var (_, bvhHash) in dictionary.Entries)
            {
                entries++;
                if (!bvhs.TryGetValue(bvhHash, out var target))
                    continue;
                Assert.NotEmpty(Load(merged, target).Structures);
                found++;
            }
        }
        // A few entries (4 in this archive) name a BVH that is not in the archive.
        Assert.True(found >= entries * 95 / 100, $"{found} of {entries} BVHs found");
    }

    // A share of every BVH archive decodes: every node is reached once, and no leaf is left out.
    [Gta6DataFact]
    public void DecodesBvhsAcrossTheCoreArchive()
    {
        using var pack = Open(Path.Combine("pack", "core_bvh4", "core_bvh4.rpf"));
        var counts = new Dictionary<uint, int>();
        foreach (var nested in pack.Entries.Where(entry => entry.IsArchive).Where((_, index) => index % 150 == 0))
        {
            using var archive = pack.OpenNested(nested);
            foreach (var entry in archive.Entries.Where(entry => entry.IsResource && Gta6RayTracingBvh.IsBvhResourceKind(entry.Flags)).Take(20))
            {
                if (entry.Flags == Gta6RayTracingBvh.DictionaryKind)
                    Gta6RayTracingBvhDictionary.Load(archive.Extract(entry), entry.ResourceFlags!.Value);
                else
                    Assert.All(Load(archive, entry).Structures, structure => Assert.True(structure.Issues.Count == 0, $"{nested.Path}/{entry.Path}: {string.Join("; ", structure.Issues)}"));
                counts[entry.Flags] = counts.GetValueOrDefault(entry.Flags) + 1;
            }
        }
        Assert.True(counts.GetValueOrDefault(Gta6RayTracingBvh.DrawableKind) > 100, string.Join(", ", counts));
    }
}
