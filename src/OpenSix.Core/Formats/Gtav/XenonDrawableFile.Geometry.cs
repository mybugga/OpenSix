using System.Buffers.Binary;

namespace OpenSix.Core.Formats.Gtav;

public sealed partial class XenonDrawableFile
{
    sealed partial class Reader
    {
        // grcVertexDeclaration's table of stored widths, indexed by four-bit field type.
        static ReadOnlySpan<byte> FieldWidths => [2, 4, 6, 8, 4, 8, 12, 16, 4, 4, 4, 0, 0, 0, 0, 0];

        void ReadGeometry(uint address, int material, List<DrawableGeometry> output, BindPose? bindPose,
            RigidBinding? rigid, string name)
        {
            var geometry = resource.Resolve(address, 0x34);
            int primitiveCount = checked((int)Word(geometry[0x30..]));
            var skin = bindPose == null ? null : ReadSkinPalette(address, bindPose);
            for (int slot = 0; slot < 4; slot++)
            {
                uint vertexPointer = Word(geometry[(0x0C + slot * 4)..]);
                uint indexPointer = Word(geometry[(0x1C + slot * 4)..]);
                if (vertexPointer is 0 or uint.MaxValue && indexPointer is 0 or uint.MaxValue)
                    continue;
                try
                {
                    output.Add(ReadMesh(vertexPointer, indexPointer, primitiveCount, material, skin, rigid));
                }
                catch (Exception error) when (error is InvalidDataException or OverflowException)
                {
                    issues.Add($"{name}, buffer {slot + 1}: {error.Message}");
                }
            }
        }

