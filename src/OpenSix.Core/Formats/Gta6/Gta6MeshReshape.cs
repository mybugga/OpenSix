using System.Buffers.Binary;
using System.Numerics;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// Moves the vertices of a GTA VI drawable (a head, say) without changing anything else about it: the same vertex count
/// and order, texture coordinates, skinning, triangles and meshlets, so per-vertex data kept beside it (a head's facial
/// identity, <c>.zfid</c>) still lines up, and the resource stays exactly as large. The packed positions are rewritten
/// (their quantization redone), each normal and tangent turned as much as the surface turned there, the meshlets'
/// bounding spheres and the models' and drawable's bounds redone. Also reads and writes facial identities' vectors.
/// </summary>
public static class Gta6MeshReshape
{
    const int PackedPositionHeader = 0x80;

    /// <summary>A drawable's vertex positions (model space): per level of detail, per geometry (models in order).</summary>
    public static Vector3[][][] ReadPositions(byte[] data, ulong flags, uint kind)
    {
        var resource = new Gta6Resource(data, flags);
        return [.. Geometries(resource, Drawable(resource, kind)).Select(lod => lod.Select(geometry => ReadPositions(resource, geometry).Positions).ToArray())];
    }

    /// <summary>
    /// The drawable with its vertices at <paramref name="positions"/> (as <see cref="ReadPositions"/> gives them: every
    /// geometry, each with as many positions as it has vertices). The result is as long as <paramref name="data"/>. Moved
    /// vertices are packed to <paramref name="precision"/> metres (0: the format's full precision); normals that turn less
    /// than <paramref name="minimumTurn"/> degrees are kept as they are.
    /// </summary>
    public static byte[] WithPositions(byte[] data, ulong flags, uint kind, Vector3[][][] positions, float precision = 0, float minimumTurn = 1.5f)
    {
        var resource = new Gta6Resource(data, flags);
        long drawable = Drawable(resource, kind);
        var geometries = Geometries(resource, drawable);
        if (positions.Length != geometries.Length || positions.Zip(geometries).Any(pair => pair.First.Length != pair.Second.Length))
            throw new ArgumentException("The positions must give every geometry of every level of detail.", nameof(positions));
        var output = (byte[])data.Clone();
        var oldLow = new Vector3(float.MaxValue);
        var oldHigh = new Vector3(float.MinValue);
        var newLow = new Vector3(float.MaxValue);
        var newHigh = new Vector3(float.MinValue);
        for (int lod = 0; lod < geometries.Length; lod++)
        {
            for (int g = 0; g < geometries[lod].Length; g++)
            {
                long geometry = geometries[lod][g];
                var (old, stream, vertexData) = ReadPositions(resource, geometry);
                var moved = positions[lod][g];
                if (moved.Length != old.Length)
                    throw new ArgumentException($"LOD {lod} geometry {g} has {old.Length:N0} vertices, not {moved.Length:N0}.", nameof(positions));
                var triangles = ReadTriangles(resource, geometry);
                WritePositions(output, vertexData, stream, moved, precision, old);
                TurnNormals(resource, output, geometry, old, moved, triangles, minimumTurn);
                RedoMeshlets(resource, output, geometry, moved);
                if (lod == 0)
                {
                    (oldLow, oldHigh) = (Vector3.Min(oldLow, Low(old)), Vector3.Max(oldHigh, High(old)));
                    (newLow, newHigh) = (Vector3.Min(newLow, Low(moved)), Vector3.Max(newHigh, High(moved)));
                }
            }
            RedoModelBounds(resource, output, drawable, lod, positions[lod]);
        }
        // The drawable's bounds keep their margins around the most detailed level.
        if (oldLow.X != float.MaxValue)
        {
            var at = output.AsSpan((int)drawable);
            var low = Gta6Resource.ReadVector3(at[0x30..]) + (newLow - oldLow);
            var high = Gta6Resource.ReadVector3(at[0x40..]) + (newHigh - oldHigh);
            WriteVector(at[0x20..], (low + high) / 2);
            BinaryPrimitives.WriteSingleLittleEndian(at[0x2C..], Vector3.Distance(low, high) / 2);
            WriteVector(at[0x30..], low);
            WriteVector(at[0x40..], high);
        }
        return output;
    }

