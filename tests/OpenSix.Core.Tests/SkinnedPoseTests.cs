using System.Diagnostics;
using System.Numerics;
using OpenSix.Core.Animation;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gtav;
using Xunit.Abstractions;

namespace OpenSix.Core.Tests;

/// <summary>
/// The previews' skinning: blended bone matrices pose vertices as weighting each bone's transform of them did, bones that
/// did not move leave their geometry alone, and (with OPENSIX_PERF=1) how long posing GTA VI's peds and creatures takes.
/// </summary>
public sealed class SkinnedPoseTests(ITestOutputHelper output)
{
    static string Gta6Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    sealed class PerfFactAttribute : FactAttribute
    {
        public PerfFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("OPENSIX_PERF") != "1")
                Skip = "Timings run with OPENSIX_PERF=1.";
            else if (!File.Exists(Path.Combine(Gta6Folder, "packs.rpf")) || !File.Exists(Path.Combine(Gta6Folder, "anim.rpf")) ||
                !File.Exists(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName)))
                Skip = "The GTA VI Xbox Series files are not available.";
        }
    }

    // A chain of bones, and vertices weighted across them: to one bone, to several, to a bone the skeleton lacks, to a
    // hidden bone, and to none.
    [Fact]
    public void BlendsVerticesAsEachBoneWouldMoveThem()
    {
        var skeleton = new Skeleton();
        var random = new Random(7);
        for (int i = 0; i < 6; i++)
        {
            var bind = Matrix4x4.CreateFromYawPitchRoll(0.3f * i, 0.1f, -0.2f) * Matrix4x4.CreateTranslation(0.2f, 0.5f * i, 0.1f);
            var bone = new Bone($"bone{i}", (ushort)i, i - 1, bind);
            bone.Global = i == 0 ? bind : bind * skeleton.Bones[i - 1].Global;
            skeleton.Bones.Add(bone);
        }
        (byte[] Weights, byte[] Slots)[] vertices =
        [
            ([255, 0, 0, 0], [0, 0, 0, 0]),
            ([100, 80, 50, 25], [1, 2, 3, 4]),
            ([128, 127, 0, 0], [5, 6, 0, 0]),   // slot 6 is past the palette: that half stays put
            ([200, 55, 0, 0], [2, 5, 0, 0]),    // bone 5 is hidden: its share collapses
            ([0, 0, 0, 0], [0, 0, 0, 0]),       // no weights: the vertex stays put
            ([60, 60, 60, 75], [5, 4, 1, 0]),
        ];
        var geometry = Geometry(vertices, random, out var positions, out var normals);
        geometry.BonePalette = new ushort[] { 0, 1, 2, 3, 4, 5 };
        bool[] visibility = [true, true, true, true, true, false];

        var pose = new SkeletonPose(skeleton);
        var skin = new SkinnedGeometry(geometry, positions, normals, visibility, pose);
        var local = pose.BeginPose();
        for (int i = 0; i < local.Length; i++)
        {
            local[i].Rotation = Quaternion.Normalize(local[i].Rotation * Quaternion.CreateFromYawPitchRoll(0.4f, -0.3f * i, 0.2f));
            local[i].Translation += new Vector3(0.05f * i, -0.1f, 0.02f);
            local[i].Scale = new Vector3(1 + 0.1f * i, 1, 1 - 0.05f * i);
        }
        var posedLocal = local.ToArray();
        pose.Update();
        SkinnedGeometry.PoseAll([skin], pose);
        Assert.True(skin.Changed);

        var (expectedPositions, expectedNormals) = Reference(skeleton, posedLocal, geometry, positions, normals, visibility);
        for (int i = 0; i < positions.Length; i++)
        {
            Assert.True(Vector3.Distance(expectedPositions[i], skin.Positions[i]) < 1e-4f, $"vertex {i}: {skin.Positions[i]}, not {expectedPositions[i]}");
            Assert.True(Vector3.Distance(expectedNormals[i], skin.Normals![i]) < 1e-4f, $"normal {i}: {skin.Normals[i]}, not {expectedNormals[i]}");
        }
        Assert.Equal(positions[4], skin.Positions[4]);

        // Posed the same again, the geometry is left alone; moving one of its bones poses it again.
        posedLocal.CopyTo(pose.BeginPose());
        pose.Update();
        SkinnedGeometry.PoseAll([skin], pose);
        Assert.False(skin.Changed);
        local = pose.BeginPose();
        posedLocal.CopyTo(local);
        local[5].Translation += Vector3.UnitX;
        pose.Update();
        SkinnedGeometry.PoseAll([skin], pose);
        Assert.False(skin.Changed); // bone 5 is hidden: no vertex follows it
        local = pose.BeginPose();
        posedLocal.CopyTo(local);
        local[4].Translation += Vector3.UnitX;
        pose.Update();
        SkinnedGeometry.PoseAll([skin], pose);
        Assert.True(skin.Changed);
    }

    // Geometry weighted entirely to one shown bone moves with it as a whole; any other weighting bends.
    [Fact]
    public void FindsGeometryThatMovesWithOneBone()
    {
        var random = new Random(3);
        var palette = new ushort[] { 4, 2, 7 };
        DrawableGeometry Weighted(params (byte[] Weights, byte[] Slots)[] vertices)
        {
            var geometry = Geometry(vertices, random, out _, out _);
            geometry.BonePalette = palette;
            return geometry;
        }
        var head = Weighted(([255, 0, 0, 0], [1, 0, 0, 0]), ([0, 255, 0, 0], [0, 1, 0, 0]), ([0, 0, 0, 255], [0, 0, 0, 1]));
        Assert.Equal(2, SkinnedGeometry.RigidBone(head, [], 8));
        Assert.Null(SkinnedGeometry.RigidBone(head, [true, true, false], 8));
        Assert.Equal(2, SkinnedGeometry.RigidBone(head, [true, true, true], 8));
        Assert.Null(SkinnedGeometry.RigidBone(head, [], 2));
        Assert.Null(SkinnedGeometry.RigidBone(Weighted(([255, 0, 0, 0], [1, 0, 0, 0]), ([255, 0, 0, 0], [2, 0, 0, 0])), [], 8));
        Assert.Null(SkinnedGeometry.RigidBone(Weighted(([200, 55, 0, 0], [1, 1, 0, 0])), [], 8));
        Assert.Null(SkinnedGeometry.RigidBone(Weighted(([255, 0, 0, 0], [1, 0, 0, 0]), ([0, 0, 0, 0], [1, 0, 0, 0])), [], 8));
    }

    // The previews' per-frame work on GTA VI's biggest skinned models: sampling the clip and posing the skeleton, then
    // blending every vertex, against the per-bone skinning the previews used before, which also checks the two agree.
    [PerfFact]
    [Trait("Category", "Perf")]
    public void TimesPosingPedsAndCreatures()
    {
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
        var getups = LoadClips(keys, "anim/ingame/gameplay/clip_ai_getup", "gameplay@ai_getup@cop_m@exit@longarm@base@standing@idle@from_knees_left");
        foreach (string name in (string[])["jason", "lucia", "coyote"])
        {
            var watch = Stopwatch.StartNew();
            var ped = name == "coyote"
                ? Gta6PedAssembly.Load(Gta6Folder, keys, "crm_coyote_m_00", ["crm_coyote_m_00_body_00", "crm_coyote_m_00_eye_00",
                    "crm_coyote_m_00_fur_body_medium_00", "crm_coyote_m_00_fur_head_medium_00", "crm_coyote_m_00_head_00", "crm_coyote_m_00_teeth_00"])
                : Gta6PedAssembly.LoadDefault(Gta6Folder, keys, female: name == "lucia");
            double assembly = watch.Elapsed.TotalMilliseconds;
            var skeleton = ped.ViewSkeleton;
            var geometries = ped.Drawables.SelectMany(drawable => drawable.Lods[0])
                .Where(geometry => geometry.LayoutMatchesStride() && geometry.RigidBoneIndex == null && geometry.HasPackedBoneWeights).ToArray();
            watch.Restart();
            var bind = geometries.Select(geometry => (Positions: geometry.Positions(), Normals: geometry.Normals())).ToArray();
            double decode = watch.Elapsed.TotalMilliseconds;
            var pose = new SkeletonPose(skeleton);
            watch.Restart();
            var skins = geometries.Select((geometry, i) => new SkinnedGeometry(geometry, bind[i].Positions, bind[i].Normals, [], pose)).ToArray();
            double setup = watch.Elapsed.TotalMilliseconds;
            int vertexCount = skins.Sum(skin => skin.VertexCount);
            // The previews draw geometry weighted wholly to one bone as a rigid part of it instead.
            int rigid = geometries.Where(geometry => SkinnedGeometry.RigidBone(geometry, [], skeleton.Bones.Count) != null).Sum(geometry => geometry.VertexCount);

            // Creatures sway every bone; people play a getup clip.
            Gta6ClipMotion? motion = null;
            IReadOnlyList<Gta6BoneTrack> tracks = [];
            float duration = 2;
            if (name != "coyote")
            {
                var fit = Gta6ClipMatch.BestClip(getups.Clips, skeleton)!.Value;
                motion = fit.Clip.DecodeMotion();
                tracks = Gta6ClipMatch.Bind(motion, skeleton);
                duration = fit.Clip.Duration;
            }
            void Sample(float time, Span<(Vector3 Translation, Quaternion Rotation, Vector3 Scale)> local)
            {
                if (motion != null)
                    Gta6ClipMatch.Sample(motion, tracks, time, local);
                else
                    for (int i = 1; i < local.Length; i++)
                        local[i].Rotation = Quaternion.Normalize(local[i].Rotation * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.08f * MathF.Sin(time * 3 + i)));
            }

            const int Frames = 120;
            double sampling = 0, blending = 0, reference = 0, error = 0;
            long allocated = 0;
            for (int frame = -10; frame < Frames; frame++)
            {
                float time = duration * ((frame + 10) % Frames) / Frames;
                long before = GC.GetAllocatedBytesForCurrentThread();
                watch.Restart();
                Sample(time, pose.BeginPose());
                pose.Update();
                double sampled = watch.Elapsed.TotalMilliseconds;
                SkinnedGeometry.PoseAll(skins, pose);
                double blended = watch.Elapsed.TotalMilliseconds - sampled;
                long bytes = GC.GetAllocatedBytesForCurrentThread() - before;

                var local = skeleton.Bones.Select(bone =>
                {
                    Matrix4x4.Decompose(bone.Local, out var scale, out var rotation, out var translation);
                    return (translation, rotation, scale);
                }).ToArray();
                Sample(time, local);
                watch.Restart();
                var expected = geometries.Select((geometry, i) => Reference(skeleton, local, geometry, bind[i].Positions, bind[i].Normals, [])).ToArray();
                double perBone = watch.Elapsed.TotalMilliseconds;
                if (frame < 0)
                    continue;
                (sampling, blending, reference, allocated) = (sampling + sampled, blending + blended, reference + perBone, allocated + bytes);
                for (int g = 0; g < skins.Length; g++)
                    for (int v = 0; v < skins[g].VertexCount; v += 17)
                        error = Math.Max(error, Vector3.Distance(expected[g].Positions[v], skins[g].Positions[v]));
            }
            output.WriteLine($"{name}: {vertexCount:N0} skinned vertices in {skins.Length} geometries ({rigid:N0} on one bone); assembly {assembly:F0} ms, decode {decode:F1} ms, " +
                $"skin setup {setup:F1} ms; per frame: sample + skeleton {sampling / Frames:F2} ms, blend {blending / Frames:F2} ms " +
                $"({allocated / Frames / 1024.0:F1} KB) vs per-bone skinning {reference / Frames:F2} ms; largest difference {error:E1}");
            Assert.True(error < 1e-3, $"{name}: posed {error} away from per-bone skinning");
        }
    }

    static DrawableGeometry Geometry((byte[] Weights, byte[] Slots)[] vertices, Random random, out Vector3[] positions, out Vector3[] normals)
    {
        // Float3 position, packed weights and indices, float3 normal.
        const int Stride = 32;
        var data = new byte[vertices.Length * Stride];
        positions = new Vector3[vertices.Length];
        normals = new Vector3[vertices.Length];
        for (int i = 0; i < vertices.Length; i++)
        {
            positions[i] = new Vector3(random.NextSingle() * 2 - 1, random.NextSingle() * 3, random.NextSingle());
            normals[i] = Vector3.Normalize(new Vector3(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f));
            var at = data.AsSpan(i * Stride);
            Write(at, positions[i]);
            vertices[i].Weights.CopyTo(at[12..]);
            vertices[i].Slots.CopyTo(at[16..]);
            Write(at[20..], normals[i]);
        }
        return new DrawableGeometry
        {
            ShaderIndex = 0, VertexCount = vertices.Length, Stride = Stride, ComponentFlags = 0xF,
            ComponentTypes = 6 | 8 << 4 | 9 << 8 | 6 << 12, Vertices = data, Indices = [],
        };

        static void Write(Span<byte> at, Vector3 value)
        {
            BitConverter.TryWriteBytes(at, value.X);
            BitConverter.TryWriteBytes(at[4..], value.Y);
            BitConverter.TryWriteBytes(at[8..], value.Z);
        }
    }

    // The previews' skinning before blending matrices: each weight's bone transforms the vertex, and the results are averaged.
    static (Vector3[] Positions, Vector3[] Normals) Reference(Skeleton skeleton, (Vector3 Translation, Quaternion Rotation, Vector3 Scale)[] local,
        DrawableGeometry geometry, Vector3[] positions, Vector3[]? normals, bool[] visibility)
    {
        int count = skeleton.Bones.Count;
        var posed = new Matrix4x4[count];
        var deltas = new Matrix4x4[count];
        var normalDeltas = new Matrix4x4[count];
        for (int i = 0; i < count; i++)
        {
            var (translation, rotation, scale) = local[i];
            int parent = skeleton.Bones[i].Parent;
            var matrix = Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(translation);
            posed[i] = (uint)parent < (uint)i ? matrix * posed[parent] : matrix;
            Matrix4x4.Invert(skeleton.Bones[i].Global, out var inverseBind);
            deltas[i] = inverseBind * posed[i];
            normalDeltas[i] = Matrix4x4.Invert(deltas[i], out var inverse) ? Matrix4x4.Transpose(inverse) : deltas[i];
        }
        var palette = geometry.BonePalette.Span;
        int weightSlot = geometry.OffsetOf(1), boneSlot = geometry.OffsetOf(2);
        var points = new Vector3[geometry.VertexCount];
        var directions = new Vector3[geometry.VertexCount];
        for (int i = 0; i < geometry.VertexCount; i++)
        {
            int vertex = i * geometry.Stride;
            var position = positions[i];
            var normal = normals?[i] ?? Vector3.Zero;
            Vector3 posedPosition = Vector3.Zero, posedNormal = Vector3.Zero;
            int total = 0;
            for (int component = 0; component < 4; component++)
            {
                int weight = geometry.Vertices[vertex + weightSlot + component];
                if (weight == 0)
                    continue;
                total += weight;
                int slot = geometry.Vertices[vertex + boneSlot + component];
                int bone = palette.IsEmpty ? slot : slot < palette.Length ? palette[slot] : -1;
                if ((uint)bone >= (uint)deltas.Length)
                {
                    posedPosition += position * weight;
                    posedNormal += normal * weight;
                }
                else if ((uint)bone >= (uint)visibility.Length || visibility[bone])
                {
                    posedPosition += Vector3.Transform(position, deltas[bone]) * weight;
                    posedNormal += Vector3.TransformNormal(normal, normalDeltas[bone]) * weight;
                }
            }
            points[i] = total == 0 ? position : posedPosition / total;
            directions[i] = posedNormal.LengthSquared() > 0 ? Vector3.Normalize(posedNormal) : normal;
        }
        return (points, directions);
    }

    static Gta6ClipDictionary LoadClips(Rpf9Keys keys, string nestedArchive, string name)
    {
        using var top = Rpf9Archive.Open(Path.Combine(Gta6Folder, "anim.rpf"), keys);
        using var nested = top.OpenNested(Find(top, nestedArchive));
        var entry = Find(nested, name, Gta6ClipDictionary.ResourceKind);
        return Gta6ClipDictionary.Load(nested.Extract(entry), entry.ResourceFlags!.Value);
    }

    static Rpf9Entry Find(Rpf9Archive archive, string path, uint? kind = null) =>
        archive.Entries.Where(entry => entry.NameHash == Rpf9Names.Hash(path) && (kind == null || entry.IsResource && entry.Flags == kind))
            .OrderByDescending(entry => entry.IsArchive || entry.IsResource).First();
}
