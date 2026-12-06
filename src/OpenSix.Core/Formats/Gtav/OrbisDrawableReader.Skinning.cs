using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.Gtav;

static partial class OrbisDrawableReader
{
    sealed class OrbisBindPose(Rsc7Resource resource, ulong skeleton)
    {
        Matrix4x4[]? matrices;
        public Matrix4x4[] Matrices => matrices ??= ReadMatrices();

        Matrix4x4[] ReadMatrices()
        {
            ulong inverses = Pointer(resource.Resolve(skeleton + 0x28, 8));
            if (inverses == 0)
                return [];
            var bones = OrbisFragmentFile.ReadBonePlacements(resource, skeleton);
            if (bones.Length == 0)
                return [];
            var data = resource.Resolve(inverses, bones.Length * 64);
            var skin = new Matrix4x4[bones.Length];
            for (int i = 0; i < skin.Length; i++)
            {
                var row = data[(i * 64)..];
                var x = Vector(row);
                var y = Vector(row[16..]);
                var z = Vector(row[32..]);
                var t = Vector(row[48..]);
                if (!Finite(x) || !Finite(y) || !Finite(z) || !Finite(t))
                    throw new InvalidDataException("The inverse bind matrix contains a non-finite value.");
                var inverse = new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, t.X, t.Y, t.Z, 1);
                skin[i] = inverse * bones[i].Transform;
            }
            return skin;
        }
    }

    static ushort[] ReadPalette(Rsc7Resource resource, ulong geometry)
    {
        var header = resource.Resolve(geometry, 0x74);
        int count = U16(header[0x72..]);
        if (count == 0)
            return [];
        if (count > 256)
            throw new InvalidDataException("The geometry's joint palette exceeds the range of its packed indices.");
        var rows = resource.Resolve(Pointer(header[0x68..]), count * 2);
        var palette = new ushort[count];
        for (int i = 0; i < count; i++)
            palette[i] = U16(rows[(i * 2)..]);
        return palette;
    }

    static void PackFloat4Weights(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        for (int i = 0; i < 4; i++)
        {
            float weight = BinaryPrimitives.ReadSingleLittleEndian(source[(4 * i)..]);
            if (!float.IsFinite(weight) || weight is < 0 or > 1)
                throw new InvalidDataException("The geometry has an invalid floating-point skin weight.");
            destination[i] = (byte)MathF.Round(weight * 255);
        }
        source.Slice(16, 4).CopyTo(destination[4..]);
    }

    static DrawableGeometry ApplyBindPose(DrawableGeometry geometry, Matrix4x4[] matrices, ReadOnlySpan<byte> source,
        int sourceStride, int floatWeightOffset)
    {
        var positions = geometry.Positions();
        var normals = geometry.Normals();
        var uv = geometry.TexCoords();
        var palette = geometry.BonePalette.Span;
        int weightsOffset = geometry.OffsetOf(1);
        int jointsOffset = geometry.OffsetOf(2);
        int stride = 20 + (normals != null ? 12 : 0) + (uv != null ? 8 : 0);
        byte[] packed = new byte[positions.Length * stride];
        for (int i = 0; i < positions.Length; i++)
        {
            int offset = i * geometry.Stride;
            var packedWeights = geometry.Vertices.AsSpan(offset + weightsOffset, 4);
            var joints = geometry.Vertices.AsSpan(offset + jointsOffset, 4);
            var floatWeights = floatWeightOffset < 0 ? [] : source[(i * sourceStride + floatWeightOffset)..];
            var position = positions[i];
            var normal = normals?[i] ?? Vector3.Zero;
            var skinnedPosition = Vector3.Zero;
            var skinnedNormal = Vector3.Zero;
            float weightSum = 0;
            for (int influence = 0; influence < 4; influence++)
            {
                float weight = floatWeights.IsEmpty
                    ? packedWeights[influence] : BinaryPrimitives.ReadSingleLittleEndian(floatWeights[(influence * 4)..]);
                if (weight == 0)
                    continue;
                int slot = joints[influence];
                if (slot >= palette.Length)
                    throw new InvalidDataException("A weighted vertex references a joint outside its geometry palette.");
                int joint = palette[slot];
                var matrix = joint < matrices.Length ? matrices[joint] : Matrix4x4.Identity;
                skinnedPosition += Vector3.Transform(position, matrix) * weight;
                skinnedNormal += Vector3.TransformNormal(normal, matrix) * weight;
                weightSum += weight;
            }
            var output = packed.AsSpan(i * stride, stride);
            WriteVector(output, weightSum > 0 ? skinnedPosition / weightSum : position);
            packedWeights.CopyTo(output[12..]);
            joints.CopyTo(output[16..]);
            if (normals != null)
                WriteVector(output[20..], skinnedNormal.LengthSquared() > 0 ? Vector3.Normalize(skinnedNormal) : normal);
            if (uv != null)
            {
                BinaryPrimitives.WriteSingleLittleEndian(output[^8..], uv[i].X);
                BinaryPrimitives.WriteSingleLittleEndian(output[^4..], uv[i].Y);
            }
        }
        return new DrawableGeometry
        {
            ShaderIndex = geometry.ShaderIndex, VertexCount = positions.Length, Stride = stride,
            ComponentFlags = Position | Blend | (normals != null ? Normal : 0) | (uv != null ? Uv : 0),
            ComponentTypes = 0x896UL | (normals != null ? 6UL << 12 : 0) | (uv != null ? 5UL << 24 : 0),
            BonePalette = geometry.BonePalette, Vertices = packed, Indices = geometry.Indices,
        };
    }

    static void WriteVector(Span<byte> destination, Vector3 value)
    {
        BinaryPrimitives.WriteSingleLittleEndian(destination, value.X);
        BinaryPrimitives.WriteSingleLittleEndian(destination[4..], value.Y);
        BinaryPrimitives.WriteSingleLittleEndian(destination[8..], value.Z);
    }
}
