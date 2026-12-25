using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Crypto;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// Reads skeletal animations from outside files: glTF / GLB, BVH, Unreal PSA and GTA V clip dictionaries (.ycd, on a GTA V
/// ped skeleton) natively, and every format Blender imports (FBX, Collada DAE, and the rest) through a headless Blender run
/// that converts them to GLB first.
/// </summary>
public static class Gta6AnimationReaders
{
    /// <summary>The formats read without Blender.</summary>
    public static readonly string[] NativeExtensions = [".glb", ".gltf", ".bvh", ".psa", ".ycd"];
    /// <summary>The formats converted through Blender.</summary>
    public static readonly string[] BlenderExtensions = [".fbx", ".dae", ".abc", ".usd", ".usda", ".usdc", ".usdz"];

    /// <summary>
    /// Every animation in a file (a glTF, FBX or YCD can hold several), named after the file, its takes or its clips. A
    /// GTA V clip dictionary needs the GTA V skeleton its clips drive (<see cref="LoadGtavSkeleton"/>). A damaged file is an
    /// <see cref="InvalidDataException"/> that says so.
    /// </summary>
    public static IReadOnlyList<Gta6AnimationSource> Read(string path, string? blender = null, Func<Skeleton>? gtavSkeleton = null)
    {
        string extension = Path.GetExtension(path).ToLowerInvariant();
        return extension switch
        {
            ".glb" or ".gltf" => Whole(path, ReadGltf),
            ".bvh" => [Whole(path, ReadBvh)],
            ".psa" => [Whole(path, ReadPsa)],
            ".ycd" => Clips(gtavSkeleton?.Invoke() ?? throw new InvalidOperationException(
                "A GTA V .ycd needs the GTA V skeleton its clips drive: give the GTA V game folder or a ped .ydd / .yft with --gtav.")),
            _ when BlenderExtensions.Contains(extension) => ReadThroughBlender(path, blender),
            _ => throw new InvalidDataException($"'{Path.GetFileName(path)}' is not an animation format OpenSix reads (glTF, GLB, BVH, PSA, or FBX / DAE through Blender)."),
        };

        IReadOnlyList<Gta6AnimationSource> Clips(Skeleton skeleton) => Whole(path, file => ReadYcd(file, skeleton));
    }

    // Reading a damaged file goes wrong anywhere in it, in the way of what is being read there.
    static T Whole<T>(string path, Func<string, T> read)
    {
        try
        {
            return read(path);
        }
        catch (Exception error) when (error is JsonException or FormatException or InvalidOperationException or KeyNotFoundException or ArgumentException or IndexOutOfRangeException
            or NullReferenceException or OverflowException)
        {
            string what = error is JsonException or FormatException ? error.Message : "something in it is missing, cut off or not what it should be.";
            throw new InvalidDataException($"'{Path.GetFileName(path)}' is damaged, or not what its name says: {what}", error);
        }
    }

    // Room for the poses. A damaged file may have none, or ask for more than there is memory for; no animation has this many.
    static Gta6SourcePose[][] Poses(double frames, int bones)
    {
        const int Most = 50_000_000;
        return frames >= 1 && bones > 0 && frames * bones <= Most ? new Gta6SourcePose[(int)frames][]
            : throw new InvalidDataException($"The file says that it has {frames:N0} frames of {bones:N0} bones, which can't be.");
    }