    /// <summary>A facial identity's (<c>.zfid</c>) vectors, one per vertex of its head mesh.</summary>
    public static Vector3[] ReadIdentity(byte[] data, ulong flags)
    {
        var resource = new Gta6Resource(data, flags);
        var (buffer, length) = IdentityBuffer(resource);
        var span = resource.Slice(buffer, length);
        if (Gta6Resource.U32(span) != 1)
            throw new InvalidDataException("The facial identity has an unknown version.");
        var minimum = Gta6Resource.ReadVector3(span[4..]);
        var scale = Gta6Resource.ReadVector3(span[0x10..]);
        var (a, b, c) = Axes(Gta6Resource.U32(span[0x1C..]));
        var result = new Vector3[(length - 0x20) / 8];
        Span<float> axes = stackalloc float[3];
        for (int i = 0; i < result.Length; i++)
        {
            var packed = span.Slice(0x20 + i * 8, 8);
            uint low = Gta6Resource.U32(packed), high = Gta6Resource.U32(packed[4..]);
            axes[a] = minimum.X + (low >> 8) * scale.X;
            axes[b] = minimum.Y + ((low & 0xFF) | (high & 0xFFFF) << 8) * scale.Y;
            axes[c] = minimum.Z + (high >> 16) * scale.Z;
            result[i] = new Vector3(axes[0], axes[1], axes[2]);
        }
        return result;
    }

    /// <summary>A facial identity with these vectors (as many as it holds), its quantization redone; as long as before.</summary>
    public static byte[] WithIdentity(byte[] data, ulong flags, Vector3[] vectors, float precision = 0)
    {
        var resource = new Gta6Resource(data, flags);
        var (buffer, length) = IdentityBuffer(resource);
        if ((length - 0x20) / 8 != vectors.Length)
            throw new ArgumentException($"The identity holds {(length - 0x20) / 8:N0} vectors, not {vectors.Length:N0}.", nameof(vectors));
        var output = (byte[])data.Clone();
        var span = output.AsSpan((int)buffer, length);
        var (a, b, c) = Axes(Gta6Resource.U32(span[0x1C..]));
        var low = Low(vectors);
        var extent = Vector3.Max(High(vectors) - low, new Vector3(1e-6f));
        Span<float> lows = [low.X, low.Y, low.Z];
        Span<float> extents = [extent.X, extent.Y, extent.Z];
        var minimum = new Vector3(lows[a], lows[b], lows[c]);
        var scale = new Vector3(extents[a] / 0xFFFFFF, extents[b] / 0xFFFFFF, extents[c] / 0xFFFF);
        WriteVector(span[4..], minimum);
        WriteVector(span[0x10..], scale);
        Span<float> axes = stackalloc float[3];
        for (int i = 0; i < vectors.Length; i++)
        {
            (axes[0], axes[1], axes[2]) = (vectors[i].X, vectors[i].Y, vectors[i].Z);
            WritePacked(span.Slice(0x20 + i * 8, 8), axes[a], axes[b], axes[c], minimum, scale, precision);
        }
        return output;
    }

    static (long Offset, int Length) IdentityBuffer(Gta6Resource resource)
    {
        var buffer = resource.Slice(resource.PointerAt(0x10), 0x20);
        if (Gta6Resource.U16(buffer[0x0C..]) != 4)
            throw new InvalidDataException("The facial identity has no GPU buffer.");
        int length = checked((int)(Gta6Resource.U32(buffer[0x08..]) * 4L));
        if (length < 0x20 || (length - 0x20) % 8 != 0)
            throw new InvalidDataException("The facial identity's buffer has an unknown layout.");
        return (resource.Pointer(buffer[0x18..]), length);
    }

