using System.Globalization;
using System.Text;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;
using static OpenSix.Core.Formats.GtaIv.WftOpenFormats;

namespace OpenSix.Core.Formats.GtaIv;

public static partial class WftFragment
{
    sealed partial class Reader
    {
        static readonly string[] IvLodNames = ["high", "med", "low", "vlow"];
        static readonly string[] FragmentVectors = ["unbrokenCGOffset", "dampingLinearC", "dampingLinearV", "dampingLinearV2",
            "dampingAngularC", "dampingAngularV", "dampingAngularV2"];
        static readonly string[] GroupScalars = ["strength", "forceTransmissionScaleUp", "forceTransmissionScaleDown", "jointStiffness",
            "minSoftAngle1", "maxSoftAngle1", "maxSoftAngle2", "maxSoftAngle3", "rotationSpeed", "rotationStrength",
            "restoringStrength", "restoringMaxTorque", "latchStrength"];
        public IReadOnlyList<BundleMember> DescribeOpenFormats(string name, string imageExtension)
        {
            var root = Resolve(0x50000000, 0x218);
            var archetype = Resolve(Word(root, 0xE4), 0x2C);
            var bound = Resolve(Word(root, 0xEC), 0x60);
            if (bound[4] != 12)
                throw new NotSupportedException("OFT export requires a composite WFT root collision.");
            var files = new Dictionary<string, BundleMember>(StringComparer.OrdinalIgnoreCase);
            var output = new Document("Version 112 2");
            output.Open("fragments");
            for (int i = 0; i < FragmentVectors.Length; i++)
                output.Line(FragmentVectors[i] + " " + Vector4Text(root, 0x40 + i * 16));
            output.Line(FormattableString.Invariant($"estimatedCacheSize {Word(root, 0x1E8)}"));
            output.Line(FormattableString.Invariant($"estimatedArticulatedCacheSize {Word(root, 0x1EC)}"));
            output.Line(FormattableString.Invariant($"becomeRope {root[0x1F9]}"));
            output.Line(FormattableString.Invariant($"artAssetID {(sbyte)root[0x1FA]}"));
            output.Line(FormattableString.Invariant($"attachBottomEnd {root[0x1FB]}"));
            output.Number("minMoveForce", Float(root, 0x200));
            output.Line("CenterOfMass " + Vector4Text(bound, 0x50));
            output.Number("gravityFactor", Float(archetype, 0x24));
            output.Number("buoyancyFactor", Float(archetype, 0x28));
            int groupCount = root[0x1F2];
            int childCount = root[0x1F3];
            var exportedChildren = new HashSet<int>();
            if (groupCount != 0)
            {
                var groups = Resolve(Word(root, 0xD0), groupCount * 4);
                var children = childCount == 0 ? ReadOnlySpan<byte>.Empty : Resolve(Word(root, 0xD4), childCount * 4);
                var visited = new HashSet<int>();
                for (int i = 0; i < groupCount; i++)
                    if (Resolve(Word(groups, i * 4), 0x10E)[0x10D] == 255)
                        DescribeGroup(output, groups, children, i, visited, exportedChildren, name, imageExtension, files);
                if (visited.Count != groupCount)
                    throw new InvalidDataException("The WFT contains an invalid physical group hierarchy.");
            }
            if (exportedChildren.Count != childCount)
                throw new InvalidDataException("The WFT contains physical children outside its group hierarchy.");
            var flags = new List<string>();
            foreach (var (flag, bit) in new[] { ("DISAPPEARS_WHEN_DEAD", 1), ("UNKNWON_FLAG", 2),
                ("CLONE_BOUND_PARTS_IN_CACHE", 8), ("FORCE_LOAD_COMMON_DRAWABLE", 32) })
                if ((root[0x1F7] & bit) != 0)
                    flags.Add(flag);
            output.Line(flags.Count == 0 ? "flags" : "flags " + string.Join(' ', flags));
            output.Close();

            DescribeDrawable(output, Word(root, 0xB4), name, name, name, imageExtension, files, child: false);
            if (childCount != 0)
            {
                var matrices = Resolve(Word(root, 0xF8), childCount * 64);
                output.Open("f8 [Temporarily|Unknown]");
                for (int i = 0; i < childCount; i++)
                    DescribeMatrix(output, i.ToString(CultureInfo.InvariantCulture), matrices, i * 64);
                output.Close();
            }
            else
                output.Line("f8 [Temporarily|Unknown]");

            string lightFilename = $"{name}\\{name}.light";
            if (DescribeLightTable(root, 0x210, lightFilename, files))
            {
                output.Open("light");
                output.Line("light " + lightFilename);
                output.Close();
            }
            files.Add(name + ".oft", new BundleMember(name + ".oft", output.Finish()));
            return files.Values.ToArray();
        }

