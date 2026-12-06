using System.Numerics;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

/// <summary>GTA VI clips played on models: bone names, track-to-bone matching, vehicle clips, and peds assembled from parts.</summary>
public class Gta6AnimationPreviewTests
{
    static string Gta6Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    sealed class Gta6GameFactAttribute : FactAttribute
    {
        public Gta6GameFactAttribute()
        {
            if (!File.Exists(Path.Combine(Gta6Folder, "levels.rpf")) || !File.Exists(Path.Combine(Gta6Folder, "packs.rpf")) ||
                !File.Exists(Path.Combine(Gta6Folder, "anim.rpf")) || !File.Exists(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName)))
                Skip = "The GTA VI Xbox Series files are not available.";
        }
    }

    static Rpf9Keys? keys;
    static Rpf9Keys Keys => keys ??= Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;

    const string Luxury = "levels/americas/vehicles/vehicles_cars_luxury";
    const string Getups = "anim/ingame/gameplay/clip_ai_getup";
    const string Fragments = "packs/base/models/metaped_fragments";

    // Entries are found by the hash of their path without its extension; a nested archive shares its hash with the .psin
    // beside it, and ped parts with their facial rigs, so the archive or the resource of the wanted kind is taken.
    static Rpf9Entry Find(Rpf9Archive archive, string path, uint? kind = null) =>
        archive.Entries.Where(entry => entry.NameHash == Rpf9Names.Hash(path) && (kind == null || entry.IsResource && entry.Flags == kind ||
            kind == Gta6DrawableFile.DrawableKind && entry.IsResource && Gta6DrawableFile.IsDrawableKind(entry.Flags)))
            .OrderByDescending(entry => entry.IsArchive || entry.IsResource).First();

    static Gta6DrawableFile LoadModel(string archiveFile, string nestedArchive, string name)
    {
        using var top = Rpf9Archive.Open(Path.Combine(Gta6Folder, archiveFile), Keys);
        using var nested = top.OpenNested(Find(top, nestedArchive));
        var entry = Find(nested, name, Gta6DrawableFile.DrawableKind);
        return Gta6DrawableFile.Load(nested.Extract(entry), entry.ResourceFlags!.Value, entry.Flags);
    }

    static Gta6ClipDictionary LoadClips(string archiveFile, string nestedArchive, string name)
    {
        using var top = Rpf9Archive.Open(Path.Combine(Gta6Folder, archiveFile), Keys);
        using var nested = top.OpenNested(Find(top, nestedArchive));
        var entry = Find(nested, name, Gta6ClipDictionary.ResourceKind);
        return Gta6ClipDictionary.Load(nested.Extract(entry), entry.ResourceFlags!.Value);
    }

    static Gta6Skeleton MaleBody() => LoadModel("packs.rpf", Fragments, Gta6ClipMatch.DefaultMaleBody).Drawables[0].Skeleton!;

    // GTA VI skeletons store GTA V's bone tag of each name (the root's as 0), which legacy clips address bones by.
    [Gta6GameFact]
    public void BoneTagsAreTheHashOfTheirNames()
    {
        var skeleton = MaleBody();
        Assert.Equal(560, skeleton.Bones.Count);
        Assert.Equal(("SKEL_ROOT", (ushort)0), (skeleton.Bones[0].Name, skeleton.Bones[0].Tag));
        Assert.All(skeleton.Bones.Skip(1), bone => Assert.Equal(Gta6BoneNames.Tag(bone.Name), bone.Tag));
        Assert.Equal(0xDB88, Gta6BoneNames.Tag("SKEL_Pelvis"));
    }

    // Track bone ids are the joaat hash of the bone's name, or in dictionaries kept from GTA V's era, its 16-bit tag.
    [Gta6GameFact]
    public void NamesTrackBonesByIdAndByTag()
    {
        var names = Gta6BoneNames.FromSkeletons([MaleBody()]);
        Assert.Equal("SKEL_L_Foot", names.Find(0x3EC3BB37));
        Assert.Equal("SKEL_Pelvis", names.Find(0x8133DE19));
        Assert.Equal("SKEL_Pelvis", names.Find(0xDB88));
        Assert.Equal("SKEL_L_Hand", names.Find(0x872E));
        Assert.Null(names.Find(0));

        // Every bone track of a current clip names a bone of the body; most of a legacy clip's tags do too.
        var current = LoadClips("anim.rpf", Getups, "gameplay@ai_getup@cop_m@exit@longarm@base@standing@idle@from_knees_left");
        var ids = current.Clips.SelectMany(Gta6ClipMatch.AnimatedBoneIds).Distinct().ToArray();
        Assert.True(ids.Count(id => names.Find(id) != null) >= ids.Length - 2, $"{ids.Count(id => names.Find(id) == null)} of {ids.Length} unnamed");
        var legacy = LoadClips("anim.rpf", Getups, "gameplay@ai_getup@_legacy@to_critical_ground");
        var tags = Gta6ClipMatch.AnimatedBoneIds(Assert.Single(legacy.Clips));
        Assert.All(tags, tag => Assert.True(tag <= ushort.MaxValue));
        // 88 named tags, and tag 0 (the root, which has no name in the table) makes 89 bones matched on a skeleton.
        Assert.Equal(88, tags.Count(tag => names.Find(tag) != null));
        Assert.Contains(0u, tags);

        // A saved table reads back the same.
        string file = Path.Combine(Path.GetTempPath(), $"opensix-bones-{Guid.NewGuid():N}.txt");
        try
        {
            names.Save(file);
            var loaded = Gta6BoneNames.TryLoad(file);
            Assert.Equal(names.Count, loaded.Count);
            Assert.Equal("SKEL_L_Hand", loaded.Find(0x872E));
        }
        finally
        {
            File.Delete(file);
        }
    }

    // Vehicle dictionaries hold single-animation clips (type 1), laid out unlike the layered clips of anim.rpf.
    [Gta6GameFact]
    public void PlaysTheJubileeSunroofClipOnTheJubilee()
    {
        var dictionary = LoadClips("levels.rpf", Luxury, "va_jubilee");
        var clip = Assert.Single(dictionary.Clips);
        Assert.Equal(("sunroof_r_anim", Gta6ClipDictionary.SingleAnimationClip), (clip.Name, clip.Type));
        Assert.Equal(1.6667f, clip.Duration, 1e-3f);
        var part = Assert.Single(clip.Parts);
        Assert.Equal((0f, 1f), (part.StartTime, part.Rate));
        Assert.Equal("sunroof_r_anim", part.Animation!.Name);

        var model = LoadModel("levels.rpf", Luxury, "jubilee").Drawables[0];
        var skeleton = model.Model.Skeleton!;
        var fit = Gta6ClipMatch.Fit(clip, skeleton);
        Assert.Equal((1, 1), (fit.MatchedBones, fit.AnimatedBones));
        Assert.Equal(Gta6ClipMatch.Fit(clip, skeleton).Clip, Gta6ClipMatch.BestClip(dictionary.Clips, skeleton)!.Value.Clip);

        // The bone's rotation and translation are animated; the sunroof's geometry is skinned to it.
        var motion = clip.DecodeMotion();
        var tracks = Gta6ClipMatch.Bind(motion, skeleton);
        int bone = skeleton.Bones.FindIndex(candidate => candidate.Name == "sunroof_r_anim");
        Assert.Equal(197, bone);
        Assert.Equal(new[] { Gta6BoneChannel.Translation, Gta6BoneChannel.Rotation }, tracks.Where(track => track.Bone == bone)
            .Select(track => track.Channel).Order());
        Assert.Contains(model.Model.Lods.SelectMany(lod => lod), geometry => geometry.BonePalette.ToArray().Intersect([(ushort)197, (ushort)198]).Any());
        var start = Pose(skeleton, motion, tracks, 0);
        var end = Pose(skeleton, motion, tracks, clip.Duration);
        Assert.True(Vector3.Distance(start[bone].Translation, end[bone].Translation) > 0.05f ||
            Math.Abs(Quaternion.Dot(start[bone].Rotation, end[bone].Rotation)) < 0.999f, "the sunroof does not move");

        // The convertible's roof clip drives every one of its 16 animated bones on the windsor2.
        var windsor = LoadModel("levels.rpf", Luxury, "windsor2").Drawables[0].Model.Skeleton!;
        var roof = LoadClips("levels.rpf", Luxury, "va_windsor2").Clips.Single(candidate => candidate.Name == "roof");
        Assert.Equal((16, 16), (Gta6ClipMatch.Fit(roof, windsor).MatchedBones, Gta6ClipMatch.Fit(roof, windsor).AnimatedBones));
        Assert.Equal(["jubilee_hi", "jubilee"], Gta6ClipMatch.CandidateModels("va_jubilee.zcd"));
    }

    static (Vector3 Translation, Quaternion Rotation, Vector3 Scale)[] Pose(Skeleton skeleton, Gta6ClipMotion motion,
        IReadOnlyList<Gta6BoneTrack> tracks, float time)
    {
        var pose = skeleton.Bones.Select(bone =>
        {
            Matrix4x4.Decompose(bone.Local, out var scale, out var rotation, out var translation);
            return (translation, rotation, scale);
        }).ToArray();
        Gta6ClipMatch.Sample(motion, tracks, time, pose);
        return pose;
    }

    // Blend indices are decoded into the viewer's four-weight layout: vehicles address their own skeleton, ped parts
    // the ids their model lists, which are the body's bones.
    [Gta6GameFact]
    public void SkinsVehiclesAndPedPartsToTheirSkeletons()
    {
        var car = LoadModel("levels.rpf", Luxury, "jubilee").Drawables[0];
        int bones = car.Skeleton!.Bones.Count;
        foreach (var geometry in car.Model.Lods.SelectMany(lod => lod))
        {
            Assert.True(geometry.HasPackedBoneWeights && geometry.LayoutMatchesStride());
            Assert.All(geometry.BonePalette.ToArray(), bone => Assert.InRange(bone, 0, bones - 1));
            AssertWeights(geometry);
        }
        Assert.Empty(car.SkinBoneIds);

        var hand = Assert.Single(LoadModel("packs.rpf", "packs/base/models/metapeds_hand", "hand_mr1_000_nude_cull").Drawables);
        Assert.Null(hand.Skeleton);
        var body = MaleBody();
        foreach (var geometry in hand.Model.Lods.SelectMany(lod => lod))
        {
            var ids = hand.SkinBoneIds[geometry];
            Assert.Equal(geometry.BonePalette.Length, ids.Length);
            Assert.All(ids, id => Assert.True(body.IndexOf(id) >= 0));
            Assert.Contains(GtaHash.Joaat("SKEL_L_Finger00"), ids);
            AssertWeights(geometry);
        }
    }

    static void AssertWeights(DrawableGeometry geometry)
    {
        int weights = geometry.OffsetOf(1);
        for (int vertex = 0; vertex < geometry.VertexCount; vertex++)
        {
            var span = geometry.Vertices.AsSpan(vertex * geometry.Stride + weights, 4);
            Assert.Equal(255, span[0] + span[1] + span[2] + span[3]);
        }
    }

    // The canvas shoes are skinned to helper bones of their own whose L/R names are the other way round from the body's
    // (MH_L_* moves the right shoe). Each must follow the foot its vertices are on, not the one its name says, or the shoes
    // stretch between the feet as the legs move.
    [Gta6GameFact]
    public void PartBonesFollowTheSideTheirVerticesAreOn()
    {
        var ped = Gta6PedAssembly.Load(Gta6Folder, Keys, Gta6ClipMatch.DefaultFemaleBody, ["shoescanvas_fr1_000_low_fh_full"]);
        Assert.Empty(ped.Issues);
        float left = ped.ViewSkeleton.FindByName("SKEL_L_Foot")!.Global.Translation.X;
        foreach (var geometry in ped.Drawables[0].Lods[0])
        {
            var positions = geometry.Positions();
            int weights = geometry.OffsetOf(1), slots = geometry.OffsetOf(2);
            var palette = geometry.BonePalette.ToArray();
            for (int vertex = 0; vertex < geometry.VertexCount; vertex++)
                for (int k = 0; k < 4; k++)
                {
                    int at = vertex * geometry.Stride;
                    if (geometry.Vertices[at + weights + k] < 128)
                        continue;
                    string bone = ped.ViewSkeleton.Bones[palette[geometry.Vertices[at + slots + k]]].Name;
                    bool onLeft = Math.Sign(positions[vertex].X) == Math.Sign(left);
                    Assert.True(bone.Contains(onLeft ? "_L_" : "_R_"), $"a {(onLeft ? "left" : "right")} shoe vertex follows {bone}");
                }
        }
    }

    // The default man (Jason) is the body fragment's 560-bone skeleton wearing his kits' default outfit; clips of both kinds
    // play on it. The only part missing from the dump is the body under his shorts.
    [Gta6GameFact]
    public void AssemblesTheDefaultManAndPlaysPedClipsOnHim()
    {
        var ped = Gta6PedAssembly.LoadDefault(Gta6Folder, Keys, female: false);
        Assert.All(ped.Issues, issue => Assert.Contains("was not found", issue));
        Assert.Single(ped.Issues);
        Assert.Equal(560, ped.Skeleton.Bones.Count);
        Assert.Equal(Gta6PedAssembly.DefaultMaleParts, ped.Parts);
        Assert.True(ped.BoundBones > 200, $"{ped.BoundBones} bones bound");
        foreach (var drawable in ped.Drawables)
        {
            Assert.Same(ped.ViewSkeleton, drawable.Skeleton);
            foreach (var geometry in drawable.Lods.SelectMany(lod => lod))
                Assert.All(geometry.BonePalette.ToArray(), bone => Assert.InRange(bone, 0, 559));
        }
        // The parts are modelled on the skeleton's bind pose: the head drawable sits around the head bone.
        var head = ped.ViewSkeleton.FindByName("SKEL_Head")!.Global.Translation;
        var headPositions = ped.Drawables[ped.Parts.ToList().IndexOf("player_story000_01_head_mr1_cau_000_m")].Lods[0]
            .SelectMany(geometry => geometry.Positions()).ToArray();
        var centre = headPositions.Aggregate(Vector3.Zero, (sum, position) => sum + position) / headPositions.Length;
        Assert.True(Vector3.Distance(centre, head) < 0.15f, $"head mesh at {centre}, head bone at {head}");

        var current = LoadClips("anim.rpf", Getups, "gameplay@ai_getup@cop_m@exit@longarm@base@standing@idle@from_knees_left");
        var fit = Gta6ClipMatch.BestClip(current.Clips, ped.ViewSkeleton)!.Value;
        Assert.True(fit.IsConfident && fit.MatchedBones >= fit.AnimatedBones - 2, $"{fit.MatchedBones} of {fit.AnimatedBones}");
        var legacy = Assert.Single(LoadClips("anim.rpf", Getups, "gameplay@ai_getup@_legacy@to_critical_ground").Clips);
        Assert.Equal((89, 133), (Gta6ClipMatch.Fit(legacy, ped.ViewSkeleton).MatchedBones, Gta6ClipMatch.Fit(legacy, ped.ViewSkeleton).AnimatedBones));

        // Posed halfway through, the pelvis has moved and every bone stays finite.
        var motion = fit.Clip.DecodeMotion();
        var tracks = Gta6ClipMatch.Bind(motion, ped.ViewSkeleton);
        var rest = Pose(ped.ViewSkeleton, motion, [], 0);
        var posed = Pose(ped.ViewSkeleton, motion, tracks, fit.Clip.Duration / 2);
        Assert.All(posed, bone => Assert.True(float.IsFinite(bone.Translation.X) && float.IsFinite(bone.Rotation.W)));
        int pelvis = ped.ViewSkeleton.Bones.FindIndex(bone => bone.Name == "SKEL_Pelvis");
        Assert.Contains(tracks, track => track.Bone == pelvis);
        Assert.NotEqual(rest[pelvis], posed[pelvis]);

        Assert.True(Gta6ClipMatch.IsFemale("move_f@generic"));
        Assert.False(Gta6ClipMatch.IsFemale("gameplay@ai_getup@male_generic@base"));
    }

    const string CreaturePoses = "anim/ingame/clip_standard_poses_creatures";

    // Creature kits come from the archive path list: the kit names the body fragment, and its parts follow it.
    [Fact]
    public void FindsCreatureKitsAndTheirBaseParts()
    {
        var kits = Gta6CreatureKits.Find([
            "crb_crane_whooping_m_00", "crb_crane_whooping_m_00_body_00", "crb_crane_whooping_m_00_feather_00",
            "packs/base/models/metapeds_c/crb_crane_whooping_m_00_scapulars_00.zdd", "crb_crane_whooping_m_00.zft",
            "crm_boar_wild_m_00", "crm_boar_wild_m_00_body_00", "crm_boar_wild_m_00_body_07_css_mmgmp", "crm_boar_wild_m_00_eye_00",
            "crm_boar_wild_m_00_fur_body_blood_00", "crm_boar_wild_m_00_fur_body_medium_00", "crm_boar_wild_m_00_teeth_00",
            "crb_chicken_leghorn_f_00", "crb_chicken_leghorn_m_00", "head_mr1_base_000_m_full", "crowbar", "crb_crane_whooping"]);
        Assert.Equal(["crb_chicken_leghorn_f_00", "crb_chicken_leghorn_m_00", "crb_crane_whooping_m_00", "crm_boar_wild_m_00"],
            kits.Select(kit => kit.Name));
        var crane = kits.Single(kit => kit.Name == "crb_crane_whooping_m_00");
        Assert.Equal("crb_crane_whooping", crane.Species);
        Assert.Equal(["crb_crane_whooping_m_00_body_00", "crb_crane_whooping_m_00_feather_00", "crb_crane_whooping_m_00_scapulars_00"],
            crane.BaseParts);
        Assert.Equal(["crm_boar_wild_m_00_body_00", "crm_boar_wild_m_00_eye_00", "crm_boar_wild_m_00_fur_body_medium_00",
            "crm_boar_wild_m_00_teeth_00"], kits.Single(kit => kit.Name == "crm_boar_wild_m_00").BaseParts);
        Assert.True(kits[0].IsFemale);

        // The species is named by the animations, or by the dictionary in either word order.
        Assert.Equal("crb_crane_whooping_m_00", Assert.Single(Gta6CreatureKits.Candidates(kits, "standard_poses@creatures@air@bird@whooping_crane.zcd",
            ["bird_large_land_q5@crb_crane_whooping_idle"])).Name);
        Assert.Equal("crb_crane_whooping_m_00", Assert.Single(Gta6CreatureKits.Candidates(kits, "creatures@bird@whooping_crane@idle.zcd", [])).Name);
        Assert.Equal(["crb_chicken_leghorn_f_00", "crb_chicken_leghorn_m_00"],
            Gta6CreatureKits.Candidates(kits, "creatures@chicken_leghorn@female.zcd", []).Select(kit => kit.Name));
        Assert.Equal(["crb_chicken_leghorn_m_00", "crb_chicken_leghorn_f_00"],
            Gta6CreatureKits.Candidates(kits, "creatures@crb_chicken_leghorn.zcd", []).Select(kit => kit.Name));
        // A dictionary naming only the animal offers every kit of it.
        Assert.Equal("crm_boar_wild_m_00", Assert.Single(Gta6CreatureKits.Candidates(kits, "standard_poses@creatures@land@mammal@boar.zcd", [])).Name);
        Assert.Empty(Gta6CreatureKits.Candidates(kits, "gameplay@ai_getup@male_generic@enter.zcd", ["getup_front"]));
    }

    // The whooping crane's poses play on its kit: the body fragment's skeleton wearing the body, feather and scapular parts.
    [Gta6GameFact]
    public void PlaysTheWhoopingCraneClipsOnItsKit()
    {
        var saved = Rpf9Names.TryLoad(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenSix", "Names", "gta6-paths.txt"));
        IEnumerable<string> names = saved.Count > 0 ? saved.Paths
            : ["crb_crane_whooping_m_00", "crb_crane_whooping_m_00_body_00", "crb_crane_whooping_m_00_feather_00", "crb_crane_whooping_m_00_scapulars_00"];
        var kits = Gta6CreatureKits.Find(names);
        var dictionary = LoadClips("anim.rpf", CreaturePoses, "standard_poses@creatures@air@bird@whooping_crane");
        var animations = dictionary.Clips.SelectMany(clip => clip.Parts).Select(part => part.Animation?.Name).OfType<string>().ToArray();
        Assert.Contains(animations, name => name.Contains("crb_crane_whooping", StringComparison.Ordinal));
        var kit = Gta6CreatureKits.Candidates(kits, dictionary.Name, animations)[0];
        Assert.Equal("crb_crane_whooping_m_00", kit.Name);
        Assert.Equal(["crb_crane_whooping_m_00_body_00", "crb_crane_whooping_m_00_feather_00", "crb_crane_whooping_m_00_scapulars_00"], kit.BaseParts);

        var crane = Gta6PedAssembly.Load(Gta6Folder, Keys, kit.Name, kit.BaseParts);
        Assert.Empty(crane.Issues);
        Assert.Equal(3, crane.Drawables.Count);
        Assert.True(crane.BoundBones > 20, $"{crane.BoundBones} bones bound");
        var fit = Gta6ClipMatch.BestClip(dictionary.Clips.Where(clip => clip.Duration > 0), crane.ViewSkeleton)!.Value;
        Assert.True(fit.IsConfident && fit.MatchedBones >= 100, $"{fit.MatchedBones} of {fit.AnimatedBones}");
        // Nor does the crane fit the default man's skeleton.
        Assert.False(Gta6ClipMatch.Fit(fit.Clip, Gta6PedAssembly.LoadDefault(Gta6Folder, Keys, female: false).ViewSkeleton).IsConfident);
    }

    // Garment bones the body lacks follow the body bone their name points at.
    [Fact]
    public void NamesTheBodyBoneAGarmentBoneFollows()
    {
        Assert.Equal(["SKEL_L_Calf"], Gta6PedAssembly.ProxyNames("GM_L01_L_Calf02_CB"));
        Assert.Equal(["SKEL_Spine3", "SKEL_Spine_Root"], Gta6PedAssembly.ProxyNames("GM_U01_C_Spine3_LB"));
        Assert.Equal(["SKEL_R_UpperArm", "SKEL_R_Clavicle"], Gta6PedAssembly.ProxyNames("GM_U01_R_Delt_F"));
        Assert.Equal(["SKEL_Pelvis"], Gta6PedAssembly.ProxyNames("GM_L01_C_Pelvis_RB"));
        // Shoes are skinned to helper bones of their own, which follow the foot and toes.
        Assert.Equal(["SKEL_L_Foot"], Gta6PedAssembly.ProxyNames("MH_L_Foot"));
        Assert.Equal(["SKEL_R_Toe0", "SKEL_R_Foot"], Gta6PedAssembly.ProxyNames("MH_R_HiToe"));
        Assert.Equal(["SKEL_L_Foot"], Gta6PedAssembly.ProxyNames("MH_L_Shoelace"));
        Assert.Equal(["SKEL_L_Toe0", "SKEL_L_Foot"], Gta6PedAssembly.ProxyNames("Flippers_L_Toe01"));
        Assert.Empty(Gta6PedAssembly.ProxyNames("GM_U01_L_Strap01"));
        Assert.Empty(Gta6PedAssembly.ProxyNames(null));
        Assert.Equal(["metapeds_head_mr", "metapeds_h"], Gta6PedAssembly.PartArchives("head_mr1_base_000_m_full"));
        Assert.Equal(["metapeds_hand", "metapeds_h"], Gta6PedAssembly.PartArchives("hand_mr1_000_nude_cull"));
    }
}
