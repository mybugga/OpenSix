using System.Numerics;

namespace OpenSix.Core.Formats.Gtav;

internal sealed record StaticDrawable(string Name, Vector3 Center, float Radius, Vector4 BoundsMin, Vector4 BoundsMax,
    IReadOnlyList<StaticDrawableShader> Shaders, IReadOnlyList<StaticDrawableLod> Lods)
{
    public DrawableSkeleton? Skeleton { get; init; }
    public DrawableJoints? Joints { get; init; }
    public DrawableLights? Lights { get; init; }
    /// <summary>The embedded collision bound as its openFormats .bound document.</summary>
    public string? Bound { get; init; }
}

internal sealed record StaticDrawableEntry(uint Hash, StaticDrawable Drawable);

internal sealed record StaticDrawableShader(StaticDrawableShaderDefinition Definition, IReadOnlyList<StaticDrawableShaderValue> Values)
{
    public StaticDrawableShader(float useTessellation)
        : this(StaticDrawableFormats.CpvOnly, [new(new Vector4(useTessellation, 0, 0, 0))])
    {
    }
}

internal readonly record struct StaticDrawableShaderValue(Vector4 Vector, StaticDrawableTextureReference? Texture = null);

internal sealed record StaticDrawableTextureReference(string Name, Texture? Embedded = null);

internal sealed record StaticDrawableLod(float Distance, IReadOnlyList<StaticDrawableModel> Models);

/// <summary>A model. Flags holds the bone a rigid model follows; skinned models instead name a bone count.</summary>
internal sealed record StaticDrawableModel(byte Flags, byte DrawMask, IReadOnlyList<StaticDrawableBounds> Bounds,
    IReadOnlyList<StaticDrawableGeometry> Geometries)
{
    public bool Skinned { get; init; }
    public byte BoneCount { get; init; }
}

internal readonly record struct StaticDrawableBounds(Vector3 Min, Vector3 Max);

internal sealed record StaticDrawableGeometry(int ShaderIndex, StaticDrawableVertex[] Vertices, ushort[] Indices)
{
    public byte VertexBufferFlags { get; init; }
    public StaticDrawableVertexLayout Layout { get; init; } = StaticDrawableFormats.Color;
    /// <summary>
    /// Skeleton bone index for each blend index slot of a skinned geometry. A mapping shorter than the model's bone
    /// count is what openFormats calls FLAG_COMPACT_BONE_MAPPING.
    /// </summary>
    public ushort[] BoneIds { get; init; } = [];
}

/// <summary>One vertex. Blend weights, blend indices and colors keep their stored byte order.</summary>
internal readonly record struct StaticDrawableVertex(Vector3 Position, Vector3 Normal, uint Color)
{
    public Vector2 Texcoord { get; init; }
    public Vector4 Tangent { get; init; }
    public uint BlendWeights { get; init; }
    public uint BlendIndices { get; init; }
    public uint Color1 { get; init; }
    public Vector2 Texcoord1 { get; init; }
}