    static (int A, int B, int C) Axes(uint order) => order switch
    {
        0 => (2, 1, 0),
        1 => (2, 0, 1),
        2 => (0, 1, 2),
        _ => throw new InvalidDataException($"Unknown axis order {order}."),
    };

    static long Drawable(Gta6Resource resource, uint kind) => kind switch
    {
        Gta6DrawableFile.DictionaryKind => resource.PointerArray(0x30) is [var only] ? only
            : throw new InvalidDataException("The drawable dictionary must hold one drawable."),
        Gta6DrawableFile.DrawableKind => 0,
        _ => throw new InvalidDataException($"GTA VI resource type {kind} is not a drawable."),
    };

    // Every geometry, per level of detail (the models' in order).
    static long[][] Geometries(Gta6Resource resource, long drawable)
    {
        var result = new long[4][];
        for (int lod = 0; lod < 4; lod++)
        {
            long models = resource.PointerAt(drawable + 0x50 + lod * 8);
            result[lod] = models < 0 ? [] : [.. resource.PointerArray(models).SelectMany(model => resource.PointerArray(model + 0x08))];
        }
        return result;
    }

    // A geometry's positions, its position stream (offset, stride, format) and where its vertex data starts.
    static (Vector3[] Positions, (int Offset, int Stride, byte Format) Stream, long VertexData) ReadPositions(Gta6Resource resource, long geometry)
    {
        long vertexBuffer = resource.PointerAt(geometry + 0x08);
        var (elements, count) = Gta6DrawableGeometry.ReadDeclaration(resource, vertexBuffer);
        var element = elements.FirstOrDefault(e => e.Slot == Gta6GeometryWriter.PositionSlot);
        if (element.Stride == 0)
            throw new InvalidDataException("The geometry has no positions.");
        long vertexData = resource.PointerAt(vertexBuffer + 0x18);
        var vertices = resource.Slice(vertexData, element.Offset + (long)element.Stride * count);
        var result = new Vector3[count];
        if (element.Format == Gta6GeometryWriter.Float3)
        {
            for (int i = 0; i < count; i++)
                result[i] = Gta6Resource.ReadVector3(vertices[(element.Offset + i * element.Stride)..]);
        }
        else if (element.Format == Gta6GeometryWriter.Float2 && element.Stride == 8 && element.Offset == PackedPositionHeader)
        {
            var minimum = Gta6Resource.ReadVector3(vertices[0x60..]);
            var scale = Gta6Resource.ReadVector3(vertices[0x70..]);
            var (a, b, c) = Axes(Gta6Resource.U32(vertices[0x6C..]));
            Span<float> axes = stackalloc float[3];
            for (int i = 0; i < count; i++)
            {
                var packed = vertices.Slice(PackedPositionHeader + i * 8, 8);
                uint low = Gta6Resource.U32(packed), high = Gta6Resource.U32(packed[4..]);
                axes[a] = minimum.X + (low >> 8) * scale.X;
                axes[b] = minimum.Y + ((low & 0xFF) | (high & 0xFFFF) << 8) * scale.Y;
                axes[c] = minimum.Z + (high >> 16) * scale.Z;
                result[i] = new Vector3(axes[0], axes[1], axes[2]);
            }
        }
        else
            throw new InvalidDataException($"The geometry's positions use an unknown format ({element.Format}).");
        return (result, (element.Offset, element.Stride, (byte)element.Format), vertexData);
    }

