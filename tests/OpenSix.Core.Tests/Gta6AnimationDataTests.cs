using System.Text;
using System.Xml.Linq;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

public class Gta6AnimationDataTests
{
    static string Gta6Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    sealed class Gta6DataFactAttribute : FactAttribute
    {
        public Gta6DataFactAttribute()
        {
            if (!File.Exists(Path.Combine(Gta6Folder, "anim.rpf")) || !File.Exists(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName)))
                Skip = "The GTA VI Xbox Series files are not available.";
        }
    }

    static readonly Lazy<Rpf9Keys> Keys = new(() => Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!);

    static Rpf9Archive Open(string name) => Rpf9Archive.Open(Path.Combine(Gta6Folder, name), Keys.Value);

    // Entries are found by the hash of their path without its extension, so the tests don't need the user's name list.
    static Rpf9Entry Find(Rpf9Archive archive, string path) =>
        archive.Entries.Where(entry => entry.NameHash == Rpf9Names.Hash(path)).OrderByDescending(entry => entry.IsArchive || entry.IsResource).First();

    static Rpf9Archive OpenNested(Rpf9Archive archive, string path) => archive.OpenNested(Find(archive, path));

    static readonly Gta6AnimationNames Names = new(new Gta6BoneNames(["SKEL_ROOT", "SKEL_Pelvis", "SKEL_L_Thigh", "SKEL_R_Thigh", "SKEL_Neck0", "SKEL_L_Calf"]));

    // The resource as XML, which must decode with no unreadable part and be well-formed.
    static XElement Xml(Rpf9Archive archive, Rpf9Entry entry, Gta6AnimationNames? names = null)
    {
        Assert.True(entry.IsResource && Gta6AnimationData.IsKind(entry.Flags), $"#{entry.Index} kind {entry.Flags}");
        var document = Gta6AnimationData.Write(entry.Flags, archive.Extract(entry), entry.ResourceFlags!.Value, names ?? Names);
        Assert.True(document.Issues.Count == 0, $"#{entry.Index}: {string.Join("; ", document.Issues.Take(3))}");
        return XDocument.Parse(Encoding.UTF8.GetString(document.Xml).TrimStart('﻿')).Root!;
    }

    static float Value(XElement element) => float.Parse(element.Attribute("value")!.Value, System.Globalization.CultureInfo.InvariantCulture);

    [Gta6DataFact]
    public void ReadsJointLimits()
    {
        using var anim = Open("anim.rpf");
        using var limits = OpenNested(anim, "anim/jlimits");
        var entry = Find(limits, "ik_biped");
        Assert.Equal(Gta6JointLimits.ResourceKind, entry.Flags);
        var dictionary = Gta6JointLimits.Load(limits.Extract(entry), entry.ResourceFlags!.Value);

        // Named sets, keyed by the joaat of their name; the thighs swing in four directions, mirrored between the legs.
        Assert.Contains(dictionary.Sets, set => set.Name == "defaultfirstperson");
        var basic = dictionary.Sets.Single(set => set.Name == "default");
        Assert.Equal(GtaHash.Joaat("default"), basic.Hash);
        var left = basic.Limits.Single(limit => limit.BoneId == GtaHash.Joaat("SKEL_L_Thigh"));
        var right = basic.Limits.Single(limit => limit.BoneId == GtaHash.Joaat("SKEL_R_Thigh"));
        Assert.Equal(4, left.Swing.Count);
        Assert.Equal(left.Swing[1].Angle, right.Swing[3].Angle);
        Assert.Equal(-left.TwistMin, right.TwistMax, 4);
        Assert.All(basic.Limits, limit => Assert.Equal(System.Numerics.Quaternion.Identity, limit.ZeroRotation));

        var xml = Xml(limits, entry);
        Assert.Contains(xml.Descendants("BoneId"), bone => bone.Value == "SKEL_L_Thigh");
        foreach (string name in (string[])["ik_quadruped"])
            Xml(limits, Find(limits, name));
    }

    [Gta6DataFact]
    public void ReadsFrameFilters()
    {
        using var anim = Open("anim.rpf");
        using var filters = OpenNested(anim, "anim/filters");
        var entry = Find(filters, "player");
        var dictionary = Gta6FrameFilters.Load(filters.Extract(entry), entry.ResourceFlags!.Value);

        // Each filter keyed by joaat of its .iff name; a bone mask sets a weight per bone and track type, for a bone alone, for
        // the bone and its children, or for every bone whose name matches a pattern.
        Assert.All(dictionary.Filters, filter => Assert.Equal(GtaHash.Joaat(filter.Name["pack:/".Length..^".iff".Length]), filter.Hash));
        var noHead = dictionary.Filters.Single(filter => filter.Name == "pack:/bonemask_no_head.iff");
        Assert.Contains(noHead.Entries, item => item.BoneId == GtaHash.Joaat("SKEL_Neck0") && item.Weight == 0 && item.Mode == Gta6FrameFilterMode.BoneAndChildren);
        var core = dictionary.Filters.Single(filter => filter.Name == "pack:/corebones.iff");
        Assert.All(core.Entries, item => Assert.Equal(("SKEL_*", Gta6FrameFilterMode.NamePattern), (item.Pattern, item.Mode)));

        foreach (var item in filters.Entries.Where(item => item.IsResource))
            Xml(filters, item);
    }

    [Gta6DataFact]
    public void ReadsParameterizedMotions()
    {
        using var anim = Open("anim.rpf");
        using var combat = OpenNested(anim, "anim/motions/gameplay/ai_combat");
        const string name = "gameplay@ai_combat@amb_f@shortarm@aggro@standing@holstering@stance_n";
        var entry = Find(combat, name);
        Assert.Equal(Gta6ParameterizedMotionDictionary.ResourceKind, entry.Flags);
        var dictionary = Gta6ParameterizedMotionDictionary.Load(combat.Extract(entry), entry.ResourceFlags!.Value);

        // The clip dictionary layout: named like the entry; the motion plays one clip of a clip dictionary named by joaat.
        Assert.Equal(name, dictionary.Name);
        Assert.Equal(GtaHash.Joaat(name), dictionary.Hash);
        Assert.Equal([GtaHash.Joaat("gameplay@ai_combat@amb_f@shortarm@aggro@standing@holstering@belt_back@stance_n@rh_2h@on_spot")], dictionary.ClipDictionaries);
        var motion = Assert.Single(dictionary.Motions);
        Assert.Equal("pack:/belt_back_rh_2h.motion", motion.Name);
        Assert.Equal(GtaHash.Joaat("belt_back_rh_2h"), (uint)motion.Key);
        Assert.Equal(Gta6Motion.ClipsKind, motion.Kind);
        Assert.Equal(dictionary.ClipDictionaries[0], Assert.Single(motion.Clips).Dictionary);

        // Its tags are foot steps at increasing phases; its properties include a GUID.
        var xml = Xml(combat, entry, new Gta6AnimationNames(hashes: new Gta6PsoNames(paths: ["foot", "guid"])));
        var tags = xml.Descendants("Tags").Single().Elements("Item").ToArray();
        Assert.Equal(5, tags.Length);
        Assert.All(tags, tag => Assert.Equal("foot", tag.Element("Name")!.Value));
        Assert.Equal(tags.Select(tag => Value(tag.Element("Start")!)).Order(), tags.Select(tag => Value(tag.Element("Start")!)));
        Assert.Contains(xml.Descendants("Item"), item => item.Attribute("type")?.Value == "Guid" && item.Element("Name")!.Value == "guid");

        // Every motion dictionary of the archive decodes; the blend motions have parameters with ranges.
        int blends = 0;
        foreach (var item in combat.Entries.Where(item => item.IsResource && item.Flags == Gta6ParameterizedMotionDictionary.ResourceKind).Where((_, index) => index % 4 == 0))
        {
            var document = Xml(combat, item);
            blends += document.Descendants("Item").Count(motion => motion.Attribute("type")?.Value == "Blend");
        }
        Assert.True(blends > 0);
    }

    [Gta6DataFact]
    public void ReadsSecondaryMotionAssetMaps()
    {
        using var packs = Open("packs.rpf");
        using var maps = OpenNested(packs, "packs/base/secondary_motion/vehicles_secondary_motion_asset_map");
        using var motions = OpenNested(packs, "packs/base/secondary_motion/vehicles_secondary_motion");
        var entry = maps.Entries.Single(item => item.IsResource);
        var map = Gta6SecondaryMotionAssetMap.Load(maps.Extract(entry), entry.ResourceFlags!.Value);

        // Every model's setups are .zsm entries of the vehicle secondary motion archive, named by their archive name hash.
        Assert.Equal(41, map.Assets.Count);
        var hashes = motions.Entries.Where(item => item.IsResource).Select(item => item.NameHash).ToHashSet();
        Assert.All(map.Assets.SelectMany(asset => asset.Cloth.Concat(asset.Setups)), hash => Assert.Contains(hash, hashes));
        Xml(maps, entry);
    }

    // Every secondary motion setup of the vehicle archive, and some of each kind among the characters' (bone springs, cloth,
    // strand hair with its graphics section, colliders), decodes.
    [Gta6DataFact]
    public void ReadsSecondaryMotion()
    {
        using var packs = Open("packs.rpf");
        using var vehicles = OpenNested(packs, "packs/base/secondary_motion/vehicles_secondary_motion");
        foreach (var item in vehicles.Entries.Where(item => item.IsResource))
            Xml(vehicles, item);

        using var characters = OpenNested(packs, "packs/base/secondary_motion/characters_secondary_motion");
        var types = new Dictionary<int, int>();
        foreach (var item in characters.Entries.Where(item => item.IsResource).Where((_, index) => index % 50 == 0))
        {
            var motion = Gta6SecondaryMotion.Load(characters.Extract(item), item.ResourceFlags!.Value);
            types[motion.Type] = types.GetValueOrDefault(motion.Type) + 1;
            Xml(characters, item);
        }
        foreach (int type in (int[])[Gta6SecondaryMotion.ClothType, Gta6SecondaryMotion.HairType])
            Assert.True(types.GetValueOrDefault(type) > 0, $"no setups of type {type}");
    }

    [Gta6DataFact]
    public void ReadsRigsAndMatchers()
    {
        using var anim = Open("anim.rpf");
        using var legacy = OpenNested(anim, "anim/rig/canonical_legacy");
        var entry = legacy.Entries.Single(item => item.IsResource);
        var rigs = Gta6RigDictionary.Load(legacy.Extract(entry), entry.ResourceFlags!.Value);
        Assert.Equal("canonical@legacy", rigs.Name);
        Assert.Equal(22, rigs.Rigs.Count);
        Assert.All(rigs.Rigs.Append(rigs.Rig), rig => Assert.Equal(0x4C010C00u, rig.Version));
        Xml(legacy, entry);

        using var poses = OpenNested(anim, "anim/posematchers/standard_poses");
        Xml(poses, poses.Entries.Single(item => item.IsResource));
        using var matchers = OpenNested(anim, "anim/motionmatchers/gameplay_creatures");
        foreach (var item in matchers.Entries.Where(item => item.IsResource).Take(4))
            Xml(matchers, item);
    }
}
