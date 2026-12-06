using System.Numerics;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Animation;

/// <summary>
/// A skeleton posed from its bones' local transforms: each bone's change from the bind pose, for rigid parts to follow and
/// for <see cref="SkinnedGeometry"/> to blend vertices with. The previews pose one every frame, so it allocates nothing
/// after construction and notes which bones moved since the last pose.
/// </summary>
public sealed class SkeletonPose
{
    // Skinning blends rows of these per-bone matrices; two more follow the bones: the identity, for weights on bones the
    // skeleton lacks, and zero, for bones hidden from view.
    internal const int PositionRows = 4, NormalRows = 3;

    readonly int[] parents;
    readonly Matrix4x4[] inverseBind, posed, deltas;
    readonly (Vector3 Translation, Quaternion Rotation, Vector3 Scale)[] rest, local;
    readonly bool[] moved;

    public SkeletonPose(Skeleton skeleton)
    {
        int count = skeleton.Bones.Count;
        parents = new int[count];
        inverseBind = new Matrix4x4[count];
        posed = new Matrix4x4[count];
        deltas = new Matrix4x4[count];
        moved = new bool[count];
        rest = new (Vector3, Quaternion, Vector3)[count];
        local = new (Vector3, Quaternion, Vector3)[count];
        PositionMatrices = new Vector4[(count + 2) * PositionRows];
        NormalMatrices = new Vector4[(count + 2) * NormalRows];
        for (int i = 0; i < count; i++)
        {
            var bone = skeleton.Bones[i];
            parents[i] = bone.Parent;
            if (!Matrix4x4.Invert(bone.Global, out inverseBind[i]) ||
                !Matrix4x4.Decompose(bone.Local, out var scale, out var rotation, out var translation))
                throw new InvalidDataException($"The bind pose for bone '{bone.Name}' is invalid.");
            rest[i] = (translation, rotation, scale);
            // Not yet posed: the first pose moves every bone.
            deltas[i] = new Matrix4x4(float.NaN, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        }
        WriteRows(Identity, Matrix4x4.Identity, Matrix4x4.Identity);
    }

    public int BoneCount => parents.Length;

    /// <summary>The matrix index skinning uses for a weight on a bone the skeleton lacks: the vertex stays where it is.</summary>
    internal int Identity => parents.Length;

    /// <summary>The matrix index skinning uses for a weight on a hidden bone: that share of the vertex collapses.</summary>
    internal int Zero => parents.Length + 1;

    internal Vector4[] PositionMatrices { get; }
    internal Vector4[] NormalMatrices { get; }

    /// <summary>Each bone's change from its bind pose, in model space.</summary>
    public ReadOnlySpan<Matrix4x4> Deltas => deltas;

    /// <summary>Whether a bone's change from its bind pose differs from the pose before.</summary>
    public bool Moved(int bone) => moved[bone];

    /// <summary>The bones' local transforms, reset to the bind pose, for a clip sampler to overwrite before <see cref="Update"/>.</summary>
    public Span<(Vector3 Translation, Quaternion Rotation, Vector3 Scale)> BeginPose()
    {
        rest.CopyTo(local, 0);
        return local;
    }

    /// <summary>Poses the skeleton from the local transforms <see cref="BeginPose"/> handed out.</summary>
    public void Update()
    {
        for (int i = 0; i < posed.Length; i++)
        {
            var (translation, rotation, scale) = local[i];
            int parent = parents[i];
            var matrix = Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(translation);
            posed[i] = (uint)parent < (uint)i ? matrix * posed[parent] : matrix;
            var delta = inverseBind[i] * posed[i];
            moved[i] = delta != deltas[i];
            if (!moved[i])
                continue;
            deltas[i] = delta;
            // Normals follow the inverse transpose, which keeps them perpendicular to surfaces a bone scales unevenly.
            WriteRows(i, delta, Matrix4x4.Invert(delta, out var inverse) ? Matrix4x4.Transpose(inverse) : delta);
        }
    }

    void WriteRows(int index, Matrix4x4 position, Matrix4x4 normal)
    {
        int row = index * PositionRows;
        PositionMatrices[row] = new Vector4(position.M11, position.M12, position.M13, 0);
        PositionMatrices[row + 1] = new Vector4(position.M21, position.M22, position.M23, 0);
        PositionMatrices[row + 2] = new Vector4(position.M31, position.M32, position.M33, 0);
        PositionMatrices[row + 3] = new Vector4(position.M41, position.M42, position.M43, 0);
        row = index * NormalRows;
        NormalMatrices[row] = new Vector4(normal.M11, normal.M12, normal.M13, 0);
        NormalMatrices[row + 1] = new Vector4(normal.M21, normal.M22, normal.M23, 0);
        NormalMatrices[row + 2] = new Vector4(normal.M31, normal.M32, normal.M33, 0);
    }
}

/// <summary>
/// A geometry's vertices blended from up to four bones each (linear blend skinning). Its bone weights are read once, so
/// posing it is a few vector operations per vertex; <see cref="PoseAll"/> poses many at once across the processor's cores
/// and skips those whose bones did not move.
/// </summary>
public sealed class SkinnedGeometry
{
    // Vertices posed by one task: small enough to spread a ped across the cores, large enough to be worth a task.
    const int BlockSize = 4096;