    // Positions as the geometry stores them; packed ones keep their axis order and get a new minimum and scale.
    static void WritePositions(byte[] output, long vertexData, (int Offset, int Stride, byte Format) stream, Vector3[] positions, float precision,
        Vector3[]? old = null)
    {
        var vertices = output.AsSpan((int)vertexData);
        if (stream.Format == Gta6GeometryWriter.Float3)
        {
            for (int i = 0; i < positions.Length; i++)
                WriteVector(vertices[(stream.Offset + i * stream.Stride)..], positions[i]);
            return;
        }
        var (a, b, c) = Axes(Gta6Resource.U32(vertices[0x6C..]));
        var minimum = Gta6Resource.ReadVector3(vertices[0x60..]);
        var scale = Gta6Resource.ReadVector3(vertices[0x70..]);
        // The old quantization is kept when every new position lies inside its range (vertices that did not move then keep
        // their bytes); otherwise it is redone to the new positions' box.
        var low = Low(positions);
        var high = High(positions);
        Span<float> lows = [low.X, low.Y, low.Z];
        Span<float> highs = [high.X, high.Y, high.Z];
        var oldLimit = minimum + scale * new Vector3(0xFFFFFF, 0xFFFFFF, 0xFFFF);
        bool keep = lows[a] >= minimum.X && lows[b] >= minimum.Y && lows[c] >= minimum.Z &&
            highs[a] <= oldLimit.X && highs[b] <= oldLimit.Y && highs[c] <= oldLimit.Z;
        if (!keep)
        {
            var extent = Vector3.Max(high - low, new Vector3(1e-6f));
            Span<float> extents = [extent.X, extent.Y, extent.Z];
            minimum = new Vector3(lows[a], lows[b], lows[c]);
            scale = new Vector3(extents[a] / 0xFFFFFF, extents[b] / 0xFFFFFF, extents[c] / 0xFFFF);
            WriteVector(vertices[0x60..], minimum);
            WriteVector(vertices[0x70..], scale);
        }
        Span<float> axes = stackalloc float[3];
        for (int i = 0; i < positions.Length; i++)
        {
            if (keep && old != null && Vector3.DistanceSquared(old[i], positions[i]) < 1e-14f)
                continue;
            (axes[0], axes[1], axes[2]) = (positions[i].X, positions[i].Y, positions[i].Z);
            WritePacked(vertices.Slice(PackedPositionHeader + i * 8, 8), axes[a], axes[b], axes[c], minimum, scale, precision);
        }
    }

    // 24, 24 and 16 bits: bits 8-31 of the first word, bits 0-7 of the first and 0-15 of the second, bits 16-31 of the second.
    // With a precision (metres), each value is rounded to the multiple of it nearest in the packed units: the low bits
    // the full 24 bits carry (tens of nanometres for a head) are noise that keeps the data from compressing.
    static void WritePacked(Span<byte> destination, float first, float second, float third, Vector3 minimum, Vector3 scale, float precision)
    {
        uint Quantize(float value, float minimum, float scale, uint limit)
        {
            float units = (value - minimum) / scale;
            float step = precision > 0 ? MathF.Max(1, MathF.Floor(precision / scale)) : 1;
            return (uint)Math.Clamp(MathF.Round(units / step) * step, 0, limit);
        }
        uint c0 = Quantize(first, minimum.X, scale.X, 0xFFFFFF);
        uint c1 = Quantize(second, minimum.Y, scale.Y, 0xFFFFFF);
        uint c2 = Quantize(third, minimum.Z, scale.Z, 0xFFFF);
        BinaryPrimitives.WriteUInt32LittleEndian(destination, c0 << 8 | (c1 & 0xFF));
        BinaryPrimitives.WriteUInt32LittleEndian(destination[4..], c1 >> 8 | c2 << 16);
    }