        bool DescribeLightTable(ReadOnlySpan<byte> owner, int offset, string filename, Dictionary<string, BundleMember> files)
        {
            int count = Half(owner, offset + 4);
            if (count > Half(owner, offset + 6))
                throw new InvalidDataException("The GTA IV light count exceeds its collection capacity.");
            if (count == 0)
                return false;
            var lights = Resolve(Word(owner, offset), count * LightRecordSize);
            files.Add(filename, new BundleMember(filename, DescribeLights(lights)));
            return true;
        }

        void DescribeGroup(Document output, ReadOnlySpan<byte> groups, ReadOnlySpan<byte> children, int index,
            HashSet<int> visited, HashSet<int> exportedChildren, string folder, string imageExtension, Dictionary<string, BundleMember> files)
        {
            if (index >= groups.Length / 4 || !visited.Add(index))
                throw new InvalidDataException("The WFT contains an invalid physical group hierarchy.");
            var group = Resolve(Word(groups, index * 4), 0x148);
            string name = ReadNullTerminated(group.Slice(0x11C, 44));
            OtdFile.ValidateExportName(name);
            output.Open("group " + name);
            for (int i = 0; i < GroupScalars.Length; i++)
                output.Number(GroupScalars[i], Float(group, 0xD0 + i * 4));
            output.Line(FormattableString.Invariant($"disappearsWhenDead {group[0x113]}"));
            output.Number("minDamageForce", Float(group, 0x114));
            output.Number("damageHealth", Float(group, 0x118));
            int firstChild = group[0x10E], end = firstChild + group[0x10F];
            if (end > children.Length / 4)
                throw new InvalidDataException("A WFT group points past the end of its child table.");
            for (int i = firstChild; i < end; i++)
            {
                var child = Resolve(Word(children, i * 4), 0x98);
                if (child[0x0C] != index || !exportedChildren.Add(i))
                    throw new InvalidDataException("A WFT physical child points to an inconsistent group.");
                string normal = FormattableString.Invariant($"{name}_{i}");
                string damaged = FormattableString.Invariant($"{name}_Damaged_{i}");
                string normalRef = DescribeChild(Word(child, 0x90), folder, normal, imageExtension, files, damaged: false);
                string damagedRef = DescribeChild(Word(child, 0x94), folder, damaged, imageExtension, files, damaged: true);
                output.Open($"child {normalRef} {damagedRef}");
                output.Number("pristineMass", Float(child, 4));
                output.Number("damagedMass", Float(child, 8));
                DescribeMatrix(output, "f50 [Temporarily|Unknown]", child, 0x50);
                output.Close();
            }
            int firstGroup = group[0x10C], endGroup = firstGroup + group[0x110];
            for (int i = firstGroup; i < endGroup; i++)
                DescribeGroup(output, groups, children, i, visited, exportedChildren, folder, imageExtension, files);
            output.Close();
        }

        string DescribeChild(uint pointer, string folder, string stem, string imageExtension, Dictionary<string, BundleMember> files, bool damaged)
        {
            if (pointer == 0)
                return "null";
            string filename = $"{folder}\\{stem}.child";
            var output = new Document("Version 112 2");
            DescribeDrawable(output, pointer, stem, stem, folder + "\\" + stem, imageExtension, files, child: true);
            var child = Resolve(pointer, 0xC4);
            DescribeMatrix(output, "boundTransform", child, 0x80);
            output.Open("bound");
            DescribeChildBound(output, Word(child, 0xC0), damaged);
            output.Close();
            files.Add(filename, new BundleMember(filename, output.Finish()));
            return filename;
        }

