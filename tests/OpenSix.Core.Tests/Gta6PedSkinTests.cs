using System.Numerics;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Tests;

/// <summary>GTA VI peds' bare skin hidden under their clothes by the garments' body masks.</summary>
public class Gta6PedSkinTests
{
    static string Gta6Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    sealed class Gta6PedFactAttribute : FactAttribute
    {
        public Gta6PedFactAttribute()
        {
            if (!File.Exists(Path.Combine(Gta6Folder, "packs.rpf")) || !File.Exists(Path.Combine(Gta6Folder, "anim.rpf")) ||
                !Directory.Exists(Path.Combine(Gta6Folder, "data", "ttdb")) || !File.Exists(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName)))
                Skip = "The GTA VI Xbox Series files are not available.";
        }
    }

    static Rpf9Keys? keys;
    static Rpf9Keys Keys => keys ??= Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
    static readonly Lazy<Gta6TextureDatabase> database = new(() => new Gta6TextureDatabase(Gta6Folder));

    const string Locomotion = "anim/ingame/gameplay/locomotion/clip_";
    static readonly ulong JasonTShirtTan = 0x8B434E7A925FC632, JasonTShirtHair = 0xACBBC02B0E4C3EFB, LuciaTopTan = 0x24BBF578481642D9;

    // A garment's kit state names its body masks (suntanmask, haircullmask) beside its drawable; parts without them (the
    // head, the body) have none.
    [Gta6PedFact]
    public void KitsGiveGarmentsTheirBodyMasks()
    {
        var jason = Gta6PedAssembly.OutfitParts(Gta6Folder, Keys, Gta6PedAssembly.JasonModel);
        var shirt = jason.Single(part => part.Drawable == Rpf9Names.Hash("tshirtcrewneck_mr1_012_regular_cc_un_short_full"));
        Assert.Equal((JasonTShirtTan, JasonTShirtHair), (shirt.SunTanMask, shirt.HairCullMask));
        var shorts = jason.Single(part => part.Drawable == Rpf9Names.Hash("shortscargo_mr1_001_regular_mw_long_full"));
        Assert.Equal((0x91817DEE565C4318UL, 0xD029E5D5B47261BEUL), (shorts.SunTanMask, shorts.HairCullMask));
        Assert.All(jason.Where(part => part.Category is Gta6BodyMasks.HandsCategory or Gta6BodyMasks.FeetCategory),
            part => Assert.Equal((0UL, 0UL), (part.SunTanMask, part.HairCullMask)));
        var lucia = Gta6PedAssembly.OutfitParts(Gta6Folder, Keys, Gta6PedAssembly.LuciaModel);
        Assert.Equal(LuciaTopTan, lucia.Single(part => part.Drawable == Rpf9Names.Hash("cs_iris_tanktopcropped_fr1_000_slim_un_full")).SunTanMask);
    }

    // The masks are laid out in the body parts' third texture coordinates: the T-shirt's marks Jason's chest, back and
    // upper arms covered (green channel, the hands kit's part) and leaves his hands and forearms bare.
    [Gta6PedFact]
    public void BodyMasksLieOverTheSkinTheGarmentCovers()
    {
        var ped = Gta6PedAssembly.LoadDefault(Gta6Folder, Keys, female: false, textures: database.Value);
        var arms = ped.Sources.Single(part => part.Name == "hand_mr1_000_nude_cull");
        var masks = Gta6BodyMasks.Load(database.Value, [JasonTShirtTan]);
        Assert.Equal(1, masks.MaskCount);
        int channel = Gta6BodyMasks.Channel(Gta6BodyMasks.HandsCategory);
        int chest = 0, chestCovered = 0, hands = 0, handsCovered = 0;
        foreach (var geometry in arms.Model.Lods.SelectMany(lod => lod))
        {
            var uvs = arms.MaskTexCoords[geometry];
            Assert.Equal(geometry.VertexCount, uvs.Length);
            var positions = geometry.Positions();
            for (int vertex = 0; vertex < positions.Length; vertex++)
            {
                var position = positions[vertex];
                if (Math.Abs(position.X) < 0.12f && position.Z is > 0.2f and < 0.4f)
                {
                    chest++;
                    chestCovered += masks.Covers(channel, uvs[vertex]) ? 1 : 0;
                }
                else if (Math.Abs(position.X) > 0.45f)
                {
                    hands++;
                    handsCovered += masks.Covers(channel, uvs[vertex]) ? 1 : 0;
                }
            }
        }
        Assert.True(chestCovered > chest * 0.95, $"{chestCovered} of {chest} chest vertices covered");
        Assert.True(hands > 1000 && handsCovered == 0, $"{handsCovered} of {hands} hand and forearm vertices covered");
    }

    // Jason's chest and shoulders poked through his T-shirt. Dressed by his kits, the skin under his clothes is gone, in the
    // bind pose and halfway through a walk; what is left of his arms below the sleeves and his legs below the shorts is
    // whole, as is Lucia's midriff between her cropped top and her shorts.
    [Gta6PedFact]
    public void SkinDoesNotShowThroughClothes()
    {
        foreach (bool female in (ReadOnlySpan<bool>)[false, true])
        {
            var ped = Gta6PedAssembly.LoadDefault(Gta6Folder, Keys, female, textures: database.Value);
            Assert.All(ped.Issues, issue => Assert.Contains("was not found", issue));
            var bare = Gta6PedAssembly.Assemble(ped.Name, ped.Skeleton, ped.Sources);
            var walk = WalkClip(female, ped.ViewSkeleton);
            var rest = Skinning(ped.ViewSkeleton, null, 0);
            var walking = Skinning(ped.ViewSkeleton, walk, walk.Duration / 2);
            int bindBefore = Poking(bare, rest), bindAfter = Poking(ped, rest);
            int walkBefore = Poking(bare, walking), walkAfter = Poking(ped, walking);
            string who = female ? "Lucia" : "Jason";
            Assert.True(walkBefore > 100, $"{who}: {walkBefore} skin triangles poke through her clothes unhidden");
            if (female)
                Assert.True(bindAfter == 0 && walkAfter < walkBefore * 0.6, $"{who}: {bindBefore} → {bindAfter} poking in the bind pose, {walkBefore} → {walkAfter} walking");
            else
                Assert.True(bindAfter <= 5 && walkAfter < walkBefore / 4, $"{who}: {bindBefore} → {bindAfter} poking in the bind pose, {walkBefore} → {walkAfter} walking");

            // Bare skin clear of the clothes stays: the hands and forearms, the shins, Lucia's midriff.
            int Kept(Gta6Ped of, Func<Vector3, bool> where) => SkinTriangles(of, rest).Count(triangle => where(triangle.Centre));
            bool Forearm(Vector3 at) => Math.Abs(at.X) > 0.4f && at.Z > -0.1f;
            bool Shin(Vector3 at) => at.Z is > -0.75f and < -0.55f;
            bool Midriff(Vector3 at) => at.Z is > 0.07f and < 0.1f && at.Y < 0;
            Assert.Equal(Kept(bare, Forearm), Kept(ped, Forearm));
            Assert.Equal(Kept(bare, Shin), Kept(ped, Shin));
            if (female)
                Assert.Equal(Kept(bare, Midriff), Kept(ped, Midriff));
            Assert.True(SkinTriangles(ped, rest).Count() < SkinTriangles(bare, rest).Count() * 0.8);
        }
    }

    static Gta6Clip WalkClip(bool female, Skeleton skeleton)
    {
        string dictionary = female ? "gameplay@locomotion@female_character@lucia@normal@standing@walk_start@pa@stance_neutral"
            : "gameplay@locomotion@male_character@jason@normal@standing@walk_start@pa@stance_neutral";
        using var anim = Rpf9Archive.Open(Path.Combine(Gta6Folder, "anim.rpf"), Keys);
        using var clips = anim.OpenNested(anim.Entries.First(entry => entry.IsArchive &&
            entry.NameHash == Rpf9Names.Hash(Locomotion + (female ? "female_character" : "male_character"))));
        var entry = clips.Entries.First(entry => entry.NameHash == Rpf9Names.Hash(dictionary) && entry.IsResource && entry.Flags == Gta6ClipDictionary.ResourceKind);
        return Gta6ClipMatch.BestClip(Gta6ClipDictionary.Load(clips.Extract(entry), entry.ResourceFlags!.Value).Clips, skeleton)!.Value.Clip;
    }

    // Each bone's skinning matrix (inverse bind pose times posed), the skeleton posed by a clip at a time, or in its bind pose.
    static Matrix4x4[] Skinning(Skeleton skeleton, Gta6Clip? clip, float time)
    {
        var pose = skeleton.Bones.Select(bone =>
        {
            Matrix4x4.Decompose(bone.Local, out var scale, out var rotation, out var translation);
            return (translation, rotation, scale);
        }).ToArray();
        if (clip != null)
        {
            var motion = clip.DecodeMotion();
            Gta6ClipMatch.Sample(motion, Gta6ClipMatch.Bind(motion, skeleton), time, pose);
        }
        var posed = new Matrix4x4[pose.Length];
        var result = new Matrix4x4[pose.Length];
        for (int i = 0; i < pose.Length; i++)
        {
            var local = Matrix4x4.CreateScale(pose[i].scale) * Matrix4x4.CreateFromQuaternion(pose[i].rotation) * Matrix4x4.CreateTranslation(pose[i].translation);
            posed[i] = skeleton.Bones[i].Parent >= 0 ? local * posed[skeleton.Bones[i].Parent] : local;
            Matrix4x4.Invert(skeleton.Bones[i].Global, out var inverse);
            result[i] = inverse * posed[i];
        }
        return result;
    }

    static Vector3[] Skin(DrawableGeometry geometry, Matrix4x4[] skinning)
    {
        var positions = geometry.Positions();
        var palette = geometry.BonePalette.ToArray();
        int weights = geometry.OffsetOf(1), slots = geometry.OffsetOf(2);
        var result = new Vector3[positions.Length];
        for (int vertex = 0; vertex < positions.Length; vertex++)
        {
            var sum = Vector3.Zero;
            for (int k = 0; k < 4; k++)
            {
                int at = vertex * geometry.Stride;
                if (geometry.Vertices[at + weights + k] is > 0 and var weight)
                    sum += Vector3.Transform(positions[vertex], skinning[palette[geometry.Vertices[at + slots + k]]]) * (weight / 255f);
            }
            result[vertex] = sum;
        }
        return result;
    }

    static bool IsSkin(string part) => part.StartsWith("hand_", StringComparison.Ordinal) || part.StartsWith("feet_", StringComparison.Ordinal);

    static bool IsClothing(string part) => !IsSkin(part) &&
        !((string[])["head", "teeth", "hair", "brows", "lashes", "beard", "necklace", "bracelet", "piercing", "eyes"]).Any(part.Contains);

    static IEnumerable<(Vector3 A, Vector3 B, Vector3 C, Vector3 Centre)> Triangles(Gta6Ped ped, Matrix4x4[] skinning, Func<string, bool> parts)
    {
        for (int i = 0; i < ped.Drawables.Count; i++)
        {
            if (!parts(ped.Parts[i]))
                continue;
            foreach (var geometry in ped.Drawables[i].Lods[0])
            {
                var positions = Skin(geometry, skinning);
                for (int t = 0; t + 2 < geometry.Indices.Length; t += 3)
                {
                    var (a, b, c) = (positions[geometry.Indices[t]], positions[geometry.Indices[t + 1]], positions[geometry.Indices[t + 2]]);
                    yield return (a, b, c, (a + b + c) / 3);
                }
            }
        }
    }

    static IEnumerable<(Vector3 A, Vector3 B, Vector3 C, Vector3 Centre)> SkinTriangles(Gta6Ped ped, Matrix4x4[] skinning) =>
        Triangles(ped, skinning, IsSkin);

    // Skin triangles in front of the clothes: a garment lies within 3 cm behind the skin, and none within 5 cm in front of it
    // (skin poking through an inner layer, a shoe's lining say, stays hidden by the outer one).
    static int Poking(Gta6Ped ped, Matrix4x4[] skinning)
    {
        var clothes = Triangles(ped, skinning, IsClothing).ToList();
        const float cell = 0.03f;
        var grid = new Dictionary<(int, int, int), List<int>>();
        (int, int, int) Key(Vector3 point) => ((int)MathF.Floor(point.X / cell), (int)MathF.Floor(point.Y / cell), (int)MathF.Floor(point.Z / cell));
        for (int i = 0; i < clothes.Count; i++)
        {
            var (low, high) = (Key(Vector3.Min(clothes[i].A, Vector3.Min(clothes[i].B, clothes[i].C))), Key(Vector3.Max(clothes[i].A, Vector3.Max(clothes[i].B, clothes[i].C))));
            for (int x = low.Item1; x <= high.Item1; x++)
                for (int y = low.Item2; y <= high.Item2; y++)
                    for (int z = low.Item3; z <= high.Item3; z++)
                    {
                        if (!grid.TryGetValue((x, y, z), out var list))
                            grid[(x, y, z)] = list = [];
                        list.Add(i);
                    }
        }
        bool Hits(Vector3 origin, Vector3 direction, float reach)
        {
            var end = origin + direction * reach;
            var (low, high) = (Key(Vector3.Min(origin, end)), Key(Vector3.Max(origin, end)));
            for (int x = low.Item1; x <= high.Item1; x++)
                for (int y = low.Item2; y <= high.Item2; y++)
                    for (int z = low.Item3; z <= high.Item3; z++)
                        foreach (int i in grid.GetValueOrDefault((x, y, z)) ?? [])
                            if (Ray(origin, direction, clothes[i]) is float distance && distance >= 0 && distance <= reach)
                                return true;
            return false;
        }
        int poking = 0;
        foreach (var (a, b, c, centre) in SkinTriangles(ped, skinning))
        {
            var normal = Vector3.Cross(b - a, c - a);
            if (normal.LengthSquared() < 1e-14f)
                continue;
            normal = Vector3.Normalize(normal);
            if (Hits(centre, -normal, 0.03f) && !Hits(centre, normal, 0.05f))
                poking++;
        }
        return poking;
    }

    static float? Ray(Vector3 origin, Vector3 direction, (Vector3 A, Vector3 B, Vector3 C, Vector3 Centre) triangle)
    {
        var edge1 = triangle.B - triangle.A;
        var edge2 = triangle.C - triangle.A;
        var p = Vector3.Cross(direction, edge2);
        float determinant = Vector3.Dot(edge1, p);
        if (MathF.Abs(determinant) < 1e-12f)
            return null;
        var s = origin - triangle.A;
        float u = Vector3.Dot(s, p) / determinant;
        var q = Vector3.Cross(s, edge1);
        float v = Vector3.Dot(direction, q) / determinant;
        return u < 0 || v < 0 || u + v > 1 ? null : Vector3.Dot(edge2, q) / determinant;
    }
}
