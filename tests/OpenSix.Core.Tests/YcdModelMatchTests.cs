using System.Numerics;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

public sealed class YcdModelMatchTests
{
    [Fact]
    public void ListsEveryPlayableSegmentByClipName()
    {
        var segments = YcdClipSegment.List(YcdFile.Load(YcdFileTests.Fixture()));
        Assert.Equal(["roof", "roof_list"], segments.Select(segment => segment.Clip.Name));
        Assert.All(segments, segment => Assert.Equal(0, segment.PartIndex));
        Assert.Equal(2f, segments[0].Duration);
        Assert.Equal(3, segments[0].Timeline.FrameCount);
        Assert.Equal(1, segments[0].Timeline.FrameInterval, 9);
        Assert.Equal([(ushort)1], segments[0].BoneTags);
    }

    [Fact]
    public void PrefersTheFirstConfidentSegment()
    {
        var segments = YcdClipSegment.List(YcdFile.Load(YcdFileTests.Fixture()));
        var match = YcdModelMatch.BestSegment(segments, SkeletonWith(1, 2, 3));
        Assert.NotNull(match);
        Assert.Same(segments[0], match.Value.Segment);
        Assert.Equal(1, match.Value.MatchedBones);
        Assert.Equal(1, match.Value.AnimatedBones);
        Assert.True(match.Value.IsConfident);
        Assert.Null(YcdModelMatch.BestSegment(segments, SkeletonWith(7)));
        Assert.Equal(1, YcdModelMatch.CountMatchedBones(SkeletonWith(1, 2), [1, 1, 5]));
    }

    [Theory]
    [InlineData(1, 2, true)]
    [InlineData(2, 2, true)]
    [InlineData(1, 3, false)]
    [InlineData(0, 0, false)]
    [InlineData(0, 4, false)]
    public void ConfidenceNeedsHalfTheAnimatedBones(int matched, int animated, bool confident) =>
        Assert.Equal(confident, YcdModelMatch.IsConfident(matched, animated));

    [Fact]
    public void SuggestsModelsFromTheDictionaryName()
    {
        Assert.Equal(["comet2", "comet2_hi", YcdModelMatch.DefaultMalePed, YcdModelMatch.DefaultFemalePed],
            YcdModelMatch.CandidateModels("va_comet2.ycd"));
        Assert.Equal(["a_c_boar", "a_c_boar_01", "a_c_boar_02", YcdModelMatch.DefaultMalePed, YcdModelMatch.DefaultFemalePed],
            YcdModelMatch.CandidateModels("creatures@boar@amb@world_boar_grazing@base.ycd"));
        Assert.Equal([YcdModelMatch.DefaultMalePed, YcdModelMatch.DefaultFemalePed],
            YcdModelMatch.CandidateModels("move_m@generic_variations@walk.ycd"));
        Assert.Equal(YcdModelMatch.DefaultFemalePed, YcdModelMatch.CandidateModels("move_f@generic.ycd")[0]);
        Assert.Equal(YcdModelMatch.DefaultFemalePed, YcdModelMatch.CandidateModels("AMB@WORLD_HUMAN_POWER_WALKER@FEMALE@BASE.ycd")[0]);
        Assert.Equal("prop_fan_01", YcdModelMatch.CandidateModels("prop_fan_01.ycd")[0]);
        Assert.Equal(["m23_1_prop_m23_1_facility", "m23_1_prop_fan_light", YcdModelMatch.DefaultMalePed, YcdModelMatch.DefaultFemalePed],
            YcdModelMatch.CandidateModels("m23_1_prop_m23_1_facility.ycd", ["M23_1_PROP_FAN_LIGHT", "0x12345678", "walk@a"]));
        Assert.DoesNotContain("walk", YcdModelMatch.CandidateModels("move_m@walk.ycd", ["walk"]));
    }

    [Fact]
    public void FindsPedArchivesByNamePrefix()
    {
        Assert.Equal(["componentpeds_a_m_y.rpf", "streamedpeds_a_m_y.rpf", "componentpeds_a_m.rpf", "streamedpeds_a_m.rpf"],
            YcdModelMatch.PedArchiveNames("a_m_y_business_01"));
        Assert.Equal(["componentpeds_a_c.rpf", "streamedpeds_a_c.rpf"], YcdModelMatch.PedArchiveNames("A_C_BOAR"));
        Assert.Empty(YcdModelMatch.PedArchiveNames("comet2"));
    }

    [Fact]
    public void NamesPedComponentsAndChoosesTheDefaultOutfit()
    {
        Assert.Equal("uppr_000_m", PedComponents.Name(GtaHash.Joaat("uppr_000_m")));
        Assert.Equal("head_012_r", PedComponents.Name(GtaHash.Joaat("head_012_r")));
        Assert.Null(PedComponents.Name(GtaHash.Joaat("a_m_y_business_01")));

        var drawables = new[] { "head_001_r", "jbib_000_u", "uppr_000_m", "head_000_r", "hair_001_r", "hair_000_u", "jbib_001_u" }
            .Select(Component).Append(new Drawable { Name = "prop" }).ToArray();
        var outfit = PedComponents.DefaultOutfit(drawables);
        Assert.Equal(["head_000_r", "hair_000_u", "uppr_000_m", "jbib_000_u"], outfit.Select(drawable => PedComponents.Name(drawable.DictionaryHash)));
        Assert.Empty(PedComponents.DefaultOutfit([new Drawable { Name = "prop" }]));
    }

    static Drawable Component(string name) => new() { Name = name, DictionaryHash = GtaHash.Joaat(name) };

    static Skeleton SkeletonWith(params ushort[] tags)
    {
        var skeleton = new Skeleton();
        for (int i = 0; i < tags.Length; i++)
            skeleton.Bones.Add(new Bone($"bone{i}", tags[i], i - 1, Matrix4x4.Identity));
        return skeleton;
    }
}