        void DescribeChildBound(Document output, uint pointer, bool damaged)
        {
            if (pointer == 0)
            {
                output.Line("empty");
                return;
            }
            var type = (FragmentBoundType)Resolve(pointer, 5)[4];
            if (type is FragmentBoundType.Composite or FragmentBoundType.CurvedGeometry)
            {
                if (!damaged && type == FragmentBoundType.Composite)
                    throw new NotSupportedException("OFT BoundComposite child collision is supported only for damaged drawables.");
                GtaIvCollisionOpenFormats.WriteEmbeddedBoundFields(output, system, graphics, pointer);
                return;
            }
            var (name, materialOffset) = type switch
            {
                FragmentBoundType.Sphere => ("BoundSphere", 0x90),
                FragmentBoundType.Capsule => ("BoundCapsule", 0xD0),
                FragmentBoundType.Box => ("BoundBox", 0x220),
                FragmentBoundType.Geometry => ("BoundGeometry", -1),
                FragmentBoundType.Bvh => ("BoundBVH", -1),
                _ => throw new NotSupportedException($"OFT export does not support IV child collision type {(byte)type}."),
            };
            var data = Resolve(pointer, Math.Max(materialOffset + 4, 0x80));
            output.Line("Type " + name);
            output.Line(FormattableString.Invariant($"CentroidPresent {data[5]}"));
            output.Line(FormattableString.Invariant($"CGPresent {data[6]}"));
            output.Number("Radius", Float(data, 8));
            output.Number("WorldRadius", Float(data, 0x0C));
            output.Line("AABBMax " + Vector4Text(data, 0x10));
            output.Line("AABBMin " + Vector4Text(data, 0x20));
            if (data[5] != 0)
                output.Line("Centroid " + Vector4Text(data, 0x30));
            if (data[6] != 0)
                output.Line("CenterOfMass " + Vector4Text(data, 0x50));
            if (type is FragmentBoundType.Box or FragmentBoundType.Geometry or FragmentBoundType.Bvh)
                output.Line("Margin " + Vector3Text(data, 0x70));
            if (type == FragmentBoundType.Box)
            {
                output.Line("VertexScale " + Vector4Text(data, 0x90));
                output.Line("VertexOffset " + Vector4Text(data, 0xA0));
            }
            if (materialOffset >= 0)
                output.Line(FormattableString.Invariant($"Material {data[materialOffset]} {data[materialOffset + 1]} {Half(data, materialOffset + 2)}"));
            else
                GtaIvCollisionOpenFormats.WriteEmbeddedGeometryFields(output, system, graphics, pointer, bvh: type == FragmentBoundType.Bvh);
            if (type == FragmentBoundType.Capsule)
            {
                output.Number("CapsuleRadius", Float(data, 0x80));
                output.Number("CapsuleHeight", Float(data, 0x90));
            }
        }

        void DescribeDrawable(Document output, uint pointer, string stem, string relative, string folder, string imageExtension,
            Dictionary<string, BundleMember> files, bool child)
        {
            output.Open("drawable");
            DescribeDrawableProperties(output, pointer, stem, relative, folder, imageExtension, files, child);
            output.Close();
        }

