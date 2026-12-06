using System.Buffers.Binary;
using System.Numerics;

namespace OpenSix.Core.Formats.MaxPayne3;

public static partial class MaxPayneDrawable
{
    sealed partial class Reader
    {
        sealed record SkinPalette(Matrix4x4[] Matrices, ushort[]? VehicleBones);
        sealed record VehicleSkinLayout(int Stride, int Position, int PositionType, int Normal, int NormalType, int Weights, int Indices);

        static bool UsesPackedSkinning(ReadOnlySpan<byte> declaration)
        {
            ulong types = BinaryPrimitives.ReadUInt64LittleEndian(declaration[8..]);
            return declaration[6] != 1 && (Word(declaration, 0) & 6) == 6 &&
                FieldType(types, 1) == 9 && FieldType(types, 2) == 9;
        }

        Matrix4x4[] ReadSkinPose(uint skeleton, Matrix4x4[] worldPose)
        {
            uint inverseBind = Word(Resolve(skeleton, 0x16), 0x0C);
            if (!Assigned(inverseBind))
                return [];
            if (worldPose.Length == 0)
                worldPose = ReadBonePose(skeleton);
            var rows = ResolveArray(inverseBind, worldPose.Length, 64);
            var pose = new Matrix4x4[worldPose.Length];
            for (int i = 0; i < pose.Length; i++)
                pose[i] = ReadSkinMatrix(rows.Slice(i * 64, 64)) * worldPose[i];
            return pose;
        }

        SkinPalette ReadSkinPalette(ReadOnlySpan<byte> mesh, ReadOnlySpan<Matrix4x4> pose, bool retainVehicleSkin)
        {
            if (pose.IsEmpty)
                return new([], null);
            int count = Half(mesh, 0x3E);
            var mapping = ResolveArray(Word(mesh, 0x38), count, 2);
            var palette = new Matrix4x4[count];
            var bones = retainVehicleSkin ? new ushort[count] : null;
            for (int i = 0; i < count; i++)
            {
                int bone = Half(mapping, i * 2);
                if (bone >= pose.Length)
                    throw new InvalidDataException("The Max Payne 3 mesh palette references a missing bone.");
                palette[i] = pose[bone];
                if (bones != null)
                    bones[i] = (ushort)bone;
            }
            return new(palette, bones);
        }

        static Matrix4x4 ReadSkinMatrix(ReadOnlySpan<byte> row)
        {
            Span<float> cells = stackalloc float[16];
            for (int i = 0; i < cells.Length; i++)
            {
                float value = Float(row, i * 4);
                if (i % 4 == 3 && float.IsNaN(value))
                    value = i == 15 ? 1 : 0;
                if (!float.IsFinite(value))
                    throw new InvalidDataException("A Max Payne 3 inverse bind matrix has a non-finite component.");
                cells[i] = value;
            }
            return new Matrix4x4(cells[0], cells[1], cells[2], cells[3], cells[4], cells[5], cells[6], cells[7],
                cells[8], cells[9], cells[10], cells[11], cells[12], cells[13], cells[14], cells[15]);
        }

        static Matrix4x4 BlendSkinTransform(ReadOnlySpan<byte> weights, ReadOnlySpan<byte> indices,
            ReadOnlySpan<Matrix4x4> palette, ReadOnlySpan<ushort> bones = default, ReadOnlySpan<bool> visibility = default)
        {
            // The native shader bypasses skinning above 0.996070802 in the first normalized index lane.
            if (indices[0] >= 254)
                return Matrix4x4.Identity;
            Matrix4x4 result = default;
            for (int i = 0; i < 4; i++)
            {
                if (weights[i] == 0)
                    continue;
                int bone = indices[i];
                if (bone >= palette.Length)
                    throw new InvalidDataException("The Max Payne 3 mesh vertex references a missing palette slot.");
                // The fragment render callback replaces a hidden joint with zero before the weighted sum.
                if (!visibility.IsEmpty && bones[bone] < visibility.Length && !visibility[bones[bone]])
                    continue;
                result += palette[bone] * (weights[i] / 255f);
            }
            return result;
        }

        static bool ApplyVehicleSkinVisibility(ReadOnlyMemory<byte> vertices, VehicleSkinLayout layout,
            Matrix4x4[] matrices, ushort[] bones, Span<Vector3> positions, ReadOnlySpan<bool> visibility, Span<Vector3> normals)
        {
            var data = vertices.Span;
            bool hasVisibleGeometry = false;
            for (int i = 0; i < positions.Length; i++)
            {
                var vertex = data.Slice(i * layout.Stride, layout.Stride);
                var matrix = BlendSkinTransform(vertex[layout.Weights..], vertex[layout.Indices..], matrices, bones, visibility);
                hasVisibleGeometry |= matrix != default;
                positions[i] = Vector3.Transform(ReadVector(vertex[layout.Position..], layout.PositionType), matrix);
                if (!normals.IsEmpty)
                {
                    var direction = Vector3.TransformNormal(ReadVector(vertex[layout.Normal..], layout.NormalType), matrix);
                    normals[i] = direction.LengthSquared() > 0 ? Vector3.Normalize(direction) : direction;
                }
            }
            return hasVisibleGeometry;
        }
    }
}