    // The geometry's triangles (vertex indices), from its meshlets.
    static List<(int A, int B, int C)> ReadTriangles(Gta6Resource resource, long geometry)
    {
        var (data, meshlets) = IndexData(resource, geometry);
        var span = resource.Slice(data, 12);
        int triangleCount = (int)Gta6Resource.U32(span[4..]);
        long triangleStart = data + 12 + 16L * meshlets.Length, referenceStart = triangleStart + 4L * triangleCount;
        var result = new List<(int, int, int)>(triangleCount);
        foreach (var (_, vertexCount, triangleCountHere, reference, triangle) in meshlets)
            for (int t = 0; t < triangleCountHere; t++)
            {
                uint word = Gta6Resource.U32(resource.Slice(triangleStart + 4L * (triangle + t), 4));
                int Vertex(int k) => Gta6Resource.U16(resource.Slice(referenceStart + 2L * (reference + ((word >> (7 * k)) & 0x7F)), 2));
                result.Add((Vertex(0), Vertex(1), Vertex(2)));
            }
        return result;
    }

    // The index data's start and its meshlets: (header offset, vertices, triangles, first reference, first triangle).
    static (long Data, (long At, int Vertices, int Triangles, int Reference, int Triangle)[] Meshlets) IndexData(Gta6Resource resource, long geometry)
    {
        long descriptor = resource.PointerAt(geometry + 0x40);
        long indexBuffer = resource.PointerAt(descriptor);
        long data = resource.PointerAt(indexBuffer + 0x18);
        int count = Gta6Resource.U16(resource.Slice(data, 2));
        var meshlets = new (long, int, int, int, int)[count];
        for (int m = 0; m < count; m++)
        {
            long at = data + 12 + 16L * m;
            var meshlet = resource.Slice(at, 16);
            uint header = Gta6Resource.U32(meshlet), offsets = Gta6Resource.U32(meshlet[4..]);
            meshlets[m] = (at, (int)(header & 0x7F) + 1, (int)((header >> 7) & 0x7F) + 1, (int)(offsets & 0xFFFF) | (int)((header >> 14) & 1) << 16,
                (int)(offsets >> 16));
        }
        return (data, meshlets);
    }

    // Each meshlet's bounding sphere for the new positions.
    static void RedoMeshlets(Gta6Resource resource, byte[] output, long geometry, Vector3[] positions)
    {
        var (data, meshlets) = IndexData(resource, geometry);
        int triangleCount = (int)Gta6Resource.U32(resource.Slice(data + 4, 4));
        int referenceCount = (int)Gta6Resource.U32(resource.Slice(data + 8, 4));
        long referenceStart = data + 12 + 16L * meshlets.Length + 4L * triangleCount;
        var references = new ushort[referenceCount];
        for (int i = 0; i < referenceCount; i++)
            references[i] = Gta6Resource.U16(resource.Slice(referenceStart + 2L * i, 2));
        foreach (var (at, vertexCount, _, reference, _) in meshlets)
        {
            var ((x, y, z), radius) = Gta6GeometryWriter.MeshletSphere(positions, references, reference, vertexCount);
            var meshlet = output.AsSpan((int)at, 16);
            uint header = BinaryPrimitives.ReadUInt32LittleEndian(meshlet);
            BinaryPrimitives.WriteUInt32LittleEndian(meshlet, (header & 0xFFFF) | (uint)radius << 16);
            BinaryPrimitives.WriteUInt32LittleEndian(meshlet[8..], (uint)(0x800 + x) | (uint)(0x800 + y) << 12);
            uint fourth = BinaryPrimitives.ReadUInt32LittleEndian(meshlet[12..]);
            BinaryPrimitives.WriteUInt32LittleEndian(meshlet[12..], (fourth & 0xFFFFF000) | (uint)(0x800 + z));
        }
    }