        void DescribeDrawableProperties(Document output, uint pointer, string stem, string relative, string folder, string imageExtension,
            Dictionary<string, BundleMember> files, bool child, string? skeletonStem = null, bool strictSkeletonFlags = false)
        {
            var data = Resolve(pointer, 0x74);
            uint group = Word(data, 8);
            if (group != 0)
                DescribeShaders(output, group, relative, folder, imageExtension, files);
            uint skeleton = Word(data, 0x0C);
            if (!child && skeleton != 0)
            {
                string skeletonName = skeletonStem ?? stem;
                string reference = $"{relative}\\{skeletonName}.skel";
                string filename = $"{folder}\\{skeletonName}.skel";
                string contents = DescribeSkeleton(skeleton, strictSkeletonFlags);
                if (files.TryGetValue(filename, out var prior))
                {
                    if (prior.Text != contents)
                        throw new InvalidDataException($"Different IV skeletons use the same sidecar '{filename}'.");
                }
                else
                    files.Add(filename, new BundleMember(filename, contents));
                output.Line("skel " + reference);
            }

            output.Open("lodgroup");
            for (int i = 0; i < IvLodNames.Length; i++)
            {
                string lod = IvLodNames[i];
                uint collection = Word(data, 0x40 + i * 4);
                string distance = Format(Float(data, 0x50 + i * 4));
                if (collection == 0)
                {
                    output.Line($"{lod} none {distance}");
                    continue;
                }
                var list = Resolve(collection, 8);
                int count = Half(list, 4);
                var pointers = Resolve(Word(list, 0), count * 4);
                var line = new StringBuilder(FormattableString.Invariant($"{lod} {count}"));
                for (int modelIndex = 0; modelIndex < count; modelIndex++)
                {
                    uint model = Word(pointers, modelIndex * 4);
                    string modelName = count == 1 ? $"{stem}_{lod}.mesh" : FormattableString.Invariant($"{stem}_{lod}_{modelIndex}.mesh");
                    string filename = $"{folder}\\{modelName}";
                    int binding = Half(Resolve(model, 0x1C), 0x17);
                    line.Append(FormattableString.Invariant($" {relative}\\{modelName} {binding}"));
                    files.Add(filename, new BundleMember(filename, DescribeModel(model)));
                }
                output.Line(line.Append(' ').Append(distance).ToString());
            }
            output.Line("center " + Vector4Text(data, 0x10));
            output.Line("AABBMin " + Vector4Text(data, 0x20));
            output.Line("AABBMax " + Vector4Text(data, 0x30));
            output.Number("radius", Float(data, 0x70));
            output.Close();
        }

        void DescribeShaders(Document output, uint pointer, string relative, string folder, string imageExtension,
            Dictionary<string, BundleMember> files)
        {
            var header = Resolve(pointer, 0x10);
            int count = Half(header, 0x0C);
            output.Open("shadinggroup");
            if (count != 0)
            {
                var shaders = Resolve(Word(header, 8), count * 4);
                output.Open(FormattableString.Invariant($"Shaders {count}"));
                for (int i = 0; i < count; i++)
                {
                    var shader = Resolve(Word(shaders, i * 4), 0x4C);
                    string name = ReadName(Word(shader, 0x44), "");
                    string preset = ReadName(Word(shader, 0x48), "");
                    if (name.Equals("rage_default", StringComparison.OrdinalIgnoreCase))
                        preset = "null.sps";
                    else if (preset.Length == 0)
                        preset = name + ".sps";
                    string[] parameters = preset.ToLowerInvariant() switch
                    {
                        "null.sps" => ["texturesampler", "specularfactor", "specularcolorfactor"],
                        "gta_default.sps" or "gta_alpha.sps" or "gta_decal.sps" => ["texturesampler"],
                        _ => throw new NotSupportedException($"OFT export does not support shader preset '{preset}'."),
                    };
                    var line = new StringBuilder(preset);
                    foreach (string parameter in parameters)
                        line.Append(' ').Append(DescribeShaderParameter(shader, parameter, relative, folder, imageExtension, files));
                    output.Line(line.ToString());
                }
                output.Close();
            }
            else
                output.Line("Shaders 0");
            output.Close();
        }

