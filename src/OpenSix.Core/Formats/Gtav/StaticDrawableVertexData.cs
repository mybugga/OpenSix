using System.Buffers.Binary;
using System.Numerics;

namespace OpenSix.Core.Formats.Gtav;

/// <summary>Packs and unpacks the standard-type vertex slots of a Legacy declaration.</summary>
internal static class StaticDrawableVertexData
{
    public static StaticDrawableVertex Read(ReadOnlySpan<byte> data, StaticDrawableVertexLayout layout)
    {
        var tangent = layout.Has(14) ? data[layout.OffsetOf(14)..] : default;
        return new StaticDrawableVertex(Vector3At(data, layout, 0), layout.Has(3) ? Vector3At(data, layout, 3) : default,
            WordAt(data, layout, 4))
        {
            BlendWeights = WordAt(data, layout, 1),
            BlendIndices = WordAt(data, layout, 2),
            Color1 = WordAt(data, layout, 5),
            Texcoord = layout.Has(6) ? Vector2At(data, layout, 6) : default,
            Texcoord1 = layout.Has(7) ? Vector2At(data, layout, 7) : default,
            Tangent = layout.Has(14) ? new Vector4(Finite(tangent, 0), Finite(tangent, 4), Finite(tangent, 8), Finite(tangent, 12)) : default,
        };
    }

    public static void Write(Span<byte> data, StaticDrawableVertexLayout layout, StaticDrawableVertex vertex)
    {
        if (!IsFinite(vertex.Position) || (layout.Has(3) && !IsFinite(vertex.Normal)) ||
            (layout.Has(6) && !IsFinite(vertex.Texcoord)) || (layout.Has(7) && !IsFinite(vertex.Texcoord1)) ||
            (layout.Has(14) && !(IsFinite(new Vector3(vertex.Tangent.X, vertex.Tangent.Y, vertex.Tangent.Z)) && float.IsFinite(vertex.Tangent.W))))
            throw new InvalidDataException("The drawable geometry has a non-finite vertex.");

        WriteFloats(data, layout.OffsetOf(0), [vertex.Position.X, vertex.Position.Y, vertex.Position.Z]);
        WriteWord(data, layout, 1, vertex.BlendWeights);
        WriteWord(data, layout, 2, vertex.BlendIndices);
        if (layout.Has(3))
            WriteFloats(data, layout.OffsetOf(3), [vertex.Normal.X, vertex.Normal.Y, vertex.Normal.Z]);
        WriteWord(data, layout, 4, vertex.Color);
        WriteWord(data, layout, 5, vertex.Color1);
        if (layout.Has(6))
            WriteFloats(data, layout.OffsetOf(6), [vertex.Texcoord.X, vertex.Texcoord.Y]);
        if (layout.Has(7))
            WriteFloats(data, layout.OffsetOf(7), [vertex.Texcoord1.X, vertex.Texcoord1.Y]);
        if (layout.Has(14))
            WriteFloats(data, layout.OffsetOf(14), [vertex.Tangent.X, vertex.Tangent.Y, vertex.Tangent.Z, vertex.Tangent.W]);
    }

    static Vector3 Vector3At(ReadOnlySpan<byte> data, StaticDrawableVertexLayout layout, int slot)
    {
        int offset = layout.OffsetOf(slot);
        return new Vector3(Finite(data, offset), Finite(data, offset + 4), Finite(data, offset + 8));
    }

    static Vector2 Vector2At(ReadOnlySpan<byte> data, StaticDrawableVertexLayout layout, int slot)
    {
        int offset = layout.OffsetOf(slot);
        return new Vector2(Finite(data, offset), Finite(data, offset + 4));
    }

    static uint WordAt(ReadOnlySpan<byte> data, StaticDrawableVertexLayout layout, int slot) =>
        layout.Has(slot) ? BinaryPrimitives.ReadUInt32LittleEndian(data[layout.OffsetOf(slot)..]) : 0;

    static void WriteWord(Span<byte> data, StaticDrawableVertexLayout layout, int slot, uint value)
    {
        if (layout.Has(slot))
            BinaryPrimitives.WriteUInt32LittleEndian(data[layout.OffsetOf(slot)..], value);
    }

    static void WriteFloats(Span<byte> data, int offset, ReadOnlySpan<float> values)
    {
        for (int index = 0; index < values.Length; index++)
            BinaryPrimitives.WriteSingleLittleEndian(data[(offset + index * 4)..], values[index]);
    }

    static float Finite(ReadOnlySpan<byte> data, int offset)
    {
        float value = BinaryPrimitives.ReadSingleLittleEndian(data[offset..]);
        return float.IsFinite(value) ? value : throw new InvalidDataException("The drawable contains a non-finite vertex value.");
    }

    static bool IsFinite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    static bool IsFinite(Vector2 value) => float.IsFinite(value.X) && float.IsFinite(value.Y);
}