    // grmModel +18: boxes {min, max} (w repeating x), the union first when a model has several geometries.
    static void RedoModelBounds(Gta6Resource resource, byte[] output, long drawable, int lod, Vector3[][] positions)
    {
        long models = resource.PointerAt(drawable + 0x50 + lod * 8);
        if (models < 0)
            return;
        int g = 0;
        foreach (long model in resource.PointerArray(models))
        {
            int count = resource.PointerArray(model + 0x08).Length;
            var boxes = positions.Skip(g).Take(count).Select(p => (Low(p), High(p))).ToList();
            g += count;
            long bounds = resource.PointerAt(model + 0x18);
            if (bounds < 0)
                continue;
            if (count > 1)
                boxes.Insert(0, (boxes.Aggregate(new Vector3(float.MaxValue), (s, box) => Vector3.Min(s, box.Item1)),
                    boxes.Aggregate(new Vector3(float.MinValue), (s, box) => Vector3.Max(s, box.Item2))));
            for (int i = 0; i < boxes.Count; i++)
            {
                WriteBox(output.AsSpan((int)bounds + i * 0x20), boxes[i].Item1);
                WriteBox(output.AsSpan((int)bounds + i * 0x20 + 0x10), boxes[i].Item2);
            }
        }
    }

    // Each vertex's normal (and its tangent, where packed with it) turned by the rotation that takes the surface's old
    // normal there (area-weighted over its triangles) to its new one.
    static void TurnNormals(Gta6Resource resource, byte[] output, long geometry, Vector3[] old, Vector3[] moved, List<(int A, int B, int C)> triangles,
        float minimumTurn)
    {
        long vertexBuffer = resource.PointerAt(geometry + 0x08);
        var (elements, count) = Gta6DrawableGeometry.ReadDeclaration(resource, vertexBuffer);
        long vertexData = resource.PointerAt(vertexBuffer + 0x18);
        var before = SurfaceNormals(old, triangles);
        var after = SurfaceNormals(moved, triangles);
        var turns = new Quaternion[count];
        for (int i = 0; i < count; i++)
            turns[i] = Turn(before[i], after[i], MathF.Cos(minimumTurn * MathF.PI / 180));
        foreach (var element in elements)
        {
            var stream = output.AsSpan((int)(vertexData + element.Offset), element.Stride * count);
            if (element.Slot == Gta6GeometryWriter.NormalSlot && element.Format == Gta6GeometryWriter.PackedNormal)
                for (int i = 0; i < count; i++)
                {
                    var value = stream[(i * element.Stride)..];
                    BinaryPrimitives.WriteUInt32LittleEndian(value, TurnPackedNormal(BinaryPrimitives.ReadUInt32LittleEndian(value), turns[i]));
                }
            else if (element.Slot is 9 or 11 && element.Format == Gta6GeometryWriter.Unorm10)
                for (int i = 0; i < count; i++)
                {
                    var value = stream[(i * element.Stride)..];
                    uint word = BinaryPrimitives.ReadUInt32LittleEndian(value);
                    var tangent = Vector3.Transform(new Vector3(Signed10(word), Signed10(word >> 10), Signed10(word >> 20)), turns[i]);
                    tangent = Vector3.Normalize(tangent);
                    BinaryPrimitives.WriteUInt32LittleEndian(value, Unorm(tangent.X, 1023) | Unorm(tangent.Y, 1023) << 10 | Unorm(tangent.Z, 1023) << 20 | (word & 0xC000_0000));
                }
        }
    }

    // Format 41: bit 31 set, a 10-bit octahedral normal (bits 0-19) and the tangent frame in bits 20-30 (kept: it is
    // relative to the normal); clear, an 8-bit octahedral normal (bits 0-15), the tangent as a 7-bit octahedral pair
    // (bits 16-29) and bit 30 for a mirrored frame.
    static uint TurnPackedNormal(uint word, Quaternion turn)
    {
        if (turn.IsIdentity)
            return word;
        if ((word & 0x8000_0000) != 0)
        {
            var normal = Vector3.Transform(UnpackNormal(word), turn);
            var (x, y) = ToOctahedral(normal);
            return (word & 0xFFF0_0000) | Unorm(x, 1023) | Unorm(y, 1023) << 10;
        }
        var n = Vector3.Transform(FromOctahedral(Signed(word & 0xFF, 255), Signed((word >> 8) & 0xFF, 255)), turn);
        var t = Vector3.Transform(FromOctahedral(Signed((word >> 16) & 0x7F, 127), Signed((word >> 23) & 0x7F, 127)), turn);
        var (nx, ny) = ToOctahedral(n);
        var (tx, ty) = ToOctahedral(t);
        return (word & 0xC000_0000) | Unorm(nx, 255) | Unorm(ny, 255) << 8 | Unorm(tx, 127) << 16 | Unorm(ty, 127) << 23;
    }

