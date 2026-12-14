using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using System.Text.Json;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Formats.Gltf;

/// <summary>A skinned mesh read from glTF: the drawable (one geometry per primitive), the skeleton its skin uses and the
/// name of each primitive's material.</summary>
public sealed record GltfSkinnedMesh(string Name, Drawable Drawable, Skeleton Skeleton, IReadOnlyList<string> Materials);

/// <summary>
/// Reads the skinned meshes of a binary glTF (.glb), as the converter's Blender stage writes them, into OpenSix's model
/// types so the GTA VI part writers can take them like GTA V parts: each mesh becomes a <see cref="Drawable"/> (positions,
/// normals, first UV set, up to four bone weights per vertex, bone indices into its skin's joints) and its skin a
/// <see cref="Skeleton"/> in the bind pose (from the inverse bind matrices). glTF is Y-up; everything is turned back to
/// RAGE's Z-up.
/// </summary>
public static class GltfSkinnedReader
{
    // glTF (Y-up) to RAGE (Z-up): (x, y, z) -> (x, -z, y). For row-vector matrices, M_rage = R * M_gltf * R^-1 where
    // p_rage * R = p_gltf.
    static readonly Matrix4x4 ToGltf = new(1, 0, 0, 0, 0, 0, -1, 0, 0, 1, 0, 0, 0, 0, 0, 1);
    static readonly Matrix4x4 FromGltf = Matrix4x4.Transpose(ToGltf);

    static Vector3 ToRage(Vector3 v) => new(v.X, -v.Z, v.Y);