    readonly Vector3[] bindPositions;
    readonly Vector3[]? bindNormals;
    // Four influences per vertex: the index of the matrix (a bone, identity or zero) and its share of the vertex.
    readonly int[] matrices;
    readonly float[] weights;
    readonly int[] bones;
    bool posed;

    /// <summary>
    /// Reads a geometry's bone weights for a skeleton of <paramref name="pose"/>'s size. A weight on a bone that
    /// <paramref name="visibility"/> hides contributes nothing, so that share of the vertex collapses towards the origin as
    /// <see cref="DrawableGeometry.ApplyBoneVisibility(Span{Vector3}, ReadOnlySpan{bool})"/> does in the bind pose.
    /// </summary>
    public SkinnedGeometry(DrawableGeometry geometry, Vector3[] positions, Vector3[]? normals, ReadOnlySpan<bool> visibility, SkeletonPose pose)
    {
        int count = geometry.VertexCount;
        if (positions.Length != count || normals != null && normals.Length != count)
            throw new ArgumentException("The positions and normals must belong to this geometry.");
        bindPositions = positions;
        bindNormals = normals;
        Positions = (Vector3[])positions.Clone();
        Normals = (Vector3[]?)normals?.Clone();
        matrices = new int[count * 4];
        weights = new float[count * 4];
        var palette = geometry.BonePalette.Span;
        int weightSlot = geometry.OffsetOf(1), boneSlot = geometry.OffsetOf(2);
        var used = new bool[pose.BoneCount];
        for (int vertex = 0; vertex < count; vertex++)
        {
            int at = vertex * geometry.Stride, first = vertex * 4;
            int sum = 0;
            for (int component = 0; component < 4; component++)
                sum += geometry.Vertices[at + weightSlot + component];
            for (int component = 0; component < 4; component++)
            {
                int weight = geometry.Vertices[at + weightSlot + component];
                int matrix = pose.Zero;
                if (weight != 0)
                {
                    int slot = geometry.Vertices[at + boneSlot + component];
                    int bone = palette.IsEmpty ? slot : slot < palette.Length ? palette[slot] : -1;
                    if ((uint)bone >= (uint)pose.BoneCount)
                        matrix = pose.Identity;
                    else if ((uint)bone >= (uint)visibility.Length || visibility[bone])
                    {
                        matrix = bone;
                        used[bone] = true;
                    }
                }
                matrices[first + component] = matrix;
                weights[first + component] = sum == 0 ? 0 : (float)weight / sum;
            }
            // A vertex without weights stays in its bind pose.
            if (sum == 0)
                (matrices[first], weights[first]) = (pose.Identity, 1);
        }
        bones = [.. Enumerable.Range(0, used.Length).Where(bone => used[bone])];
    }

    /// <summary>
    /// The bone a skinned geometry moves with as a whole, when every vertex is weighted entirely to that one shown bone of a
    /// skeleton of <paramref name="boneCount"/> bones; null otherwise. Such a geometry (hair cards and brows on the head)
    /// poses exactly as a rigid part of that bone, without blending its vertices.
    /// </summary>
    public static int? RigidBone(DrawableGeometry geometry, ReadOnlySpan<bool> visibility, int boneCount)
    {
        if (!geometry.HasPackedBoneWeights || geometry.VertexCount == 0)
            return null;
        var palette = geometry.BonePalette.Span;
        int weightSlot = geometry.OffsetOf(1), boneSlot = geometry.OffsetOf(2);
        int found = -1;
        for (int vertex = 0; vertex < geometry.VertexCount; vertex++)
        {
            int at = vertex * geometry.Stride, bone = -1, weights = 0;
            for (int component = 0; component < 4; component++)
            {
                if (geometry.Vertices[at + weightSlot + component] == 0)
                    continue;
                int slot = geometry.Vertices[at + boneSlot + component];
                bone = palette.IsEmpty ? slot : slot < palette.Length ? palette[slot] : -1;
                weights++;
            }
            if (weights != 1 || (uint)bone >= (uint)boneCount || found >= 0 && bone != found)
                return null;
            found = bone;
        }
        return (uint)found < (uint)visibility.Length && !visibility[found] ? null : found;
    }

    public int VertexCount => bindPositions.Length;

