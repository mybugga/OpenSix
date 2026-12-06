using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;
using OpenSix.Core.Resources;
using static OpenSix.Core.Formats.MaxPayne3.MaxPayneDrawableOpenFormats;

namespace OpenSix.Core.Formats.MaxPayne3;

public static partial class MaxPayneDrawable
{
    internal static StaticModel ReadStaticModel(byte[] file)
        => OpenStatic(file).ReadStaticModel(Root);

    internal static DictionaryEntry[] ReadStaticDictionary(byte[] file)
        => OpenStatic(file).ReadStaticDictionary();

    static Reader OpenStatic(byte[] file)
    {
        var (system, graphics) = Rsc5Resource.ReadSegments(file);
        if (Word(file, 4) != ResourceType)
            throw new InvalidDataException($"Max Payne 3 PC drawables use resource type {ResourceType}.");
        return new Reader(system, graphics);
    }

    sealed partial class Reader
    {
        const ulong ActiveVertexTypes = 0xF0FF00F;

        public DictionaryEntry[] ReadStaticDictionary()
        {
            var root = Resolve(Root, 0x20);
            if (Assigned(Word(root, 8)))
                throw new NotSupportedException("Max Payne 3 ODD export does not support parent drawable dictionaries.");
            int count = Half(root, 0x1C);
            if (Half(root, 0x14) != count || Half(root, 0x16) < count || Half(root, 0x1E) < count)
                throw new InvalidDataException("The Max Payne 3 drawable dictionary hash and pointer arrays are inconsistent.");
            var hashes = ResolveArray(Word(root, 0x10), count, 4);
            var pointers = ResolveArray(Word(root, 0x18), count, 4);
            var entries = new DictionaryEntry[count];
            var keys = new HashSet<uint>();
            for (int i = 0; i < count; i++)
            {
                uint hash = Word(hashes, i * 4);
                if (!keys.Add(hash))
                    throw new InvalidDataException($"The Max Payne 3 drawable dictionary repeats key 0x{hash:X8}.");
                entries[i] = new DictionaryEntry(hash, ReadStaticModel(Word(pointers, i * 4)));
            }
            return entries;
        }

        public StaticModel ReadStaticModel(uint address)
        {
            var root = Resolve(address, 0x88);
            int lightCount = Half(root, 0x84);
            if (Half(root, 0x86) < lightCount)
                throw new InvalidDataException("The Max Payne 3 light table has an invalid capacity.");
            byte[]? lights = lightCount == 0 ? null : ResolveArray(Word(root, 0x80), lightCount, LightRecordSize).ToArray();
            uint skeletonPointer = Word(root, 0x0C);
            var skeleton = Assigned(skeletonPointer) ? ReadOpenFormatsSkeleton(skeletonPointer) : null;
            var shaders = ReadStaticMaterials(Word(root, 8));
            var lods = new Level[4];
            for (int level = 0; level < lods.Length; level++)
            {
                uint pointer = Word(root, 0x40 + level * 4);
                var meshes = Assigned(pointer) ? ReadStaticMeshes(pointer, shaders.Length, skeleton?.Bones.Length ?? 0) : [];
                lods[level] = new Level(Float(root, 0x50 + level * 4), meshes);
            }
            if (lods.All(lod => lod.Meshes.Length == 0))
                throw new InvalidDataException("The Max Payne 3 drawable has no exportable meshes.");
            return new StaticModel(Vector4At(root, 0x10), Vector4At(root, 0x20), Vector4At(root, 0x30), Float(root, 0x70), shaders, lods,
                skeleton, lights);
        }