    /// <summary>The normal in the low 20 bits of a format 41 value with bit 31 set.</summary>
    internal static Vector3 UnpackNormal(uint word) => FromOctahedral(Signed10(word), Signed10(word >> 10));

    static float Signed(uint value, uint max) => value / (float)max * 2 - 1;

    static float Signed10(uint word) => Signed(word & 0x3FF, 1023);

    static uint Unorm(float value, uint max) => (uint)Math.Clamp(MathF.Round((value + 1) / 2 * max), 0, max);

    static Vector3 FromOctahedral(float x, float y)
    {
        float z = 1 - MathF.Abs(x) - MathF.Abs(y);
        if (z < 0)
            (x, y) = ((1 - MathF.Abs(y)) * (x >= 0 ? 1 : -1), (1 - MathF.Abs(x)) * (y >= 0 ? 1 : -1));
        return Vector3.Normalize(new Vector3(x, y, z));
    }

    static (float X, float Y) ToOctahedral(Vector3 value)
    {
        value /= MathF.Abs(value.X) + MathF.Abs(value.Y) + MathF.Abs(value.Z) is > 0 and var sum ? sum : 1;
        if (value.Z >= 0)
            return (value.X, value.Y);
        return ((1 - MathF.Abs(value.Y)) * (value.X >= 0 ? 1 : -1), (1 - MathF.Abs(value.X)) * (value.Y >= 0 ? 1 : -1));
    }

    static Vector3[] SurfaceNormals(Vector3[] positions, List<(int A, int B, int C)> triangles)
    {
        var normals = new Vector3[positions.Length];
        foreach (var (a, b, c) in triangles)
        {
            var n = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
            normals[a] += n;
            normals[b] += n;
            normals[c] += n;
        }
        return normals;
    }

    // The shortest rotation from one direction to another (identity when either is degenerate).
    static Quaternion Turn(Vector3 from, Vector3 to, float within)
    {
        if (from.LengthSquared() < 1e-20f || to.LengthSquared() < 1e-20f)
            return Quaternion.Identity;
        from = Vector3.Normalize(from);
        to = Vector3.Normalize(to);
        float dot = Vector3.Dot(from, to);
        // Turns smaller than the minimum (by default about what the packed normals resolve) leave them as they are.
        if (dot > within)
            return Quaternion.Identity;
        if (dot < -0.999f)
            return Quaternion.Identity; // a flipped surface: leave its frame rather than guess
        var axis = Vector3.Cross(from, to);
        return Quaternion.Normalize(new Quaternion(axis, 1 + dot));
    }

    static Vector3 Low(IEnumerable<Vector3> points) => points.Aggregate(new Vector3(float.MaxValue), Vector3.Min);

    static Vector3 High(IEnumerable<Vector3> points) => points.Aggregate(new Vector3(float.MinValue), Vector3.Max);

    static void WriteVector(Span<byte> destination, Vector3 value)
    {
        BinaryPrimitives.WriteSingleLittleEndian(destination, value.X);
        BinaryPrimitives.WriteSingleLittleEndian(destination[4..], value.Y);
        BinaryPrimitives.WriteSingleLittleEndian(destination[8..], value.Z);
    }

    static void WriteBox(Span<byte> destination, Vector3 value)
    {
        WriteVector(destination, value);
        BinaryPrimitives.WriteSingleLittleEndian(destination[12..], value.X);
    }
}