    // glTF 2.0: nodes (TRS or matrix) and their animation channels. Each animation is one clip, sampled at its keys' rate.
    public static IReadOnlyList<Gta6AnimationSource> ReadGltf(string path)
    {
        byte[] file = File.ReadAllBytes(path);
        JsonNode json;
        byte[]? glbBinary = null;
        if (file.Length >= 20 && BinaryPrimitives.ReadUInt32LittleEndian(file) == 0x46546C67)
        {
            int jsonLength = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(12));
            json = JsonNode.Parse(file.AsSpan(20, jsonLength))!;
            int at = 20 + jsonLength;
            if (at + 8 <= file.Length && BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(at + 4)) == 0x004E4942)
                glbBinary = file.AsSpan(at + 8, BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(at))).ToArray();
        }
        else
            json = JsonNode.Parse(file)!;
        var buffers = (json["buffers"]?.AsArray() ?? []).Select((buffer, i) =>
        {
            string? uri = buffer?["uri"]?.GetValue<string>();
            if (uri == null)
                return glbBinary ?? throw new InvalidDataException("The glTF buffer has no data.");
            if (uri.StartsWith("data:", StringComparison.Ordinal))
                return Convert.FromBase64String(uri[(uri.IndexOf(',') + 1)..]);
            return File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, Uri.UnescapeDataString(uri)));
        }).ToArray();
        float[][] Accessor(int index)
        {
            var accessor = json["accessors"]![index]!;
            var view = json["bufferViews"]![accessor["bufferView"]!.GetValue<int>()]!;
            int components = accessor["type"]!.GetValue<string>() switch { "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, "MAT4" => 16, var t => throw new InvalidDataException($"Unsupported glTF accessor type {t}.") };
            int componentType = accessor["componentType"]!.GetValue<int>();
            int size = componentType switch { 5126 => 4, 5122 or 5123 => 2, 5120 or 5121 => 1, _ => throw new InvalidDataException($"Unsupported glTF component type {componentType}.") };
            bool normalized = accessor["normalized"]?.GetValue<bool>() ?? false;
            int count = accessor["count"]!.GetValue<int>();
            int stride = view["byteStride"]?.GetValue<int>() is { } given and > 0 ? given : components * size;
            int start = (view["byteOffset"]?.GetValue<int>() ?? 0) + (accessor["byteOffset"]?.GetValue<int>() ?? 0);
            var data = buffers[view["buffer"]!.GetValue<int>()];
            if (count < 0 || stride < components * size || count > 0 && start + (count - 1L) * stride + components * size > data.Length)
                throw new InvalidDataException("The glTF file has less data than it says.");
            var result = new float[count][];
            for (int i = 0; i < count; i++)
            {
                result[i] = new float[components];
                for (int c = 0; c < components; c++)
                {
                    var at = data.AsSpan(start + i * stride + c * size);
                    result[i][c] = componentType switch
                    {
                        5126 => BinaryPrimitives.ReadSingleLittleEndian(at),
                        5122 => normalized ? Math.Max(BinaryPrimitives.ReadInt16LittleEndian(at) / 32767f, -1) : BinaryPrimitives.ReadInt16LittleEndian(at),
                        5123 => normalized ? BinaryPrimitives.ReadUInt16LittleEndian(at) / 65535f : BinaryPrimitives.ReadUInt16LittleEndian(at),
                        5120 => normalized ? Math.Max((sbyte)at[0] / 127f, -1) : (sbyte)at[0],
                        _ => normalized ? at[0] / 255f : at[0],
                    };
                }
            }
            return result;
        }

        var nodes = json["nodes"]?.AsArray() ?? throw new InvalidDataException("The glTF file has no nodes.");
        var parentOf = new int[nodes.Count];
        Array.Fill(parentOf, -1);
        for (int i = 0; i < nodes.Count; i++)
            foreach (var child in nodes[i]?["children"]?.AsArray() ?? [])
                parentOf[child!.GetValue<int>()] = i;
        // Each before its children.
        var order = new List<int>();
        var next = new Stack<int>(Enumerable.Range(0, nodes.Count).Where(i => parentOf[i] < 0).Reverse());
        while (next.TryPop(out int node))
        {
            // It would go on for ever where they are in a ring.
            if (order.Count == nodes.Count)
                throw new InvalidDataException("The glTF file has a node that is under more than one other.");
            order.Add(node);
            foreach (var child in (nodes[node]?["children"]?.AsArray() ?? []).Reverse())
                next.Push(child!.GetValue<int>());
        }
        var position = new int[nodes.Count];
        for (int i = 0; i < order.Count; i++)
            position[order[i]] = i;
        var rest = order.Select(i => NodePose(nodes[i]!)).ToArray();
        string[] names = order.Select(i => nodes[i]?["name"]?.GetValue<string>() ?? $"node{i}").ToArray();
        int[] parents = order.Select(i => parentOf[i] < 0 ? -1 : position[parentOf[i]]).ToArray();

        var animations = json["animations"]?.AsArray() ?? [];
        if (animations.Count == 0)
            throw new InvalidDataException($"'{Path.GetFileName(path)}' holds no animation.");
        var sources = new List<Gta6AnimationSource>();
        for (int a = 0; a < animations.Count; a++)
        {
            var animation = animations[a]!;
            var samplers = animation["samplers"]!.AsArray();
            var channels = new List<(int Node, string Path, float[] Times, float[][] Values, string Interpolation)>();
            float start = float.MaxValue, end = 0, step = float.MaxValue;
            foreach (var channel in animation["channels"]!.AsArray())
            {
                var target = channel!["target"]!;
                if (target["node"] == null)
                    continue;
                var sampler = samplers[channel["sampler"]!.GetValue<int>()]!;
                var times = Accessor(sampler["input"]!.GetValue<int>()).Select(t => t[0]).ToArray();
                var values = Accessor(sampler["output"]!.GetValue<int>());
                string interpolation = sampler["interpolation"]?.GetValue<string>() ?? "LINEAR";
                channels.Add((target["node"]!.GetValue<int>(), target["path"]!.GetValue<string>(), times, values, interpolation));
                if (times.Length > 0)
                    (start, end) = (Math.Min(start, times[0]), Math.Max(end, times[^1]));
                for (int k = 1; k < times.Length; k++)
                    if (times[k] - times[k - 1] > 1e-5f)
                        step = Math.Min(step, times[k] - times[k - 1]);
            }
            float rate = step == float.MaxValue ? 30 : Math.Clamp(MathF.Round(1 / step), 1, 240);
            if (start > end)
                start = end = 0;
            var poses = Poses(Math.Max(2, Math.Round((end - start) * rate) + 1), rest.Length);
            int frames = poses.Length;
            for (int f = 0; f < frames; f++)
                poses[f] = (Gta6SourcePose[])rest.Clone();
            foreach (var (node, kind, times, values, interpolation) in channels)
            {
                if (kind is not ("translation" or "rotation" or "scale"))
                    continue;
                int bone = position[node];
                bool cubic = interpolation == "CUBICSPLINE";
                for (int f = 0; f < frames; f++)
                {
                    float[] v = Sample(times, values, start + f / rate, cubic, kind == "rotation", interpolation == "STEP");
                    var pose = poses[f][bone];
                    poses[f][bone] = kind switch
                    {
                        "translation" => pose with { Translation = new Vector3(v[0], v[1], v[2]) },
                        "rotation" => pose with { Rotation = Quaternion.Normalize(new Quaternion(v[0], v[1], v[2], v[3])) },
                        _ => pose with { Scale = new Vector3(v[0], v[1], v[2]) },
                    };
                }
            }
            string name = animation["name"]?.GetValue<string>() is { Length: > 0 } n ? n : Path.GetFileNameWithoutExtension(path);
            sources.Add(new Gta6AnimationSource(animations.Count == 1 ? Path.GetFileNameWithoutExtension(path) : name, names, parents, rest, poses, rate, YUp: true));
        }
        return sources;
    }

    static Gta6SourcePose NodePose(JsonNode node)
    {
        if (node["matrix"]?.AsArray() is { Count: 16 } m)
        {
            var v = m.Select(x => x!.GetValue<float>()).ToArray();
            // glTF matrices are column-major with column vectors: as System.Numerics' row-vector matrix they read straight.
            var matrix = new Matrix4x4(v[0], v[1], v[2], v[3], v[4], v[5], v[6], v[7], v[8], v[9], v[10], v[11], v[12], v[13], v[14], v[15]);
            Matrix4x4.Decompose(matrix, out var scale, out var rotation, out var translation);
            return new Gta6SourcePose(rotation, translation, scale);
        }
        float[] Values(string key, float[] fallback) => node[key]?.AsArray().Select(x => x!.GetValue<float>()).ToArray() ?? fallback;
        var t = Values("translation", [0, 0, 0]);
        var r = Values("rotation", [0, 0, 0, 1]);
        var s = Values("scale", [1, 1, 1]);
        return new Gta6SourcePose(Quaternion.Normalize(new Quaternion(r[0], r[1], r[2], r[3])), new Vector3(t[0], t[1], t[2]), new Vector3(s[0], s[1], s[2]));
    }

    static float[] Sample(float[] times, float[][] values, float time, bool cubic, bool rotation, bool step)
    {
        float[] Value(int key) => cubic ? values[3 * key + 1] : values[key];
        if (times.Length == 0)
            throw new InvalidDataException("A glTF animation channel has no keys.");
        if (time <= times[0] || times.Length == 1)
            return Value(0);
        if (time >= times[^1])
            return Value(times.Length - 1);
        int k = Array.BinarySearch(times, time);
        if (k >= 0)
            return Value(k);
        k = ~k - 1;
        if (step)
            return Value(k);
        float t = (time - times[k]) / (times[k + 1] - times[k]);
        float[] a = Value(k), b = Value(k + 1);
        if (rotation)
        {
            var q = Quaternion.Slerp(new Quaternion(a[0], a[1], a[2], a[3]), new Quaternion(b[0], b[1], b[2], b[3]), t);
            return [q.X, q.Y, q.Z, q.W];
        }
        return a.Select((x, i) => x + (b[i] - x) * t).ToArray();
    }

    // BVH: HIERARCHY (ROOT / JOINT / End Site, OFFSET, CHANNELS in any order) then MOTION (Frames, Frame Time, one row per
    // frame). Rotation channels apply in their listed order (the first outermost), as BVH defines.
    public static Gta6AnimationSource ReadBvh(string path)
    {
        var tokens = new Queue<string>(File.ReadAllText(path).Split((char[])[' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
        string Next() => tokens.Count > 0 ? tokens.Dequeue() : throw new InvalidDataException("The BVH file ends early.");
        float Number() => float.Parse(Next(), NumberStyles.Float, CultureInfo.InvariantCulture);
        if (Next().ToUpperInvariant() != "HIERARCHY")
            throw new InvalidDataException("Expected a BVH file (HIERARCHY).");
        var names = new List<string>();
        var parents = new List<int>();
        var offsets = new List<Vector3>();
        var channels = new List<string[]>();
        var stack = new Stack<int>();
        while (true)
        {
            string token = Next();
            string upper = token.ToUpperInvariant();
            if (upper is "ROOT" or "JOINT")
            {
                names.Add(Next());
                parents.Add(stack.Count > 0 ? stack.Peek() : -1);
                offsets.Add(Vector3.Zero);
                channels.Add([]);
            }
            else if (upper == "END")
            {
                Next();
                names.Add($"{names[stack.Peek()]}_end");
                parents.Add(stack.Peek());
                offsets.Add(Vector3.Zero);
                channels.Add([]);
            }
            else if (upper == "{")
                stack.Push(names.Count - 1);
            else if (upper == "}")
            {
                stack.Pop();
                if (stack.Count == 0 && tokens.Count > 0 && tokens.Peek().ToUpperInvariant() == "MOTION")
                    break;
            }
            else if (upper == "OFFSET")
                offsets[^1] = new Vector3(Number(), Number(), Number());
            else if (upper == "CHANNELS")
            {
                int count = int.Parse(Next(), CultureInfo.InvariantCulture);
                channels[^1] = count <= tokens.Count ? [.. Enumerable.Range(0, count).Select(_ => Next().ToLowerInvariant())] : throw new InvalidDataException("The BVH file ends early.");
            }
            else if (upper == "MOTION")
                break;
        }
        if (Next().ToUpperInvariant() == "MOTION")
            Next();
        int frames = (int)Number();
        if (Next().ToLowerInvariant() != "frame")
            throw new InvalidDataException("Expected 'Frame Time:' in the BVH motion.");
        Next();
        float frameTime = Number();
        if ((long)frames * channels.Sum(axes => axes.Length) > tokens.Count)
            throw new InvalidDataException("The BVH file ends early.");
        var rest = offsets.Select(o => new Gta6SourcePose(Quaternion.Identity, o, Vector3.One)).ToArray();
        var poses = Poses(frames, names.Count);
        for (int f = 0; f < frames; f++)
        {
            poses[f] = new Gta6SourcePose[names.Count];
            for (int b = 0; b < names.Count; b++)
            {
                var translation = offsets[b];
                var rotation = Quaternion.Identity;
                foreach (string channel in channels[b])
                {
                    float value = Number();
                    switch (channel)
                    {
                        case "xposition": translation.X = value; break;
                        case "yposition": translation.Y = value; break;
                        case "zposition": translation.Z = value; break;
                        default:
                            var axis = channel[0] switch { 'x' => Vector3.UnitX, 'y' => Vector3.UnitY, _ => Vector3.UnitZ };
                            rotation *= Quaternion.CreateFromAxisAngle(axis, value * MathF.PI / 180);
                            break;
                    }
                }
                poses[f][b] = new Gta6SourcePose(Quaternion.Normalize(rotation), translation, Vector3.One);
            }
        }
        return new Gta6AnimationSource(Path.GetFileNameWithoutExtension(path), names.ToArray(), parents.ToArray(), rest, poses,
            frameTime > 0 ? 1 / frameTime : 30, YUp: true);
    }

    // Unreal PSA (ActorX): BONENAMES (64-byte name, parent, bind rotation and position), ANIMINFO (rate at +152, frames at
    // +164) and ANIMKEYS (position, rotation, time per bone per frame); centimetres, Unreal's left-handed Z-up axes made
    // right-handed by flipping Y. Ported from the GTA-6-Webshooters converter (psa.py), which reads Unreal's exports.
    public static Gta6AnimationSource ReadPsa(string path)
    {
        byte[] d = File.ReadAllBytes(path);
        var chunks = new Dictionary<string, (int At, int Size, int Count)>();
        for (int p = 0; p + 32 <= d.Length;)
        {
            string id = Encoding.ASCII.GetString(d, p, 20).Split('\0')[0];
            int size = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(p + 24)), count = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(p + 28));
            p += 32;
            // What isn't all there, or no chunk at all, is the end of them.
            if (size < 0 || count < 0 || (long)size * count > d.Length - p)
                break;
            chunks[id] = (p, size, count);
            p += size * count;
        }
        if (!chunks.TryGetValue("BONENAMES", out var bones) || !chunks.TryGetValue("ANIMINFO", out var info) || !chunks.TryGetValue("ANIMKEYS", out var keys) ||
            bones.Size < 104 || info is not { Size: >= 168, Count: > 0 } || keys.Size < 28)
            throw new InvalidDataException("Expected an Unreal PSA file (BONENAMES, ANIMINFO, ANIMKEYS).");
        float F(int at) => BinaryPrimitives.ReadSingleLittleEndian(d.AsSpan(at));
        var names = new string[bones.Count];
        var parents = new int[bones.Count];
        var rest = new Gta6SourcePose[bones.Count];
        for (int i = 0; i < bones.Count; i++)
        {
            int o = bones.At + i * bones.Size;
            names[i] = Encoding.ASCII.GetString(d, o, 64).Split('\0')[0];
            parents[i] = i == 0 ? -1 : BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(o + 72));
            rest[i] = new Gta6SourcePose(Quaternion.Normalize(new Quaternion(-F(o + 76), F(o + 80), -F(o + 84), F(o + 88))),
                new Vector3(F(o + 92), -F(o + 96), F(o + 100)) * 0.01f, Vector3.One);
        }
        float rate = F(info.At + 152);
        int frames = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(info.At + 164));
        int stride = keys.Size;
        if ((long)frames * bones.Count * stride > d.Length - keys.At)
            throw new InvalidDataException("The PSA file ends early.");
        var poses = Poses(frames, bones.Count);
        for (int f = 0; f < frames; f++)
        {
            poses[f] = new Gta6SourcePose[bones.Count];
            for (int b = 0; b < bones.Count; b++)
            {
                int o = keys.At + (f * bones.Count + b) * stride;
                poses[f][b] = new Gta6SourcePose(Quaternion.Normalize(new Quaternion(-F(o + 12), -F(o + 16), -F(o + 20), F(o + 24))),
                    new Vector3(F(o), F(o + 4), F(o + 8)) * 0.01f, Vector3.One);
            }
        }
        // Children must follow their parents for the world pass.
        for (int i = 0; i < parents.Length; i++)
            if (parents[i] >= i)
                throw new InvalidDataException("The PSA's bones are not ordered parents first.");
        return new Gta6AnimationSource(Path.GetFileNameWithoutExtension(path), names, parents, rest, poses, rate > 0 ? rate : 30, YUp: false);
    }

    /// <summary>
    /// The playable clips of a GTA V clip dictionary on a GTA V skeleton, sampled at 30 fps. A clip's parts that span the
    /// same clip time play together (the body at 30 fps, the fingers at 10 fps) and make one source; parts of different
    /// lengths make one source each. Tracks 0 and 1 drive a bone's translation and rotation by its tag, relative to its
    /// parent as the skeleton's rest pose is; the mover's travel is left out.
    /// </summary>
    public static IReadOnlyList<Gta6AnimationSource> ReadYcd(string path, Skeleton skeleton)
    {
        const float rate = 30;
        var ycd = YcdFile.Load(File.ReadAllBytes(path));
        var bones = skeleton.Bones;
        var byTag = new Dictionary<ushort, int>();
        for (int i = 0; i < bones.Count; i++)
            byTag.TryAdd(bones[i].Tag, i);
        var rest = bones.Select(bone => Matrix4x4.Decompose(bone.Local, out var scale, out var rotation, out var translation)
            ? new Gta6SourcePose(Quaternion.Normalize(rotation), translation, scale) : Gta6SourcePose.Identity).ToArray();
        string[] names = bones.Select(bone => bone.Name).ToArray();
        int[] parents = bones.Select(bone => bone.Parent).ToArray();
        var sources = new List<Gta6AnimationSource>();
        foreach (var clip in ycd.Clips.OrderBy(clip => clip.Name, StringComparer.OrdinalIgnoreCase))
        {
            var segments = clip.Parts.Select((_, index) => new YcdClipSegment(clip, index)).Where(segment => segment.IsPlayable).ToList();
            if (segments.Count == 0)
                continue;
            bool together = segments.All(segment => MathF.Abs(segment.Duration - segments[0].Duration) < 0.1f);
            foreach (var group in together ? [segments] : segments.Select(segment => new List<YcdClipSegment> { segment }))
            {
                var parts = group.Select(segment => (segment.Part, Motion: segment.Part.Animation.DecodeMotion())).ToList();
                var driven = parts.SelectMany(p => p.Motion.Tracks.Select((track, index) => (p.Part, p.Motion, Track: track, Index: index)))
                    .Where(t => t.Track.Track is 0 or 1 && byTag.ContainsKey(t.Track.BoneTag)).ToArray();
                if (driven.Length == 0)
                    continue;
                float duration = group.Max(segment => segment.Duration);
                int frames = Math.Max(2, (int)MathF.Round(duration * rate) + 1);
                var poses = new Gta6SourcePose[frames][];
                for (int f = 0; f < frames; f++)
                {
                    var pose = (Gta6SourcePose[])rest.Clone();
                    foreach (var (part, motion, track, index) in driven)
                    {
                        var value = motion.Sample(index, Math.Min(part.StartTime + f / rate * part.Rate, part.EndTime));
                        int bone = byTag[track.BoneTag];
                        pose[bone] = track.Track == 1
                            ? pose[bone] with { Rotation = Quaternion.Normalize(new Quaternion(value.X, value.Y, value.Z, value.W)) }
                            : pose[bone] with { Translation = new Vector3(value.X, value.Y, value.Z) };
                    }
                    poses[f] = pose;
                }
                string name = group.Count == 1 && segments.Count > 1 ? $"{clip.Name}_{group[0].PartIndex}" : clip.Name;
                sources.Add(new Gta6AnimationSource(name, names, parents, rest, poses, rate, YUp: false) { FacesForward = true });
            }
        }
        return sources.Count > 0 ? sources : throw new InvalidDataException(
            $"No clip of '{Path.GetFileName(path)}' drives a bone of the GTA V skeleton (is it a ped animation?).");
    }

    /// <summary>The stock GTA V peds whose skeleton human clips are made for (OpenSix's GTA V clip previewer uses them too).</summary>
    public const string GtavMalePed = YcdModelMatch.DefaultMalePed, GtavFemalePed = YcdModelMatch.DefaultFemalePed;

    /// <summary>
    /// A GTA V ped skeleton: from a .ydd / .yft / .ydr file, or from a GTA V game folder (the stock business ped in
    /// <c>x64*.rpf\models\cdimages\componentpeds_*.rpf</c>, read with the user's GTA V keys).
    /// </summary>
    public static Skeleton LoadGtavSkeleton(string source, bool female = false)
    {
        if (File.Exists(source))
            return SkeletonOf(File.ReadAllBytes(source), Path.GetFileName(source));
        if (!Directory.Exists(source))
            throw new FileNotFoundException($"Not a GTA V folder or model file: {source}", source);
        var keys = GtaVKeys.LoadFromDirectory(GtaVKeys.DefaultDirectory);
        string ped = female ? GtavFemalePed : GtavMalePed;
        foreach (string root in Directory.EnumerateFiles(source, "x64*.rpf").Order(StringComparer.OrdinalIgnoreCase))
            foreach (string archive in YcdModelMatch.PedArchiveNames(ped))
            {
                try
                {
                    using var path = Rpf7Path.Open(Path.Combine(root, "models", "cdimages", archive, ped + ".ydd"), keys);
                    if (path.Entry is Rpf7File file)
                        return SkeletonOf(path.Archive.Extract(file), ped + ".ydd");
                }
                catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException or InvalidDataException or KeyNotFoundException)
                {
                }
            }
        throw new FileNotFoundException($"{ped}.ydd was not found in the x64*.rpf archives of {source}. Give a ped .ydd / .yft with --gtav.");
    }

    static Skeleton SkeletonOf(byte[] resource, string name) =>
        Drawable.LoadAll(resource, name).Select(drawable => drawable.Skeleton).FirstOrDefault(skeleton => skeleton is { Bones.Count: > 0 })
        ?? throw new InvalidDataException($"{name} has no skeleton.");

    const string BlenderScript = """
        import bpy, os, sys
        src, dst = sys.argv[sys.argv.index('--') + 1:]
        bpy.ops.wm.read_factory_settings(use_empty=True)
        ext = os.path.splitext(src)[1].lower()
        if ext == '.fbx': bpy.ops.import_scene.fbx(filepath=src, automatic_bone_orientation=False, ignore_leaf_bones=False)
        elif ext == '.dae': bpy.ops.wm.collada_import(filepath=src)
        elif ext == '.abc': bpy.ops.wm.alembic_import(filepath=src)
        else: bpy.ops.wm.usd_import(filepath=src)
        for o in list(bpy.data.objects):
            if o.type not in ('ARMATURE', 'EMPTY'): bpy.data.objects.remove(o)
        actions = [a for a in bpy.data.actions]
        if not actions: sys.exit('no animation in ' + src)
        lo = min(a.frame_range[0] for a in actions); hi = max(a.frame_range[1] for a in actions)
        scn = bpy.context.scene; scn.frame_start, scn.frame_end = int(lo), int(hi)
        bpy.ops.export_scene.gltf(filepath=dst, export_format='GLB', export_animations=True, export_force_sampling=True,
                                  export_animation_mode='ACTIONS', export_skins=False, export_morph=False)
        print('OPENSIX-OK', len(actions))
        """;

    // Blender imports the file and exports it as GLB (armatures and empties only, every action an animation).
    static IReadOnlyList<Gta6AnimationSource> ReadThroughBlender(string path, string? blender)
    {
        string exe = OpenSix.Core.Tools.BlenderRunner.Resolve(blender) ?? throw new FileNotFoundException(
            $"Reading {Path.GetExtension(path)} needs Blender: install it, or give its blender.exe with --blender or BLENDER.");
        string work = Path.Combine(Path.GetTempPath(), "opensix-anim-" + Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(work);
        try
        {
            string script = Path.Combine(work, "convert.py"), glb = Path.Combine(work, Path.GetFileNameWithoutExtension(path) + ".glb");
            File.WriteAllText(script, BlenderScript);
            var start = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            foreach (string arg in new[] { "-b", "--factory-startup", "--python", script, "--", Path.GetFullPath(path), glb })
                start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(600_000))
            {
                process.Kill(true);
                throw new TimeoutException($"Blender did not finish converting {Path.GetFileName(path)} within 10 minutes.");
            }
            if (!File.Exists(glb) || !output.Result.Contains("OPENSIX-OK", StringComparison.Ordinal))
                throw new InvalidDataException($"Blender could not convert {Path.GetFileName(path)}: " +
                    string.Join(" ", (output.Result + error.Result).Split('\n').Where(l => l.Contains("rror") || l.Contains("no animation")).Take(4)));
            var sources = Whole(glb, ReadGltf);
            return sources.Count == 1 ? [sources[0] with { Name = Path.GetFileNameWithoutExtension(path) }] : sources;
        }
        finally
        {
            try { Directory.Delete(work, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