        Material[] ReadStaticMaterials(uint address)
        {
            var group = Resolve(address, 0x10);
            uint dictionary = Word(group, 4);
            var embedded = new Dictionary<uint, Texture>();
            if (Assigned(dictionary))
            {
                var issues = new List<string>();
                var textures = ReadTextures(dictionary, issues, embedded);
                if (issues.Count != 0)
                    throw new InvalidDataException($"The drawable's texture dictionary could not be read in full. {issues[0]}");
                var hashes = new HashSet<uint>();
                foreach (Texture texture in textures.Textures)
                    if (!hashes.Add(GtaHash.JoaatUtf16(texture.Name)))
                        throw new InvalidDataException($"The drawable's texture dictionary repeats the name hash of '{texture.Name}'.");
            }
            int count = Half(group, 0x0C);
            var pointers = ResolveArray(Word(group, 8), count, 4);
            var materials = new Material[count];
            for (int index = 0; index < count; index++)
            {
                var shader = Resolve(Word(pointers, index * 4), 0x20);
                uint presetHash = Word(shader, 0x10);
                string? preset = presetHash == 0 ? Presets[0] : Presets.FirstOrDefault(name => GtaHash.JoaatUtf16(name) == presetHash);
                if (preset == null || Word(shader, 4) != GtaHash.JoaatUtf16("default") || shader[9] != 0)
                    throw new NotSupportedException($"Max Payne 3 ODR export does not support shader preset 0x{presetHash:X8}.");
                materials[index] = ReadStaticMaterial(shader, preset, embedded);
            }
            if (materials.Length == 0)
                throw new InvalidDataException("The Max Payne 3 drawable has no shaders.");
            if (materials.Select(material => material.EmbeddedTexture).Where(texture => texture != null).Distinct().Count() != embedded.Count)
                throw new NotSupportedException("Max Payne 3 ODR stores embedded textures through shader samplers and cannot preserve an unreferenced texture.");
            return materials;
        }

        Material ReadStaticMaterial(ReadOnlySpan<byte> shader, string preset, IReadOnlyDictionary<uint, Texture> embedded)
        {
            int count = shader[8], samplers = shader[0x1B], hashOffset = Half(shader, 0x0C);
            if (count > Parameters.Length + 1 || samplers > 1 || samplers > count || hashOffset < count * 12)
                throw new NotSupportedException("The Max Payne 3 shader has an unsupported parameter layout.");
            var values = Parameters.Select(parameter => parameter.Default).ToArray();
            var hashes = new HashSet<uint>();
            string? texture = null;
            Texture? embeddedTexture = null;
            if (count == 0)
                return new Material(preset, texture, values);

            var block = Resolve(Word(shader, 0), hashOffset + count * 4);
            for (int i = 0; i < count; i++)
            {
                uint hash = Word(block, hashOffset + 4 * i);
                uint pointer = Word(block, i * 12 + 8);
                if (!hashes.Add(hash))
                    throw new InvalidDataException("A Max Payne 3 shader repeats a parameter.");
                if (i < samplers && hash == GtaHash.JoaatUtf16("DiffuseSampler"))
                {
                    if (!Assigned(pointer))
                        continue;
                    if (embedded.TryGetValue(pointer, out embeddedTexture))
                        continue;
                    var reference = Resolve(pointer, 0x20);
                    if (Half(reference, 0x0C) != 2 || Assigned(Word(reference, 0x1C)))
                        throw new NotSupportedException("A Max Payne 3 diffuse sampler uses an unsupported texture reference.");
                    texture = ReadTextureName(pointer);
                    ValidateTextureReference(texture);
                    continue;
                }
                int parameter = Array.FindIndex(Parameters, item => GtaHash.JoaatUtf16(item.Name) == hash);
                if (i < samplers || parameter < 0 || block[i * 12 + 4] != 1 || !Assigned(pointer))
                    throw new NotSupportedException($"Max Payne 3 ODR export does not support shader parameter 0x{hash:X8}.");
                var vector = Resolve(pointer, 16);
                if (Float(vector, 12) != 0)
                    throw new NotSupportedException("A Max Payne 3 shader float3 has an additional stored component.");
                values[parameter] = Vector(vector);
            }
            return new Material(preset, texture, values, embeddedTexture);
        }

        Mesh[] ReadStaticMeshes(uint address, int shaders, int bones)
        {
            var table = Resolve(address, 8);
            int modelCount = Half(table, 4);
            var pointers = ResolveArray(Word(table, 0), modelCount, 4);
            var meshes = new Mesh[modelCount];
            for (int modelIndex = 0; modelIndex < meshes.Length; modelIndex++)
            {
                var model = Resolve(Word(pointers, modelIndex * 4), 0x20);
                bool skinned = model[0x15] != 0;
                if (skinned && bones == 0)
                    throw new InvalidDataException("A skinned Max Payne 3 OpenFormats mesh requires a skeleton.");
                if (!skinned && (model[0x14] != 0 || model[0x19] != 0))
                    throw new NotSupportedException("The Max Payne 3 static mesh contains additional bone metadata.");
                int count = Half(model, 8);
                if (count == 0 || Half(model, 0x1A) != count)
                    throw new InvalidDataException("A Max Payne 3 mesh has invalid geometry or shader mapping counts.");
                var geometryPointers = ResolveArray(Word(model, 4), count, 4);
                var shaderIndices = ResolveArray(Word(model, 0x10), count, 2);
                var bounds = ResolveArray(Word(model, 0x0C), count + 1, 0x20);
                var parts = new Part[count];
                var boxes = new Bounds[count + 1];
                for (int i = 0; i < boxes.Length; i++)
                    boxes[i] = new Bounds(Vector(bounds[(i * 32)..]), Vector(bounds[(i * 32 + 16)..]));
                for (int i = 0; i < count; i++)
                {
                    ushort shader = Half(shaderIndices, i * 2);
                    if (shader >= shaders)
                        throw new InvalidDataException("A Max Payne 3 mesh references a missing shader.");
                    parts[i] = ReadStaticPart(Word(geometryPointers, i * 4), shader, skinned ? bones : 0);
                }
                meshes[modelIndex] = new Mesh(Half(model, 0x17), boxes, parts, skinned);
            }
            return meshes;
        }

