using System.Numerics;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gtav;

/// <summary>
/// A Legacy PC vertex declaration with the standard component types. The components appear in slot order: position,
/// blend weights, blend indices, normal, two colors, two texture coordinates and the tangent.
/// </summary>
internal sealed record StaticDrawableVertexLayout(string Name, uint Mask, byte Stride, byte ElementCount)
{
    public const ulong ComponentTypes = 0x7755555555996996;
    /// <summary>Slots 0 to 7 and the tangent (14), which cover every stock character and weapon declaration.</summary>
    public const uint SupportedSlots = 0x40FF;
    public static readonly int[] SlotSizes = [12, 4, 4, 12, 4, 4, 8, 8, 8, 8, 8, 8, 8, 8, 16, 16];

    public bool HasTexcoord => Has(6);
    public bool HasTangent => Has(14);
    public bool Skinned => Has(1) && Has(2);
    public bool Has(int slot) => (Mask & (1u << slot)) != 0;

    /// <summary>Byte offset of a present slot inside the vertex.</summary>
    public int OffsetOf(int slot)
    {
        int offset = 0;
        for (int index = 0; index < slot; index++)
            if (Has(index))
                offset += SlotSizes[index];
        return offset;
    }

    public static StaticDrawableVertexLayout Create(string name, uint mask)
    {
        if ((mask & ~SupportedSlots) != 0 || (mask & 1) == 0)
            throw new ArgumentException("Unsupported vertex declaration mask.", nameof(mask));
        int stride = 0, count = 0;
        for (int slot = 0; slot < 16; slot++)
            if ((mask & (1u << slot)) != 0)
            {
                stride += SlotSizes[slot];
                count++;
            }
        return new StaticDrawableVertexLayout(name, mask, (byte)stride, (byte)count);
    }
}

internal sealed record StaticDrawableShaderParameter(string Name, byte Register, byte Components, Vector4? DefaultValue = null)
{
    public bool IsSampler => Components == 0;
    public uint Hash { get; } = GtaHash.Joaat(Name);
    /// <summary>The texture an omitted optional sampler refers to; *NULL* leaves it unset.</summary>
    public string? DefaultTexture { get; init; }
    public bool IsOptional => DefaultValue != null || DefaultTexture != null;
}

internal sealed record StaticDrawableShaderDefinition(string Preset, string ShaderName,
    IReadOnlyList<StaticDrawableVertexLayout> Layouts, IReadOnlyList<StaticDrawableShaderParameter> Parameters, byte RenderBucket = 0)
{
    public StaticDrawableShaderDefinition(string preset, string shaderName, StaticDrawableVertexLayout layout,
        IReadOnlyList<StaticDrawableShaderParameter> parameters, byte renderBucket = 0)
        : this(preset, shaderName, [layout], parameters, renderBucket)
    {
    }

    public uint PresetHash { get; } = GtaHash.Joaat(Preset);
    public uint ShaderHash { get; } = GtaHash.Joaat(ShaderName);
    public uint DrawBucketMask => 0xFF00u | (1u << RenderBucket);
    /// <summary>The preset's first declaration, which is its unskinned layout when it has one.</summary>
    public StaticDrawableVertexLayout Layout => Layouts[0];
}

/// <summary>Parameter and declaration layouts for supported Legacy PC shaders.</summary>
internal static partial class StaticDrawableFormats
{
    public static StaticDrawableVertexLayout Color { get; } = new("N8A1D85ED", 0x19, 28, 3);
    public static StaticDrawableVertexLayout Textured { get; } = new("N209731BE", 0x59, 36, 4);
    public static StaticDrawableVertexLayout NormalMapped { get; } = new("N51263BB5", 0x4059, 52, 5);