        string DescribeShaderParameter(ReadOnlySpan<byte> shader, string name, string relative,
            string folder, string imageExtension, Dictionary<string, BundleMember> files)
        {
            int count = Count(Word(shader, 0x1C), 4096, "shader parameters");
            if (count == 0)
                return "null";
            var hashes = Resolve(Word(shader, 0x34), count * 4);
            uint hash = GtaHash.Joaat(name);
            int index = 0;
            while (index < count && Word(hashes, index * 4) != hash)
                index++;
            if (index == count)
                return "null";
            uint parameter = Word(Resolve(Word(shader, 0x14), count * 4), index * 4);
            if (parameter == 0)
                return "null";
            int kind = Resolve(Word(shader, 0x24), count)[index] & 0x7F;
            if (name != "texturesampler")
            {
                if (kind != 1)
                    throw new InvalidDataException($"WFT shader parameter '{name}' does not contain a float value.");
                return Format(Float(Resolve(parameter, 16), 0));
            }
            if (kind != 0)
                throw new InvalidDataException($"WFT shader parameter '{name}' does not contain a texture reference.");
            var textureData = Resolve(parameter, 0x18);
            string textureName = ReadName(Word(textureData, 0x14), "");
            textureName = textureName[(textureName.LastIndexOfAny(['/', '\\']) + 1)..];
            if (textureName.EndsWith(".dds", StringComparison.OrdinalIgnoreCase))
                textureName = textureName[..^4];
            OtdFile.ValidateExportName(textureName);
            // IV stores a grcTextureReference as type 2. The same name may also be embedded by another material.
            if (textureData[8] == 2)
                return textureName;
            var texture = ReadEmbeddedTexture(parameter);
            string imageName = textureName + imageExtension;
            string filename = $"{folder}\\{imageName}";
            if (files.TryGetValue(filename, out var entry))
            {
                if (entry.Texture is not { } other || texture.Width != other.Width || texture.Height != other.Height ||
                    texture.Format != other.Format || texture.Levels != other.Levels || !texture.Data.AsSpan().SequenceEqual(other.Data))
                    throw new InvalidDataException($"Different WFT textures use the same name '{textureName}'.");
            }
            else
                files.Add(filename, new BundleMember(filename, null, texture));
            return $"{relative}\\{imageName}";
        }

        string DescribeModel(uint pointer)
        {
            var model = Resolve(pointer, 0x1C);
            if (model[0x15] > 1)
                throw new NotSupportedException("Unsupported IV mesh skinning flag.");
            bool skinned = model[0x15] == 1;
            if (skinned && (model[0x14] == 0 || Word(model, 0x0C) != 0))
                throw new NotSupportedException("The IV skinned model has unsupported bone or bounds metadata.");
            int count = Half(model, 8);
            int materialCount = Half(model, 0x1A);
            if (count == 0 || materialCount != count)
                throw new InvalidDataException("An OFT mesh requires a material index for each geometry.");
            int boundsCount = count > 1 ? count + 1 : count;
            var geometries = Resolve(Word(model, 4), count * 4);
            var materials = Resolve(Word(model, 0x10), materialCount * 2);
            var output = new Document("Version 11 13");
            output.Line(skinned ? "Skinned 1" : "Skinned 0");
            if (!skinned)
            {
                var bounds = Resolve(Word(model, 0x0C), boundsCount * 16);
                output.Open(FormattableString.Invariant($"Bounds {boundsCount}"));
                for (int i = 0; i < boundsCount; i++)
                    output.Line(Vector4Text(bounds, i * 16));
                output.Close();
            }
            for (int i = 0; i < count; i++)
            {
                output.Open(FormattableString.Invariant($"Mtl {Half(materials, i * 2)}"));
                var geometry = Resolve(Word(geometries, i * 4), 0x40);
                if (Half(geometry, 0x36) != 3)
                    throw new NotSupportedException("OFT export requires triangle-list IV geometry.");
                if (Word(geometry, 0x30) == 0)
                    throw new InvalidDataException("Protected IV mesh geometry cannot be exported as OFT.");
                ushort[] palette = [];
                if (skinned)
                {
                    int bones = Half(geometry, 0x3E);
                    if (bones is < 1 or > byte.MaxValue)
                        throw new NotSupportedException("The IV skinned geometry has an unsupported bone palette.");
                    palette = ReadShorts(Word(geometry, 0x38), bones);
                    for (int j = 0; j < palette.Length; j++)
                        if (palette[j] >= model[0x14])
                            throw new InvalidDataException("The IV skinned geometry refers to a bone outside its model.");
                }
                int streamCount = 0;
                for (int stream = 0; stream < 4; stream++)
                {
                    uint vertices = Word(geometry, 0x0C + stream * 4);
                    uint indices = Word(geometry, 0x1C + stream * 4);
                    if (vertices == 0 && indices == 0)
                        continue;
                    DescribeBuffers(output, stream, vertices, indices, palette);
                    streamCount++;
                }
                if (streamCount == 0)
                    throw new InvalidDataException("An OFT material has no geometry buffers.");
                output.Close();
            }
            return output.Finish();
        }