        Part ReadStaticPart(uint address, ushort shader, int bones)
        {
            var geometry = Resolve(address, 0x40);
            if (Word(geometry, 0x30) == 0)
                throw new NotSupportedException("This Max Payne 3 model has protected geometry.");
            uint palettePointer = Word(geometry, 0x38);
            int paletteCount = Half(geometry, 0x3E);
            bool skinned = bones > 0;
            if (Half(geometry, 0x36) != 3 || (!skinned && (Assigned(palettePointer) || paletteCount != 0)))
                throw new NotSupportedException("The Max Payne 3 drawable uses an unsupported triangle geometry layout.");
            if (paletteCount > MaxBonesPerGeometry)
                throw new NotSupportedException("A Max Payne 3 OpenFormats geometry can use up to 40 bones.");
            var paletteRows = ResolveArray(palettePointer, paletteCount, 2);
            var palette = new ushort[paletteCount];
            for (int i = 0; i < palette.Length; i++)
            {
                palette[i] = Half(paletteRows, i * 2);
                if (palette[i] >= bones)
                    throw new InvalidDataException("A Max Payne 3 OpenFormats geometry references a missing skeleton bone.");
            }
            for (int slot = 1; slot < 4; slot++)
            {
                if (Assigned(Word(geometry, 0x0C + slot * 4)) || Assigned(Word(geometry, 0x1C + slot * 4)))
                    throw new NotSupportedException("Max Payne 3 ODR export does not support additional geometry buffers.");
            }
            var vertexBuffer = Resolve(Word(geometry, 0x0C), 0x1C);
            var declaration = Resolve(Word(vertexBuffer, 0x18), 0x10);
            var layout = skinned ? SkinnedLayout : declaration[6] == 1 ? AlignedLayout : PackedLayout;
            ulong active = ActiveVertexTypes | (skinned ? 0xFF0ul : 0);
            if (Half(vertexBuffer, 4) != layout.Stride || Word(declaration, 0) != (skinned ? SkinnedVertexMask : VertexMask) ||
                declaration[6] != (layout.Aligned ? 1 : 0) ||
                (BinaryPrimitives.ReadUInt64LittleEndian(declaration[8..]) & active) != (layout.Types & active))
                throw new NotSupportedException("Max Payne 3 ODR export requires a supported static or packed skinned vertex layout.");
            uint vertexCount = Word(vertexBuffer, 0x0C);
            var indexBuffer = Resolve(Word(geometry, 0x1C), 0x0C);
            uint indexCount = Word(indexBuffer, 4);
            if (vertexCount is 0 or > ushort.MaxValue || indexCount == 0 || indexCount % 3 != 0 || indexCount > int.MaxValue / 2)
                throw new InvalidDataException("A Max Payne 3 mesh has an invalid vertex or index count.");
            var vertices = new Vertex[(int)vertexCount];
            var payload = ResolveArray(Word(vertexBuffer, 0x10), vertices.Length, layout.Stride);
            for (int i = 0; i < vertices.Length; i++)
            {
                var vertex = payload.Slice(i * layout.Stride, layout.Stride);
                var color = Word(vertex, layout.ColorOffset);
                var uv = vertex[layout.UvOffset..];
                vertices[i] = layout.Aligned
                    ? new Vertex(Vector4At(vertex, 0), Vector4At(vertex, layout.NormalOffset), color, Vector4At(uv, 0))
                    : new Vertex(new(Vector(vertex), 0), new(Vector(vertex[layout.NormalOffset..]), 0), color,
                        new(Float(uv, 0), Float(uv, 4), 0, 0), skinned ? Word(vertex, 12) : 0, skinned ? Word(vertex, 16) : 0);
            }
            var indices = new ushort[(int)indexCount];
            var indexData = ResolveArray(Word(indexBuffer, 8), indices.Length, 2);
            for (int i = 0; i < indices.Length; i++)
            {
                indices[i] = Half(indexData, i * 2);
                if (indices[i] >= vertexCount)
                    throw new InvalidDataException("A Max Payne 3 triangle references a missing vertex.");
            }
            return new Part(shader, layout, vertices, indices, skinned ? palette : null);
        }