    public static IReadOnlyList<GltfSkinnedMesh> Read(string path)
    {
        byte[] file = File.ReadAllBytes(path);
        if (BinaryPrimitives.ReadUInt32LittleEndian(file) != 0x46546C67)
            throw new InvalidDataException($"{path} is not a binary glTF.");
        int jsonLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(12));
        using var json = JsonDocument.Parse(file.AsMemory(20, jsonLength));
        int binAt = 20 + jsonLength + 8;
        var bin = file.AsMemory(binAt, (int)BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(20 + jsonLength)));
        var root = json.RootElement;
        var nodes = root.GetProperty("nodes");
        var accessors = root.GetProperty("accessors");
        var views = root.GetProperty("bufferViews");

        float[] Floats(int accessor, int components)
        {
            var a = accessors[accessor];
            int count = a.GetProperty("count").GetInt32(), type = a.GetProperty("componentType").GetInt32();
            bool normalized = a.TryGetProperty("normalized", out var n) && n.GetBoolean();
            var view = views[a.GetProperty("bufferView").GetInt32()];
            int offset = (view.TryGetProperty("byteOffset", out var vo) ? vo.GetInt32() : 0) + (a.TryGetProperty("byteOffset", out var ao) ? ao.GetInt32() : 0);
            int size = type switch { 5126 or 5125 => 4, 5123 or 5122 => 2, _ => 1 };
            int stride = view.TryGetProperty("byteStride", out var s) ? s.GetInt32() : size * components;
            var span = bin.Span;
            var result = new float[count * components];
            for (int i = 0; i < count; i++)
                for (int c = 0; c < components; c++)
                {
                    var at = span[(offset + i * stride + c * size)..];
                    result[i * components + c] = type switch
                    {
                        5126 => BinaryPrimitives.ReadSingleLittleEndian(at),
                        5125 => BinaryPrimitives.ReadUInt32LittleEndian(at),
                        5123 => normalized ? BinaryPrimitives.ReadUInt16LittleEndian(at) / 65535f : BinaryPrimitives.ReadUInt16LittleEndian(at),
                        5122 => BinaryPrimitives.ReadInt16LittleEndian(at),
                        5121 => normalized ? at[0] / 255f : at[0],
                        _ => (sbyte)at[0],
                    };
                }
            return result;
        }

        // World matrices of every node (glTF space).
        var local = new Matrix4x4[nodes.GetArrayLength()];
        var parent = Enumerable.Repeat(-1, local.Length).ToArray();
        for (int i = 0; i < local.Length; i++)
        {
            var node = nodes[i];
            if (node.TryGetProperty("matrix", out var m))
            {
                var v = m.EnumerateArray().Select(e => e.GetSingle()).ToArray();
                local[i] = new Matrix4x4(v[0], v[1], v[2], v[3], v[4], v[5], v[6], v[7], v[8], v[9], v[10], v[11], v[12], v[13], v[14], v[15]);
            }
            else
            {
                var t = node.TryGetProperty("translation", out var tr) ? Vec3(tr) : Vector3.Zero;
                var r = node.TryGetProperty("rotation", out var ro) ? new Quaternion(ro[0].GetSingle(), ro[1].GetSingle(), ro[2].GetSingle(), ro[3].GetSingle()) : Quaternion.Identity;
                var sc = node.TryGetProperty("scale", out var sca) ? Vec3(sca) : Vector3.One;
                local[i] = Matrix4x4.CreateScale(sc) * Matrix4x4.CreateFromQuaternion(r) * Matrix4x4.CreateTranslation(t);
            }
            if (node.TryGetProperty("children", out var children))
                foreach (var child in children.EnumerateArray())
                    parent[child.GetInt32()] = i;
        }

        var result = new List<GltfSkinnedMesh>();
        var weightBytes = new int[4];
        for (int n = 0; n < local.Length; n++)
        {
            var node = nodes[n];
            if (!node.TryGetProperty("mesh", out var meshIndex) || !node.TryGetProperty("skin", out var skinIndex))
                continue;
            var skin = root.GetProperty("skins")[skinIndex.GetInt32()];
            int[] joints = [.. skin.GetProperty("joints").EnumerateArray().Select(j => j.GetInt32())];
            var ibm = Floats(skin.GetProperty("inverseBindMatrices").GetInt32(), 16);

            // The skin's skeleton in the bind pose (RAGE space), parents first.
            var skeleton = new Skeleton();
            var jointIndex = joints.Select((node, i) => (node, i)).ToDictionary(p => p.node, p => p.i);
            var globals = new Matrix4x4[joints.Length];
            for (int j = 0; j < joints.Length; j++)
            {
                var b = ibm.AsSpan(j * 16, 16);
                var inverseBind = new Matrix4x4(b[0], b[1], b[2], b[3], b[4], b[5], b[6], b[7], b[8], b[9], b[10], b[11], b[12], b[13], b[14], b[15]);
                Matrix4x4.Invert(inverseBind, out var global);
                globals[j] = ToGltf * global * FromGltf;
            }
            // Parents first (the retarget walks the bones in order): the skin's joints by depth, and each joint's place.
            int ParentJoint(int j)
            {
                int p = parent[joints[j]];
                while (p >= 0 && !jointIndex.ContainsKey(p))
                    p = parent[p];
                return p >= 0 ? jointIndex[p] : -1;
            }
            int Depth(int j) => ParentJoint(j) is >= 0 and var p ? Depth(p) + 1 : 0;
            int[] order = [.. Enumerable.Range(0, joints.Length).OrderBy(Depth).ThenBy(j => j)];
            var place = new int[joints.Length];
            for (int i = 0; i < order.Length; i++)
                place[order[i]] = i;
            foreach (int j in order)
            {
                int parentJoint = ParentJoint(j);
                var localMatrix = globals[j];
                if (parentJoint >= 0 && Matrix4x4.Invert(globals[parentJoint], out var parentInverse))
                    localMatrix = globals[j] * parentInverse;
                string name = nodes[joints[j]].TryGetProperty("name", out var nm) ? nm.GetString() ?? "" : "";
                skeleton.Bones.Add(new Bone(name, 0, parentJoint >= 0 ? place[parentJoint] : -1, localMatrix) { Global = globals[j] });
            }
            ushort[] palette = joints.Length > 255
                ? throw new InvalidDataException($"A skin of {joints.Length} joints; a palette holds 255.")
                : [.. place.Select(i => (ushort)i)];

            var mesh = root.GetProperty("meshes")[meshIndex.GetInt32()];
            string meshName = node.TryGetProperty("name", out var nodeName) ? nodeName.GetString() ?? "" : "";
            var geometries = new List<DrawableGeometry>();
            var materials = new List<string>();
            var lo = new Vector3(float.MaxValue);
            var hi = new Vector3(float.MinValue);
            foreach (var primitive in mesh.GetProperty("primitives").EnumerateArray())
            {
                var attributes = primitive.GetProperty("attributes");
                materials.Add(primitive.TryGetProperty("material", out var material) &&
                    root.GetProperty("materials")[material.GetInt32()].TryGetProperty("name", out var materialName) ? materialName.GetString() ?? "" : "");
                var positions = Floats(attributes.GetProperty("POSITION").GetInt32(), 3);
                int count = positions.Length / 3;
                var normals = attributes.TryGetProperty("NORMAL", out var na) ? Floats(na.GetInt32(), 3) : null;
                var uvs = attributes.TryGetProperty("TEXCOORD_0", out var ua) ? Floats(ua.GetInt32(), 2) : null;
                var jointIds = attributes.TryGetProperty("JOINTS_0", out var ja) ? Floats(ja.GetInt32(), 4) : null;
                var weights = attributes.TryGetProperty("WEIGHTS_0", out var wa) ? Floats(wa.GetInt32(), 4) : null;
                if (count > 65535)
                    throw new InvalidDataException($"{meshName}: a primitive with {count:N0} vertices is over the 65,535 a GTA part geometry takes.");
                var indices = primitive.TryGetProperty("indices", out var ia)
                    ? Floats(ia.GetInt32(), 1).Select(i => (ushort)i).ToArray()
                    : [.. Enumerable.Range(0, count).Select(i => (ushort)i)];

                const int Stride = 40;   // position f32x3, weights u8x4, bone slots u8x4, normal f32x3, uv f32x2
                var vertices = new byte[count * Stride];
                for (int v = 0; v < count; v++)
                {
                    var at = vertices.AsSpan(v * Stride);
                    var position = ToRage(new Vector3(positions[v * 3], positions[v * 3 + 1], positions[v * 3 + 2]));
                    lo = Vector3.Min(lo, position);
                    hi = Vector3.Max(hi, position);
                    WriteVector(at, position);
                    // Weights to bytes summing to 255 (the largest takes the rounding).
                    // One buffer for every vertex: a stackalloc in this loop would take stack for each vertex until the
                    // method returns, and a model of some 65 thousand vertices overflowed it.
                    Span<int> bytes = weightBytes;
                    bytes.Clear();
                    float total = 0;
                    for (int k = 0; k < 4; k++)
                        total += weights?[v * 4 + k] ?? (k == 0 ? 1 : 0);
                    int sum = 0, heaviest = 0;
                    for (int k = 0; k < 4; k++)
                    {
                        float w = weights?[v * 4 + k] ?? (k == 0 ? 1 : 0);
                        bytes[k] = total > 0 ? (int)MathF.Round(w / total * 255) : (k == 0 ? 255 : 0);
                        sum += bytes[k];
                        if (bytes[k] > bytes[heaviest]) heaviest = k;
                    }
                    bytes[heaviest] += 255 - sum;
                    for (int k = 0; k < 4; k++)
                    {
                        at[12 + k] = (byte)Math.Clamp(bytes[k], 0, 255);
                        int joint = jointIds == null ? 0 : (int)jointIds[v * 4 + k];
                        at[16 + k] = (byte)Math.Clamp(joint, 0, 255);
                    }
                    var normal = normals == null ? Vector3.UnitZ : ToRage(new Vector3(normals[v * 3], normals[v * 3 + 1], normals[v * 3 + 2]));
                    WriteVector(at[20..], normal);
                    BinaryPrimitives.WriteSingleLittleEndian(at[32..], uvs?[v * 2] ?? 0);
                    BinaryPrimitives.WriteSingleLittleEndian(at[36..], uvs?[v * 2 + 1] ?? 0);
                }
                var geometry = new DrawableGeometry
                {
                    ShaderIndex = 0,
                    VertexCount = count,
                    Stride = Stride,
                    // Slots 0 position, 1 weights, 2 bone slots, 3 normal, 6 uv0; types 6 f32x3, 8/9 u8x4, 5 f32x2.
                    ComponentFlags = 0b100_1111,
                    ComponentTypes = 6ul | 8ul << 4 | 9ul << 8 | 6ul << 12 | 5ul << 24,
                    Vertices = vertices,
                    Indices = indices,
                    BonePalette = palette,
                };
                if (!geometry.LayoutMatchesStride())
                    throw new InvalidOperationException("The vertex layout does not match its stride.");
                geometries.Add(geometry);
            }
            var drawable = new Drawable { Name = meshName, Skeleton = skeleton, BoundsMin = lo, BoundsMax = hi };
            drawable.Shaders.Add(new DrawableShader());
            drawable.Lods[0].AddRange(geometries);
            result.Add(new GltfSkinnedMesh(meshName, drawable, skeleton, materials));
        }
        return result;
    }

    static Vector3 Vec3(JsonElement e) => new(e[0].GetSingle(), e[1].GetSingle(), e[2].GetSingle());

    static void WriteVector(Span<byte> at, Vector3 v)
    {
        BinaryPrimitives.WriteSingleLittleEndian(at, v.X);
        BinaryPrimitives.WriteSingleLittleEndian(at[4..], v.Y);
        BinaryPrimitives.WriteSingleLittleEndian(at[8..], v.Z);
    }
}
