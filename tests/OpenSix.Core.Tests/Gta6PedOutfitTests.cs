using System.Numerics;
using System.Xml.Linq;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

/// <summary>GTA VI peds dressed by their character kits, and their hair (strand setups shown as cards).</summary>
public class Gta6PedOutfitTests
{
    static string Gta6Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    sealed class Gta6GameFactAttribute : FactAttribute
    {
        public Gta6GameFactAttribute()
        {
            if (!File.Exists(Path.Combine(Gta6Folder, "packs.rpf")) || !File.Exists(Path.Combine(Gta6Folder, "anim.rpf")) ||
                !File.Exists(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName)))
                Skip = "The GTA VI Xbox Series files are not available.";
        }
    }

    static Rpf9Keys? keys;
    static Rpf9Keys Keys => keys ??= Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;

    const string Ponytail = "player_story000_00_hairponytail_fr1_000_wavy_l08_non_sb_n";

    static Rpf9Archive Nested(Rpf9Archive top, string path) =>
        top.OpenNested(top.Entries.First(entry => entry.IsArchive && entry.NameHash == Rpf9Names.Hash(path)));

    static Rpf9Entry Resource(Rpf9Archive archive, string name, uint kind) =>
        archive.Entries.First(entry => entry.NameHash == Rpf9Names.Hash(name) && entry.IsResource && entry.Flags == kind);

    // metapeds.psin names the players: player_story000_00 is Lucia, a woman on the female body; _01 is Jason, a man.
    [Gta6GameFact]
    public void MetapedsNameTheStoryPlayers()
    {
        using var packs = Rpf9Archive.Open(Path.Combine(Gta6Folder, "packs.rpf"), Keys);
        var entry = packs.Entries.First(entry => entry.NameHash == Rpf9Names.Hash("packs/base/data/metapeds") && !entry.IsArchive);
        var document = XDocument.Load(new MemoryStream(Gta6PsoXml.Write(Gta6Pso.Load(packs.Extract(entry)), new Gta6PsoNames()).Xml));
        var peds = document.Descendants("Item").Where(item => item.Element("UNK_MEMBER_0xE91FA78E") != null).ToList();
        string? Member(string model, uint member) => peds.First(item => item.Element("UNK_MEMBER_0xE91FA78E")!.Value ==
            $"0x{Rpf9Names.Hash(model):X16}").Element($"UNK_MEMBER_0x{member:X8}")?.Value;
        // Names stored as 32-bit (joaat) or 64-bit (MurmurHash3, as archive paths) hashes.
        void Names(string name, string? value) => Assert.Contains(value, (string[])[$"0x{GtaHash.Joaat(name):X8}", $"0x{Rpf9Names.Hash(name):X16}"]);
        Names("lucia", Member(Gta6PedAssembly.LuciaModel, 0x877619B0));
        Names("jason", Member(Gta6PedAssembly.JasonModel, 0x877619B0));
        Names(Gta6ClipMatch.DefaultFemaleBody, Member(Gta6PedAssembly.LuciaModel, 0x93124EBD));
        Names(Gta6ClipMatch.DefaultMaleBody, Member(Gta6PedAssembly.JasonModel, 0x93124EBD));
    }

    // Each player's default outfit resolves through kit inheritance to drawables of the part archives: every one loads
    // but the parts this dump lacks (the body under the clothes, Lucia's invisible bra).
    [Gta6GameFact]
    public void KitsDressThePlayersInTheirDefaultOutfits()
    {
        foreach (var (model, absent, expected) in (ReadOnlySpan<(string, int, string[])>)[
            (Gta6PedAssembly.LuciaModel, 3, [Ponytail + "_full", "shortsjeans_fr1_001_regular_mw_high_full", "cs_iris_tanktopcropped_fr1_000_slim_un_full",
                "shoessneakers_fr1_027_mid_fh_full", "player_story000_00_browsangle_fr1_000_medium_n_full", "player_story000_00_lashesnatural_fr1_000_full"]),
            (Gta6PedAssembly.JasonModel, 1, ["cs_jason_haircaesar_mr1_000_straight_l02_non_sf_n_full", "shortscargo_mr1_001_regular_mw_long_full",
                "tshirtcrewneck_mr1_012_regular_cc_un_short_full", "player_story000_01_beardstubble_mr1_000_straight_l02_m_full"]),
        ])
        {
            var outfits = Gta6PedAssembly.Outfits(Gta6Folder, Keys, model);
            Assert.True(outfits.Count > 200, $"{model}: {outfits.Count} outfits");
            Assert.True(outfits[0].IsDefault);
            var parts = Gta6PedAssembly.OutfitParts(Gta6Folder, Keys, model);
            var drawables = parts.Select(part => part.Drawable).ToHashSet();
            Assert.All(expected, name => Assert.Contains(Rpf9Names.Hash(name), drawables));
            Assert.Contains(parts, part => part.Category == GtaHash.Joaat("hair"));
            Assert.Contains(parts, part => part.Face != 0);

            using var packs = Rpf9Archive.Open(Path.Combine(Gta6Folder, "packs.rpf"), Keys);
            var archives = Gta6PedAssembly.PartArchiveNames.Select(name => Nested(packs, "packs/base/models/" + name)).ToList();
            try
            {
                int missing = 0;
                foreach (var part in parts)
                {
                    var found = archives.Select(archive => (archive, entry: archive.Entries.FirstOrDefault(entry => entry.NameHash == part.Drawable &&
                        entry.IsResource && Gta6DrawableFile.IsDrawableKind(entry.Flags)))).FirstOrDefault(pair => pair.entry != null);
                    if (found.entry == null)
                    {
                        missing++;
                        continue;
                    }
                    var file = Gta6DrawableFile.Load(found.archive.Extract(found.entry), found.entry.ResourceFlags!.Value, found.entry.Flags);
                    Assert.Empty(file.Issues);
                    Assert.Single(file.Drawables);
                }
                Assert.Equal(absent, missing);
            }
            finally
            {
                archives.ForEach(archive => archive.Dispose());
            }
        }
    }

    // A groom drawable is a one-triangle placeholder; its hair is strand setups the characters' asset map links to it,
    // guide strands rooted on a growth mesh in the ped's bind pose, bound to BM_Head.
    [Gta6GameFact]
    public void HairIsStrandsTheAssetMapLinksToTheGroomPart()
    {
        using var packs = Rpf9Archive.Open(Path.Combine(Gta6Folder, "packs.rpf"), Keys);
        Gta6SecondaryMotionAssetMap map;
        using (var maps = Nested(packs, "packs/base/secondary_motion/characters_secondary_motion_asset_map"))
        {
            var entry = maps.Entries.Single(entry => entry.IsResource && entry.Flags == Gta6SecondaryMotionAssetMap.ResourceKind);
            map = Gta6SecondaryMotionAssetMap.Load(maps.Extract(entry), entry.ResourceFlags!.Value);
        }
        Assert.True(map.Assets.Count > 1000, $"{map.Assets.Count} models");
        var layers = map.SetupsOf(Rpf9Names.Hash(Ponytail + "_full"));
        Assert.Equal(6, layers.Count);
        Assert.Contains(Rpf9Names.Hash(Ponytail + "_base"), layers);

        using (var player = Nested(packs, "packs/base/models/metapeds_player"))
        {
            var entry = player.Entries.First(entry => entry.NameHash == Rpf9Names.Hash(Ponytail + "_full") && entry.IsResource);
            var stub = Assert.Single(Gta6DrawableFile.Load(player.Extract(entry), entry.ResourceFlags!.Value, entry.Flags).Drawables);
            var positions = stub.Model.Lods[0].SelectMany(geometry => geometry.Positions()).ToArray();
            Assert.Equal(3, positions.Length);
        }

        using var setups = Nested(packs, "packs/base/secondary_motion/characters_secondary_motion");
        var baseEntry = Resource(setups, Ponytail + "_base", Gta6HairSetup.ResourceKind);
        var hair = Gta6HairSetup.Read(setups.Extract(baseEntry), baseEntry.ResourceFlags!.Value)!;
        Assert.Equal((333, 30), (hair.StrandCount, hair.PointsPerStrand));
        Assert.Equal(490 * 3, hair.GrowthTriangles.Length);
        Assert.Equal([GtaHash.Joaat("BM_Head")], hair.BoneIds);
        const float tolerance = 0.002f;
        for (int strand = 0; strand < hair.StrandCount; strand++)
        {
            var root = hair.Strand(strand)[0];
            Assert.True(Vector3.Min(root, hair.RootsMinimum - new Vector3(tolerance)) == hair.RootsMinimum - new Vector3(tolerance) &&
                Vector3.Max(root, hair.RootsMaximum + new Vector3(tolerance)) == hair.RootsMaximum + new Vector3(tolerance), $"root {root}");
        }
        var (low, high) = Extent(hair.Points);
        Assert.True((high - low).Length() > 0.1f, $"hair spans {high - low}");
        // Neighbouring points of a strand lie millimetres apart: strands, not noise.
        for (int strand = 0; strand < hair.StrandCount; strand++)
        {
            var points = hair.Strand(strand);
            for (int k = 1; k < points.Length; k++)
                Assert.InRange(Vector3.Distance(points[k - 1], points[k]), 0, 0.02f);
        }

        var cards = hair.ToCards(0);
        var (cardLow, cardHigh) = Extent(cards.SelectMany(card => card.Geometry.Positions()));
        Assert.True((cardHigh - cardLow).Length() > 0.1f);
        Assert.All(cards, card =>
        {
            Assert.True(card.Geometry.HasPackedBoneWeights && card.Geometry.LayoutMatchesStride());
            Assert.Equal([GtaHash.Joaat("BM_Head")], card.BoneIds);
            Assert.All(card.Geometry.Indices, index => Assert.InRange(index, 0, card.Geometry.VertexCount - 1));
        });
    }

    // Lucia wears her ponytail, brows and lashes as cards over her head, skinned to it: posed by a clip, every hair point
    // keeps its distance to the head bone.
    [Gta6GameFact]
    public void HairFollowsTheHeadWhenPosed()
    {
        var ped = Gta6PedAssembly.LoadDefault(Gta6Folder, Keys, female: true);
        Assert.All(ped.Issues, issue => Assert.Contains("was not found", issue));
        Assert.Equal(Gta6PedAssembly.DefaultFemaleParts, ped.Parts);
        var skeleton = ped.ViewSkeleton;
        var head = skeleton.FindByName("SKEL_Head")!;
        foreach (string groom in (string[])[Ponytail + "_full", "player_story000_00_browsangle_fr1_000_medium_n_full",
            "player_story000_00_lashesnatural_fr1_000_full"])
        {
            var hair = ped.Drawables[ped.Parts.ToList().IndexOf(groom)];
            var points = hair.Lods[0].SelectMany(geometry => geometry.Positions()).ToArray();
            Assert.True(points.Length > 100, $"{groom}: {points.Length} points");
            var (low, high) = Extent(points);
            Assert.True((high - low).Length() > 0.03f, $"{groom} spans {high - low}");
            // In the bind pose the hair is on the head.
            Assert.True(Vector3.Distance((low + high) / 2, head.Global.Translation) < 0.2f);
        }

        using var anim = Rpf9Archive.Open(Path.Combine(Gta6Folder, "anim.rpf"), Keys);
        using var getups = Nested(anim, "anim/ingame/gameplay/clip_ai_getup");
        var entry = Resource(getups, "gameplay@ai_getup@cop_m@exit@longarm@base@standing@idle@from_knees_left", Gta6ClipDictionary.ResourceKind);
        var clips = Gta6ClipDictionary.Load(getups.Extract(entry), entry.ResourceFlags!.Value);
        var clip = Gta6ClipMatch.BestClip(clips.Clips, skeleton)!.Value.Clip;
        var motion = clip.DecodeMotion();
        var pose = skeleton.Bones.Select(bone =>
        {
            Matrix4x4.Decompose(bone.Local, out var scale, out var rotation, out var translation);
            return (translation, rotation, scale);
        }).ToArray();
        Gta6ClipMatch.Sample(motion, Gta6ClipMatch.Bind(motion, skeleton), clip.Duration / 2, pose);
        var posed = new Matrix4x4[skeleton.Bones.Count];
        for (int i = 0; i < posed.Length; i++)
        {
            var local = Matrix4x4.CreateScale(pose[i].scale) * Matrix4x4.CreateFromQuaternion(pose[i].rotation) * Matrix4x4.CreateTranslation(pose[i].translation);
            posed[i] = skeleton.Bones[i].Parent >= 0 ? local * posed[skeleton.Bones[i].Parent] : local;
        }
        int headIndex = skeleton.Bones.IndexOf(head);
        Assert.True(Vector3.Distance(posed[headIndex].Translation, head.Global.Translation) > 0.2f, "the clip moves the head");

        // Most strands are bound to BM_Head alone (a child of SKEL_Head); those at the nape and ears also follow the neck,
        // cheek and ear bones.
        int headBone = skeleton.Bones.IndexOf(skeleton.FindByName("BM_Head")!);
        int rigid = 0;
        var ponytail = ped.Drawables[ped.Parts.ToList().IndexOf(Ponytail + "_full")];
        foreach (var geometry in ponytail.Lods[0])
        {
            var positions = geometry.Positions();
            var palette = geometry.BonePalette.ToArray();
            int weights = geometry.OffsetOf(1), slots = geometry.OffsetOf(2);
            for (int vertex = 0; vertex < geometry.VertexCount; vertex += 7)
            {
                var skinned = Vector3.Zero;
                bool onHead = true;
                for (int k = 0; k < 4; k++)
                {
                    int at = vertex * geometry.Stride;
                    float weight = geometry.Vertices[at + weights + k] / 255f;
                    if (weight <= 0)
                        continue;
                    int bone = palette[geometry.Vertices[at + slots + k]];
                    onHead &= bone == headBone;
                    Matrix4x4.Invert(skeleton.Bones[bone].Global, out var inverse);
                    skinned += Vector3.Transform(positions[vertex], inverse * posed[bone]) * weight;
                }
                float bind = Vector3.Distance(positions[vertex], head.Global.Translation);
                float now = Vector3.Distance(skinned, posed[headIndex].Translation);
                if (onHead)
                {
                    rigid++;
                    Assert.InRange(now, bind - 0.002f, bind + 0.002f);
                }
                else
                    Assert.InRange(now, bind - 0.1f, bind + 0.1f);
            }
        }
        Assert.True(rigid > 1000, $"{rigid} points on the head alone");
    }

    // The game grows its strands between the guides of each growth triangle (the low byte of section 18 says how many):
    // the ponytail's base layer is 333 guides and 9,981 grown strands. The cards grow strands too, filling the gaps the
    // guides leave, and stay near the bounds of the guides (they are ribbons a centimetre or two wide); their texture
    // coordinates address the strand texture.
    [Gta6GameFact]
    public void HairGrowsStrandsBetweenItsGuides()
    {
        using var packs = Rpf9Archive.Open(Path.Combine(Gta6Folder, "packs.rpf"), Keys);
        using var setups = Nested(packs, "packs/base/secondary_motion/characters_secondary_motion");
        var entry = Resource(setups, Ponytail + "_base", Gta6HairSetup.ResourceKind);
        var hair = Gta6HairSetup.Read(setups.Extract(entry), entry.ResourceFlags!.Value)!;
        Assert.Equal(490, hair.TriangleDensity.Length);
        Assert.Equal(333 + 9981, hair.RenderStrandCount);

        var cards = hair.ToCards(0);
        // Each strand is a ribbon of two vertices per point (at most 12 points); the growth mesh is the last geometry.
        int ribbonVertices = cards.Take(cards.Count - 1).Sum(card => card.Geometry.VertexCount);
        int drawn = ribbonVertices / (Math.Min(hair.PointsPerStrand, 12) * 2);
        Assert.True(drawn >= 1.5 * hair.StrandCount, $"{drawn} strands drawn for {hair.StrandCount} guides");
        Assert.Equal(hair.StrandCount, cards[^1].Geometry.VertexCount);
        var (low, high) = Extent(hair.Points);
        var (cardLow, cardHigh) = Extent(cards.SelectMany(card => card.Geometry.Positions()));
        Assert.True(Vector3.Distance(low, cardLow) < 0.03f && Vector3.Distance(high, cardHigh) < 0.03f, $"cards {cardLow}–{cardHigh}, guides {low}–{high}");
        Assert.All(cards.SelectMany(card => card.Geometry.TexCoords()!), uv => Assert.True(uv.X is >= 0 and <= 1 && uv.Y is >= 0 and <= 1, $"{uv}"));
    }

    static (Vector3 Low, Vector3 High) Extent(IEnumerable<Vector3> points) => points.Aggregate(
        (Low: new Vector3(float.MaxValue), High: new Vector3(float.MinValue)), (box, point) => (Vector3.Min(box.Low, point), Vector3.Max(box.High, point)));
}