        static Vector4 Vector4At(ReadOnlySpan<byte> data, int offset) => new(Vector(data[offset..]), Float(data, offset + 12));

        MaxPayneSkeletonOpenFormats.Skeleton ReadOpenFormatsSkeleton(uint address)
        {
            var header = Resolve(address, 0x42);
            if (Assigned(Word(header, 0x34)) || Half(header, 0x40) != 0)
                throw new NotSupportedException("Max Payne 3 ODR export does not support skeleton joints.");
            int count = Half(header, 0x14);
            if (count is 0 or > byte.MaxValue)
                throw new NotSupportedException("A Max Payne 3 OpenFormats skeleton must contain between 1 and 255 bones.");
            const int boneSize = 0xE0;
            var rows = ResolveArray(Word(header, 0), count, boneSize);
            var parents = count == 1 ? [] : ResolveArray(Word(header, 4), count, 4);
            var bones = new MaxPayneSkeletonOpenFormats.Bone[count];
            var ids = new HashSet<ushort>();
            for (int i = 0; i < count; i++)
            {
                var row = rows.Slice(i * boneSize, boneSize);
                uint parent = i == 0 ? uint.MaxValue : Word(parents, i * 4);
                ushort id = Half(row, 0x16);
                ushort mirror = Half(row, 0x18);
                if (Half(row, 0x14) != i || mirror >= count || (i != 0 && parent >= (uint)i) || !ids.Add(id))
                    throw new InvalidDataException("The Max Payne 3 OpenFormats skeleton has invalid indices, mirrors, or IDs.");
                var nameBytes = Resolve(Word(row, 0), length: null);
                int end = nameBytes.IndexOf((byte)0);
                if (end <= 0)
                    throw new InvalidDataException("A Max Payne 3 skeleton bone has an invalid name.");
                string name = Encoding.ASCII.GetString(nameBytes[..end]);
                OtdFile.ValidateExportName(name);
                var vectors = new Vector4[MaxPayneSkeletonOpenFormats.VectorNames.Length];
                for (int field = 0; field < vectors.Length; field++)
                    vectors[field] = Vector4At(row, 0x20 + 16 * field);
                bones[i] = new(name, id, mirror, i == 0 ? -1 : (int)parent, Word(row, 4), vectors);
            }
            var skeleton = new MaxPayneSkeletonOpenFormats.Skeleton((Word(header, 0x1C) & 8) != 0, bones);
            uint inverse = Word(header, 0x0C);
            var recovered = MaxPayneSkeletonOpenFormats.BindMatrices(skeleton);
            if (Assigned(inverse) != recovered.HasValue)
                throw new NotSupportedException("The Max Payne 3 skeleton has bind matrices that its OpenFormats sidecar cannot reproduce.");
            if (recovered is { } bind)
            {
                var inverseRows = ResolveArray(inverse, count, 64);
                for (int i = 0; i < count; i++)
                {
                    var actual = ReadSkinMatrix(inverseRows.Slice(i * 64, 64));
                    var expected = bind.Inverse[i];
                    for (int row = 0; row < 4; row++)
                        for (int column = 0; column < 3; column++)
                            if (MathF.Abs(actual[row, column] - expected[row, column]) >
                                0.00001f * MathF.Max(1, MathF.Abs(expected[row, column])))
                                throw new NotSupportedException(
                                    "The Max Payne 3 skeleton has bind matrices that its OpenFormats sidecar cannot reproduce.");
                }
            }
            return skeleton;
        }
    }

    static void ValidateTextureReference(string name)
    {
        OtdFile.ValidateExportName(name);
        if (Path.GetExtension(name).Length != 0)
            throw new NotSupportedException($"The Max Payne 3 texture reference '{name}' requires an embedded sidecar.");
    }
}
