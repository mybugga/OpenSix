using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Formats.Gltf;

/// <summary>
/// Writes a skinned model as binary glTF (.glb): one node per bone in the bind pose, one mesh per drawable (its highest
/// level of detail, a primitive per geometry) skinned to all bones, positions, normals, the first UV set and up to four
/// bone weights per vertex. RAGE models are Z-up; a root node turns them Y-up as glTF expects, so Blender imports them
/// upright. Used to bring GTA VI peds into Blender (converter/), where custom models are fitted to their skeletons.
/// </summary>
public static class GltfSkinnedWriter
{
    public static void Write(string path, Skeleton skeleton, IReadOnlyList<Drawable> drawables, IReadOnlyList<string>? names = null)
    {
        var bin = new MemoryStream();
        var accessors = new JsonArray();
        var views = new JsonArray();

        int View(ReadOnlySpan<byte> data, int? target = null)
        {
            while (bin.Length % 4 != 0)
                bin.WriteByte(0);
            var view = new JsonObject { ["buffer"] = 0, ["byteOffset"] = bin.Length, ["byteLength"] = data.Length };
            if (target is int t)
                view["target"] = t;
            bin.Write(data);
            views.Add(view);
            return views.Count - 1;
        }

        int Accessor(int view, int componentType, int count, string type, JsonArray? min = null, JsonArray? max = null)
        {
            var accessor = new JsonObject { ["bufferView"] = view, ["componentType"] = componentType, ["count"] = count, ["type"] = type };
            if (min != null) accessor["min"] = min;
            if (max != null) accessor["max"] = max;
            accessors.Add(accessor);
            return accessors.Count - 1;
        }

        // Bones: nodes 1..n under the root (node 0).
        var nodes = new JsonArray();
        var root = new JsonObject
        {
            ["name"] = "Root",
            // -90 degrees about X: RAGE's Z-up to glTF's Y-up.
            ["rotation"] = new JsonArray(-MathF.Sqrt(0.5f), 0f, 0f, MathF.Sqrt(0.5f)),
        };
        nodes.Add(root);
        var bones = skeleton.Bones;
        var children = new List<int>[bones.Count];
        var rootChildren = new JsonArray();
        for (int i = 0; i < bones.Count; i++)
        {
            Matrix4x4.Decompose(bones[i].Local, out var scale, out var rotation, out var translation);
            nodes.Add(new JsonObject
            {
                ["name"] = string.IsNullOrEmpty(bones[i].Name) ? $"bone_{i}" : bones[i].Name,
                ["translation"] = new JsonArray(translation.X, translation.Y, translation.Z),
                ["rotation"] = new JsonArray(rotation.X, rotation.Y, rotation.Z, rotation.W),
                ["scale"] = new JsonArray(scale.X, scale.Y, scale.Z),
            });
            children[i] = [];
        }
        for (int i = 0; i < bones.Count; i++)
            if (bones[i].Parent >= 0 && bones[i].Parent < bones.Count)
                children[bones[i].Parent].Add(i + 1);
            else
                rootChildren.Add(i + 1);
        for (int i = 0; i < bones.Count; i++)
            if (children[i].Count > 0)
                nodes[i + 1]!["children"] = new JsonArray([.. children[i].Select(c => (JsonNode)c)]);

        // Skin: every bone; inverse bind matrices from the bind pose (System.Numerics' row-major layout is glTF's column-major).
        var ibm = new byte[bones.Count * 64];
        for (int i = 0; i < bones.Count; i++)
        {
            Matrix4x4.Invert(bones[i].Global, out var inverse);
            float[] m = [inverse.M11, inverse.M12, inverse.M13, inverse.M14, inverse.M21, inverse.M22, inverse.M23, inverse.M24,
                inverse.M31, inverse.M32, inverse.M33, inverse.M34, inverse.M41, inverse.M42, inverse.M43, inverse.M44];
            for (int k = 0; k < 16; k++)
                BinaryPrimitives.WriteSingleLittleEndian(ibm.AsSpan(i * 64 + k * 4), m[k]);
        }
        int ibmAccessor = Accessor(View(ibm), 5126, bones.Count, "MAT4");
        var skin = new JsonObject
        {
            ["inverseBindMatrices"] = ibmAccessor,
            ["joints"] = new JsonArray([.. Enumerable.Range(1, bones.Count).Select(i => (JsonNode)i)]),
            ["skeleton"] = 0,
        };

        var meshes = new JsonArray();
        for (int d = 0; d < drawables.Count; d++)
        {
            var lod = drawables[d].Lods.FirstOrDefault(l => l.Count > 0);
            if (lod == null)
                continue;
            var primitives = new JsonArray();
            foreach (var geometry in lod)
                primitives.Add(Primitive(geometry, bones.Count, View, Accessor));
            if (primitives.Count == 0)
                continue;
            string name = names != null && d < names.Count ? names[d] : drawables[d].Name;
            meshes.Add(new JsonObject { ["name"] = name, ["primitives"] = primitives });
            nodes.Add(new JsonObject { ["name"] = name, ["mesh"] = meshes.Count - 1, ["skin"] = 0 });
            rootChildren.Add(nodes.Count - 1);
        }
        root["children"] = rootChildren;

        var document = new JsonObject
        {
            ["asset"] = new JsonObject { ["version"] = "2.0", ["generator"] = "OpenSix" },
            ["scene"] = 0,
            ["scenes"] = new JsonArray(new JsonObject { ["nodes"] = new JsonArray(0) }),
            ["nodes"] = nodes,
            ["meshes"] = meshes,
            ["skins"] = new JsonArray(skin),
            ["accessors"] = accessors,
            ["bufferViews"] = views,
            ["buffers"] = new JsonArray(new JsonObject { ["byteLength"] = bin.Length }),
        };
        WriteGlb(path, document, bin.ToArray());
    }