    /// <summary>
    /// Standard-type declarations named as in OpenIV's shader manager (S prefix for skinned layouts). The name is
    /// what a mesh's VertexDeclaration field carries; the mask decides the vertex row.
    /// </summary>
    public static IReadOnlyList<StaticDrawableVertexLayout> Layouts { get; } =
    [
        Color, Textured, NormalMapped,
        StaticDrawableVertexLayout.Create("S032243A7", 0x07),
        StaticDrawableVertexLayout.Create("NB60E6ACF", 0x11),
        StaticDrawableVertexLayout.Create("SE47D3CB8", 0x1F),
        StaticDrawableVertexLayout.Create("N0D9A0238", 0x41),
        StaticDrawableVertexLayout.Create("N1151D4F0", 0x51),
        StaticDrawableVertexLayout.Create("S1E9F420D", 0x5F),
        StaticDrawableVertexLayout.Create("N35418708", 0x71),
        StaticDrawableVertexLayout.Create("S9B2B42C2", 0x77),
        StaticDrawableVertexLayout.Create("NCE8F80C8", 0x79),
        StaticDrawableVertexLayout.Create("SBED48839", 0x7F),
        StaticDrawableVertexLayout.Create("N495D7713", 0xC1),
        StaticDrawableVertexLayout.Create("ND5912729", 0xD1),
        StaticDrawableVertexLayout.Create("NEB3D83F9", 0xD9),
        StaticDrawableVertexLayout.Create("S91ADE0DE", 0xDF),
        StaticDrawableVertexLayout.Create("N32AB2B5B", 0xF9),
        StaticDrawableVertexLayout.Create("S3FCB0B85", 0xFF),
        StaticDrawableVertexLayout.Create("S9445853F", 0x405F),
        StaticDrawableVertexLayout.Create("N2EA203B6", 0x4079),
        StaticDrawableVertexLayout.Create("SD7D22350", 0x407F),
        StaticDrawableVertexLayout.Create("NC029036A", 0x40D9),
        StaticDrawableVertexLayout.Create("SFB1B35AD", 0x40DF),
        StaticDrawableVertexLayout.Create("NC794193B", 0x40F9),
        StaticDrawableVertexLayout.Create("S12D0183F", 0x40FF),
    ];

    public static StaticDrawableVertexLayout? FindLayout(uint mask) => Layouts.FirstOrDefault(layout => layout.Mask == mask);