    /// <summary>The posed positions; the bind pose's until first posed.</summary>
    public Vector3[] Positions { get; }

    /// <summary>The posed normals, or null when the geometry has none.</summary>
    public Vector3[]? Normals { get; }

    /// <summary>Whether the last <see cref="PoseAll"/> changed <see cref="Positions"/> and <see cref="Normals"/>.</summary>
    public bool Changed { get; private set; }

    /// <summary>Whether <see cref="PoseAll"/> would pose the geometry: it was never posed, or one of its bones moved.</summary>
    public bool NeedsPose(SkeletonPose pose)
    {
        if (!posed)
            return true;
        foreach (int bone in bones)
            if (pose.Moved(bone))
                return true;
        return false;
    }

    /// <summary>
    /// Poses every geometry whose bones moved since it was last posed (or that was never posed), spreading large ones across
    /// the processor's cores, and sets <see cref="Changed"/> on each. <paramref name="posedBlock"/>, when given, is called
    /// with the geometry's index and the vertex range as each block is done, on the thread that posed it.
    /// </summary>
    public static void PoseAll(IReadOnlyList<SkinnedGeometry> geometries, SkeletonPose pose, Action<int, int, int>? posedBlock = null)
    {
        var blocks = new List<(int Geometry, int Start, int End)>();
        int vertices = 0;
        for (int index = 0; index < geometries.Count; index++)
        {
            var geometry = geometries[index];
            geometry.Changed = geometry.NeedsPose(pose);
            if (!geometry.Changed)
                continue;
            geometry.posed = true;
            for (int start = 0; start < geometry.VertexCount; start += BlockSize)
                blocks.Add((index, start, Math.Min(geometry.VertexCount, start + BlockSize)));
            vertices += geometry.VertexCount;
        }
        if (vertices <= BlockSize * 2)
        {
            foreach (var block in blocks)
                PoseBlock(block);
            return;
        }
        Parallel.For(0, blocks.Count, index => PoseBlock(blocks[index]));

        void PoseBlock((int Geometry, int Start, int End) block)
        {
            geometries[block.Geometry].Pose(pose, block.Start, block.End);
            posedBlock?.Invoke(block.Geometry, block.Start, block.End);
        }
    }

    void Pose(SkeletonPose pose, int start, int end)
    {
        var rows = pose.PositionMatrices;
        var normalRows = pose.NormalMatrices;
        for (int vertex = start; vertex < end; vertex++)
        {
            int first = vertex * 4;
            int a = matrices[first], b = matrices[first + 1], c = matrices[first + 2], d = matrices[first + 3];
            float wa = weights[first], wb = weights[first + 1], wc = weights[first + 2], wd = weights[first + 3];

            // The weighted sum of the bones' matrices, applied once: the same as weighting each bone's transform of the vertex.
            int ra = a * SkeletonPose.PositionRows, rb = b * SkeletonPose.PositionRows, rc = c * SkeletonPose.PositionRows, rd = d * SkeletonPose.PositionRows;
            var x = rows[ra] * wa + rows[rb] * wb + rows[rc] * wc + rows[rd] * wd;
            var y = rows[ra + 1] * wa + rows[rb + 1] * wb + rows[rc + 1] * wc + rows[rd + 1] * wd;
            var z = rows[ra + 2] * wa + rows[rb + 2] * wb + rows[rc + 2] * wc + rows[rd + 2] * wd;
            var w = rows[ra + 3] * wa + rows[rb + 3] * wb + rows[rc + 3] * wc + rows[rd + 3] * wd;
            var position = bindPositions[vertex];
            var posed = x * position.X + y * position.Y + z * position.Z + w;
            Positions[vertex] = new Vector3(posed.X, posed.Y, posed.Z);

            if (bindNormals == null)
                continue;
            ra = a * SkeletonPose.NormalRows;
            rb = b * SkeletonPose.NormalRows;
            rc = c * SkeletonPose.NormalRows;
            rd = d * SkeletonPose.NormalRows;
            x = normalRows[ra] * wa + normalRows[rb] * wb + normalRows[rc] * wc + normalRows[rd] * wd;
            y = normalRows[ra + 1] * wa + normalRows[rb + 1] * wb + normalRows[rc + 1] * wc + normalRows[rd + 1] * wd;
            z = normalRows[ra + 2] * wa + normalRows[rb + 2] * wb + normalRows[rc + 2] * wc + normalRows[rd + 2] * wd;
            var normal = bindNormals[vertex];
            var direction = x * normal.X + y * normal.Y + z * normal.Z;
            var turned = new Vector3(direction.X, direction.Y, direction.Z);
            Normals![vertex] = turned.LengthSquared() > 0 ? Vector3.Normalize(turned) : normal;
        }
    }
}