    static JsonObject Primitive(DrawableGeometry geometry, int boneCount, Func<ReadOnlySpan<byte>, int?, int> view,
        Func<int, int, int, string, JsonArray?, JsonArray?, int> accessor)
    {
        int count = geometry.VertexCount;
        var positions = geometry.Positions();
        var attributes = new JsonObject();
        var bytes = new byte[count * 12];
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        for (int v = 0; v < count; v++)
        {
            WriteVector(bytes, v * 12, positions[v]);
            min = Vector3.Min(min, positions[v]);
            max = Vector3.Max(max, positions[v]);
        }
        attributes["POSITION"] = accessor(view(bytes, 34962), 5126, count, "VEC3", new JsonArray(min.X, min.Y, min.Z), new JsonArray(max.X, max.Y, max.Z));
        if (geometry.Normals() is { } normals)
        {
            bytes = new byte[count * 12];
            for (int v = 0; v < count; v++)
                WriteVector(bytes, v * 12, normals[v].LengthSquared() > 1e-8f ? Vector3.Normalize(normals[v]) : Vector3.UnitZ);
            attributes["NORMAL"] = accessor(view(bytes, 34962), 5126, count, "VEC3", null, null);
        }
        if (geometry.TexCoords(0) is { } uvs)
        {
            bytes = new byte[count * 8];
            for (int v = 0; v < count; v++)
            {
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(v * 8), uvs[v].X);
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(v * 8 + 4), uvs[v].Y);
            }
            attributes["TEXCOORD_0"] = accessor(view(bytes, 34962), 5126, count, "VEC2", null, null);
        }

        // Weights: four (bone slot, weight) bytes per vertex through the palette; a rigid model goes to one bone.
        var joints = new byte[count * 8];
        var weights = new byte[count * 16];
        var palette = geometry.BonePalette.Span;
        int weightAt = geometry.OffsetOf(1), boneAt = geometry.OffsetOf(2);
        bool packed = weightAt >= 0 && boneAt >= 0;
        int rigid = geometry.RigidBoneIndex ?? 0;
        for (int v = 0; v < count; v++)
        {
            float total = 0;
            Span<float> w = stackalloc float[4];
            Span<int> j = stackalloc int[4];
            for (int i = 0; i < 4; i++)
            {
                if (packed)
                {
                    int slot = geometry.Vertices[v * geometry.Stride + boneAt + i];
                    int bone = palette.IsEmpty ? slot : slot < palette.Length ? palette[slot] : 0;
                    j[i] = bone < boneCount ? bone : 0;
                    w[i] = geometry.Vertices[v * geometry.Stride + weightAt + i];
                }
                else
                {
                    j[i] = i == 0 ? rigid : 0;
                    w[i] = i == 0 ? 1 : 0;
                }
                total += w[i];
            }
            if (total <= 0)
            {
                w[0] = 1;
                total = 1;
            }
            for (int i = 0; i < 4; i++)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(joints.AsSpan(v * 8 + i * 2), (ushort)j[i]);
                BinaryPrimitives.WriteSingleLittleEndian(weights.AsSpan(v * 16 + i * 4), w[i] / total);
            }
        }
        attributes["JOINTS_0"] = accessor(view(joints, 34962), 5123, count, "VEC4", null, null);
        attributes["WEIGHTS_0"] = accessor(view(weights, 34962), 5126, count, "VEC4", null, null);

        var indices = new byte[geometry.Indices.Length * 4];
        for (int i = 0; i < geometry.Indices.Length; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(indices.AsSpan(i * 4), geometry.Indices[i]);
        int indexAccessor = accessor(view(indices, 34963), 5125, geometry.Indices.Length, "SCALAR", null, null);
        return new JsonObject { ["attributes"] = attributes, ["indices"] = indexAccessor, ["mode"] = 4 };
    }

    static void WriteVector(byte[] bytes, int at, Vector3 value)
    {
        BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(at), value.X);
        BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(at + 4), value.Y);
        BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(at + 8), value.Z);
    }

    static void WriteGlb(string path, JsonObject document, byte[] bin)
    {
        byte[] json = Encoding.UTF8.GetBytes(document.ToJsonString(new JsonSerializerOptions { WriteIndented = false }));
        int jsonLength = (json.Length + 3) & ~3, binLength = (bin.Length + 3) & ~3;
        using var file = File.Create(path);
        Span<byte> header = stackalloc byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(header, 0x46546C67);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], 2);
        BinaryPrimitives.WriteUInt32LittleEndian(header[8..], (uint)(12 + 8 + jsonLength + 8 + binLength));
        file.Write(header);
        Span<byte> chunk = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(chunk, (uint)jsonLength);
        BinaryPrimitives.WriteUInt32LittleEndian(chunk[4..], 0x4E4F534A);
        file.Write(chunk);
        file.Write(json);
        for (int i = json.Length; i < jsonLength; i++) file.WriteByte(0x20);
        BinaryPrimitives.WriteUInt32LittleEndian(chunk, (uint)binLength);
        BinaryPrimitives.WriteUInt32LittleEndian(chunk[4..], 0x004E4942);
        file.Write(chunk);
        file.Write(bin);
        for (int i = bin.Length; i < binLength; i++) file.WriteByte(0);
    }
}