        void DescribeBuffers(Document output, int stream, uint vertices, uint indices, ushort[] palette)
        {
            var preview = ReadMesh(vertices, indices, 0, []) ?? throw new InvalidDataException("An OFT mesh has empty geometry buffers.");
            var vertex = Resolve(vertices, 0x1C);
            int stride = (int)Word(vertex, 0x0C);
            var declaration = Resolve(Word(vertex, 0x10), 16);
            ulong types = System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(declaration[8..]);
            uint fields = Word(declaration, 0) & 0xFFFF;
            bool skinned = palette.Length != 0;
            if (skinned && (fields != GtaIvDrawableResourceWriter.SkinVertexProfile ||
                types != GtaIvDrawableResourceWriter.VertexTypes || stride != 44 || stream != 0))
                throw new NotSupportedException("IV skinned mesh export requires the PC vertex declaration with one UV set.");
            Span<int> offsets = stackalloc int[16];
            offsets.Fill(-1);
            int end = 0;
            for (int slot = 0; slot < offsets.Length; slot++)
            {
                if ((fields & 1u << slot) == 0)
                    continue;
                offsets[slot] = end;
                end += VertexFieldSizes[FieldType(types, slot)];
            }

            output.Open(FormattableString.Invariant($"Prim {stream}"));
            output.Open(FormattableString.Invariant($"Idx {preview.Indices.Length}"));
            foreach (var row in preview.Indices.Chunk(15))
                output.Line(string.Join(' ', row.Select(index => index.ToString(CultureInfo.InvariantCulture))));
            output.Close();
            output.Open(FormattableString.Invariant($"Verts {preview.VertexCount}"));
            var data = ReadVertexData(vertex, stride * preview.VertexCount);
            for (int i = 0; i < preview.VertexCount; i++)
            {
                var value = data.Slice(i * stride, stride);
                string position = FormatComponent(value, offsets[0], FieldType(types, 0), 0);
                string normal = FormatComponent(value, offsets[3], FieldType(types, 3), 3);
                int color = offsets[4];
                string colorText = color < 0 ? "0 0 0 0" : FormattableString.Invariant($"{value[color + 2]} {value[color + 1]} {value[color]} {value[color + 3]}");
                int tangent = offsets[14];
                if (tangent >= 0 && FieldType(types, 14) != 7)
                    throw new NotSupportedException("OFT export supports four-float IV mesh tangents.");
                string tangentText = tangent < 0 ? "0 0 0 0" : Vector4Text(value, tangent);
                var values = new List<string> { position, normal };
                if (skinned)
                {
                    values.Add(DescribeWeights(value.Slice(offsets[1], 4)));
                    values.Add(DescribeBoneSlots(value.Slice(offsets[2], 4), palette));
                }
                values.Add(colorText);
                values.Add(tangentText);
                for (int uv = 0; uv < (skinned ? 2 : 6); uv++)
                    values.Add(FormatComponent(value, offsets[6 + uv], FieldType(types, 6 + uv), 6));
                output.Line(string.Join(" / ", values));
            }
            output.Close();
            output.Close();
        }

        static string DescribeWeights(ReadOnlySpan<byte> weights) =>
            $"{Format(weights[0] / 255f)} {Format(weights[1] / 255f)} {Format(weights[2] / 255f)} {Format(weights[3] / 255f)}";

        static string DescribeBoneSlots(ReadOnlySpan<byte> slots, ushort[] palette)
        {
            if (slots[0] >= palette.Length || slots[1] >= palette.Length || slots[2] >= palette.Length || slots[3] >= palette.Length)
                throw new InvalidDataException("An IV skinned vertex points outside its bone palette.");
            return FormattableString.Invariant($"{palette[slots[0]]} {palette[slots[1]]} {palette[slots[2]]} {palette[slots[3]]}");
        }

        static string FormatComponent(ReadOnlySpan<byte> vertex, int offset, int type, int semantic)
        {
            if (offset < 0)
                return semantic == 6 ? "0 0" : "0 0 0";
            var value = ReadComponent(vertex[offset..], type, semantic);
            string text = $"{Format(value.X)} {Format(value.Y)}";
            return semantic == 6 ? text : text + " " + Format(value.Z);
        }