    public static StaticDrawableVertexLayout? FindLayout(string name) =>
        Layouts.FirstOrDefault(layout => layout.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    static StaticDrawableVertexLayout[] LayoutsNamed(params string[] names) =>
        names.Select(name => FindLayout(name) ?? throw new InvalidOperationException($"Unknown declaration {name}.")).ToArray();

    static readonly StaticDrawableVertexLayout[] ColorLayouts = LayoutsNamed("N8A1D85ED", "SE47D3CB8");
    static readonly StaticDrawableVertexLayout[] DefaultLayouts = LayoutsNamed("N209731BE", "S1E9F420D", "S032243A7");
    static readonly StaticDrawableVertexLayout[] NormalLayouts = LayoutsNamed("N51263BB5", "S9445853F");
    static readonly StaticDrawableVertexLayout[] SpecLayouts = LayoutsNamed("N209731BE", "S1E9F420D");

    public static StaticDrawableShaderDefinition CpvOnly { get; } = new("cpv_only.sps", "cpv_only", ColorLayouts,
        [new("UseTessellation", 160, 1)]);

    public static StaticDrawableShaderDefinition Default { get; } = new("default.sps", "default", DefaultLayouts,
    [
        new("DiffuseSampler", 0, 0),
        new("matMaterialColorScale", 165, 4, new Vector4(1, 0, 0, 1)),
        new("HardAlphaBlend", 164, 1),
        new("UseTessellation", 163, 1),
        new("WetnessMultiplier", 162, 1, new Vector4(1, 0, 0, 0)),
        new("GlobalAnimUV1", 161, 3, new Vector4(0, 1, 0, 0)),
        new("GlobalAnimUV0", 160, 3, new Vector4(1, 0, 0, 0)),
    ]);

    public static StaticDrawableShaderDefinition Normal { get; } = new("normal.sps", "normal", NormalLayouts,
    [
        new("DiffuseSampler", 0, 0),
        new("BumpSampler", 2, 0),
        new("HardAlphaBlend", 168, 1),
        new("UseTessellation", 167, 1),
        new("WetnessMultiplier", 166, 1, new Vector4(1, 0, 0, 0)),
        new("Bumpiness", 165, 1),
        new("SpecularIntensityMult", 164, 1),
        new("SpecularFalloffMult", 163, 1),
        new("SpecularFresnel", 162, 1),
        new("GlobalAnimUV1", 161, 3, new Vector4(0, 1, 0, 0)),
        new("GlobalAnimUV0", 160, 3, new Vector4(1, 0, 0, 0)),
    ]);

    public static StaticDrawableShaderDefinition NormalSpec { get; } = new("normal_spec.sps", "normal_spec", NormalLayouts,
    [
        new("DiffuseSampler", 0, 0),
        new("BumpSampler", 2, 0),
        new("SpecSampler", 3, 0),
        new("HardAlphaBlend", 167, 1),
        new("UseTessellation", 166, 1),
        new("WetnessMultiplier", 165, 1, new Vector4(1, 0, 0, 0)),
        new("Bumpiness", 164, 1),
        new("SpecMapIntMask", 163, 3),
        new("SpecularIntensityMult", 162, 1),
        new("SpecularFalloffMult", 161, 1),
        new("SpecularFresnel", 160, 1),
    ]);

    public static StaticDrawableShaderDefinition Spec { get; } = new("spec.sps", "spec", SpecLayouts,
    [
        new("DiffuseSampler", 0, 0),
        new("SpecSampler", 2, 0),
        new("HardAlphaBlend", 168, 1),
        new("UseTessellation", 167, 1),
        new("WetnessMultiplier", 166, 1, new Vector4(1, 0, 0, 0)),
        new("SpecMapIntMask", 165, 3),
        new("SpecularIntensityMult", 164, 1),
        new("SpecularFalloffMult", 163, 1),
        new("SpecularFresnel", 162, 1),
        new("GlobalAnimUV1", 161, 3, new Vector4(0, 1, 0, 0)),
        new("GlobalAnimUV0", 160, 3, new Vector4(1, 0, 0, 0)),
    ]);

    public static IReadOnlyList<StaticDrawableShaderDefinition> Shaders { get; } =
    [
        CpvOnly, Default, Normal, NormalSpec, Spec,
        Variant(Default, "custom_default.sps", 0),
        Variant(Default, "default_noedge.sps", 0),
        Variant(Default, "gta_default.sps", 0),
        Variant(Default, "alpha.sps", 1),
        Variant(Default, "cutout.sps", 3),
        Variant(Normal, "gta_normal.sps", 0),
        Variant(Normal, "normal_alpha.sps", 1),
        Variant(Normal, "water_decal.sps", 2),
        Variant(Normal, "normal_cutout.sps", 3),
        Variant(Normal, "normal_screendooralpha.sps", 3),
        Variant(NormalSpec, "normal_spec_alpha.sps", 1),
        Variant(NormalSpec, "normal_spec_cutout.sps", 3),
        Variant(NormalSpec, "normal_spec_screendooralpha.sps", 3),
        Variant(Spec, "gta_spec.sps", 0),
        Variant(Spec, "spec_alpha.sps", 1),
        Variant(Spec, "spec_screendooralpha.sps", 3),
        .. CharacterPresets(),
    ];

    static StaticDrawableShaderDefinition Variant(StaticDrawableShaderDefinition original, string preset, byte renderBucket) =>
        new(preset, original.ShaderName, original.Layouts, original.Parameters, renderBucket);
}