        DrawableGeometry ReadMesh(uint vertexPointer, uint indexPointer, int primitiveCount, int material, SkinPalette? skin,
            RigidBinding? rigid)
        {
            var vertexBuffer = resource.Resolve(vertexPointer, 0x1C);
            var indexBuffer = resource.Resolve(indexPointer, 0x0C);
            int stride = Half(vertexBuffer[4..]);
            int vertexCount = checked((int)Word(vertexBuffer[0x0C..]));
            int availableIndices = Half(indexBuffer[6..]);
            int indexCount = primitiveCount == 0 ? availableIndices : checked(primitiveCount * 3);
            if (vertexCount is < 1 or > 65536 || indexCount < 3 || indexCount > availableIndices || indexCount % 3 != 0)
                throw new InvalidDataException("Invalid Xbox 360 triangle buffer counts.");

            var declaration = resource.Resolve(Word(vertexBuffer[0x18..]), 0x10);
            uint sourceFlags = Word(declaration);
            ulong sourceTypes = BinaryPrimitives.ReadUInt64BigEndian(declaration[8..]);
            if ((sourceFlags & 0xFFFF0000) != 0 || (sourceFlags & 1) == 0)
                throw new InvalidDataException("Unrecognized Xbox 360 vertex declaration.");
            if (skin != null && ((sourceFlags & 6) != 6 || Field(sourceTypes, 1) != 9 || Field(sourceTypes, 2) != 9))
                throw new InvalidDataException("The Xbox 360 blend shader requires packed D3DCOLOR weights and joints.");

            // Only the rendered attributes enter the viewer. Other
            // known-width fields still consume bytes in the interleaved source stream.
            Span<int> offsets = stackalloc int[16];
            offsets.Fill(-1);
            int sourceWidth = 0;
            for (int slot = 0; slot < offsets.Length; slot++)
            {
                if ((sourceFlags & (1u << slot)) == 0)
                    continue;
                int width = FieldWidths[Field(sourceTypes, slot)];
                if (width == 0)
                    throw new InvalidDataException($"Unknown Xbox 360 vertex field type {Field(sourceTypes, slot)}.");
                offsets[slot] = sourceWidth;
                sourceWidth += width;
            }
            if (sourceWidth > stride)
                throw new InvalidDataException("The Xbox 360 vertex fields exceed the stride.");

            int positionType = Field(sourceTypes, 0);
            int normalType = Field(sourceTypes, 3);
            int uvType = Field(sourceTypes, 6);
            bool normal = offsets[3] >= 0;
            bool uv = offsets[6] >= 0;
            if (positionType is not (6 or 7) || normal && normalType is not (6 or 7 or 10) ||
                uv && uvType is not (1 or 3 or 5 or 6 or 7))
                throw new InvalidDataException("Unsupported Xbox 360 position, normal or texture coordinate format.");

            var source = resource.Resolve(Word(vertexBuffer[0x10..]), checked(stride * vertexCount));
            var indexData = resource.Resolve(Word(indexBuffer[8..]), indexCount * 2);
            var indices = new ushort[indexCount];
            for (int i = 0; i < indices.Length; i++)
            {
                indices[i] = Half(indexData[(i * 2)..]);
                if (indices[i] >= vertexCount)
                    throw new InvalidDataException("An Xbox 360 triangle index exceeds the vertex count.");
            }

            int normalOffset = skin == null ? 12 : 20;
            int outputStride = normalOffset + (normal ? 12 : 0) + (uv ? 8 : 0);
            byte[] vertices = new byte[checked(outputStride * vertexCount)];
            for (int i = 0; i < vertexCount; i++)
            {
                var vertex = source.Slice(i * stride, stride);
                var target = vertices.AsSpan(i * outputStride, outputStride);
                WriteFloats(vertex, target, 3);
                if (normal)
                {
                    var input = vertex[offsets[3]..];
                    var outputNormal = target[normalOffset..];
                    if (normalType == 10)
                    {
                        uint packed = Word(input);
                        WriteFloat(outputNormal, SignedNormal(packed));
                        WriteFloat(outputNormal[4..], SignedNormal(packed >> 10));
                        WriteFloat(outputNormal[8..], SignedNormal(packed >> 20));
                    }
                    else
                        WriteFloats(input, outputNormal, 3);
                }
                if (skin != null)
                    ApplySkin(target, vertex, offsets[1], offsets[2], normal, skin);
                else if (rigid is { } binding)
                    ApplyRigidTransform(target, normal, binding.World);
                if (uv)
                {
                    var outputUv = target[(outputStride - 8)..];
                    var input = vertex[offsets[6]..];
                    if (uvType is 1 or 3)
                    {
                        WriteFloat(outputUv, (float)BinaryPrimitives.ReadHalfBigEndian(input));
                        WriteFloat(outputUv[4..], (float)BinaryPrimitives.ReadHalfBigEndian(input[2..]));
                    }
                    else
                        WriteFloats(input, outputUv, 2);
                }
            }
            return new DrawableGeometry
            {
                ShaderIndex = material,
                VertexCount = vertexCount,
                Stride = outputStride,
                ComponentFlags = 1u | (skin == null ? 0u : 6u) | (normal ? 8u : 0) | (uv ? 0x40u : 0),
                ComponentTypes = (skin == null ? 6ul : 0x896ul) | (normal ? 6ul << 12 : 0) | (uv ? 5ul << 24 : 0),
                RigidBoneIndex = rigid?.BoneIndex,
                BonePalette = skin?.BoneIndices ?? [],
                Vertices = vertices,
                Indices = indices,
            };
        }

        static int Field(ulong fields, int slot) => (int)(fields >> (slot * 4) & 0xF);

        static float SignedNormal(uint value)
        {
            int signed = (int)(value << 22) >> 22;
            return Math.Max(-1f, signed / 511f);
        }

        static void WriteFloats(ReadOnlySpan<byte> source, Span<byte> destination, int count)
        {
            for (int i = 0; i < count * 4; i += 4)
                WriteFloat(destination[i..], Float(source[i..]));
        }

        static void WriteFloat(Span<byte> destination, float value)
        {
            if (!float.IsFinite(value))
                throw new InvalidDataException("The Xbox 360 mesh contains a non-finite vertex component.");
            BinaryPrimitives.WriteSingleLittleEndian(destination, value);
        }
    }
}