        string DescribeSkeleton(uint pointer, bool strictFlags)
        {
            var header = Resolve(pointer, 0x34);
            int count = Half(header, 0x14);
            if (count is < 1 or > 4096 || Word(header, 0x30) != 0)
                throw new NotSupportedException("OFT export requires a skeleton without an external joint file.");
            uint bonesPointer = Word(header, 0);
            var data = Resolve(bonesPointer, count * IvBoneSize);
            if (strictFlags)
            {
                if (Word(header, 0x1C) >> GtaIvSkeletonImport.SkeletonFlags.Length != 0)
                    throw new NotSupportedException("The IV openFormats skeleton cannot represent these skeleton flags.");
                for (int i = 0; i < count; i++)
                    if (Word(data, i * IvBoneSize + 4) >> GtaIvSkeletonImport.BoneFlags.Length != 0)
                        throw new NotSupportedException("The IV openFormats skeleton cannot represent these bone flags.");
            }
            uint parentsPointer = Word(header, 4);
            var parents = parentsPointer == 0 ? ReadOnlySpan<byte>.Empty : Resolve(parentsPointer, count * 4);
            var childLists = Enumerable.Range(0, count).Select(_ => new List<int>()).ToArray();
            for (int i = 1; i < count; i++)
            {
                int parent = ReadParent(bonesPointer, data.Slice(i * IvBoneSize, IvBoneSize), parents, i);
                if (parent < 0)
                    throw new NotSupportedException("OFT export requires one connected skeleton with parent bones before children.");
                childLists[parent].Add(i);
            }
            var output = new Document("Version 107 11");
            output.Line(FormattableString.Invariant($"NumBones {count}"));
            output.Line(WriteFlags(Word(header, 0x1C), GtaIvSkeletonImport.SkeletonFlags));
            DescribeBone(output, data, childLists, 0);
            return output.Finish();
        }

        void DescribeBone(Document output, ReadOnlySpan<byte> bones, List<int>[] children, int index)
        {
            var bone = bones.Slice(index * IvBoneSize, IvBoneSize);
            string name = ReadName(Word(bone, 0), "");
            OtdFile.ValidateExportName(name);
            output.Open("bone " + name);
            output.Line(WriteFlags(Word(bone, 4), GtaIvSkeletonImport.BoneFlags));
            output.Line(FormattableString.Invariant($"Index {Half(bone, 0x14)}"));
            output.Line(FormattableString.Invariant($"Id {Half(bone, 0x16)}"));
            output.Line(FormattableString.Invariant($"Mirror {Half(bone, 0x18)}"));
            for (int i = 0; i < GtaIvSkeletonImport.BoneVectors.Length; i++)
                output.Line(GtaIvSkeletonImport.BoneVectors[i] + " " + Vector4Text(bone, 0x20 + i * 16));
            if (children[index].Count != 0)
            {
                output.Open("Children");
                foreach (int child in children[index])
                    DescribeBone(output, bones, children, child);
                output.Close();
            }
            output.Close();
        }

        static string WriteFlags(uint bits, IReadOnlyList<string> names)
        {
            var flags = names.Where((_, index) => (bits & (1u << index)) != 0).ToArray();
            return flags.Length == 0 ? "Flags" : "Flags " + string.Join(' ', flags);
        }

        static void DescribeMatrix(Document output, string name, ReadOnlySpan<byte> data, int offset)
        {
            output.Open(name);
            for (int row = 0; row < 4; row++)
                output.Line(Vector3Text(data, offset + row * 16));
            output.Close();
        }

        static string Vector3Text(ReadOnlySpan<byte> data, int offset) =>
            $"{Format(Float(data, offset))} {Format(Float(data, offset + 4))} {Format(Float(data, offset + 8))}";

        static string Vector4Text(ReadOnlySpan<byte> data, int offset)
        {
            float w = Float(data, offset + 12);
            return Vector3Text(data, offset) + (float.IsNaN(w) ? "" : " " + Format(w));
        }
    }
}
