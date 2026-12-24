using System.Numerics;
using OpenSix.Core.Animation;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Imaging;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>Where a pose picture looks at the ped from.</summary>
public enum Gta6PoseView { Front, Back, Left, Right, Top, Quarter }

/// <summary>Which frames a pose picture shows (its columns), from where (its rows), and each picture's size in pixels.</summary>
public sealed record Gta6PosePictureOptions(int[] Frames, Gta6PoseView[] Views, int Size = 400);

/// <summary>
/// Draws an animation project's poses without a window, for who can't see one: the ped shaded grey, its skeleton over it
/// (the ped's left side blue, its right side red, the middle yellow) and a line for the ground it stands on. All pictures
/// of a sheet have the same scale and place, so that travel shows.
/// </summary>
public static class Gta6PosePicture
{
    const int Gap = 4, MostPictures = 64;
    const float Margin = 0.22f;

    public static byte[] Draw(Gta6Ped ped, Gta6AnimationProject project, Gta6PosePictureOptions options)
    {
        if (options.Frames.Length == 0 || options.Views.Length == 0 || options.Frames.Length * options.Views.Length > MostPictures)
            throw new ArgumentException($"A sheet has 1 to {MostPictures} pictures: the frames times the views.");
        if (options.Size is < 64 or > 1200)
            throw new ArgumentException("A picture is 64 to 1200 pixels in size.");
        if (options.Frames.FirstOrDefault(frame => frame < 0 || frame > project.LastFrame, -1) is >= 0 and var beyond)
            throw new ArgumentException($"Frame {beyond} is not in the animation, which has frames 0 to {project.LastFrame}.");
        var skeleton = Gta6TargetSkeleton.From(ped.ViewSkeleton);
        var body = new PosedBody(ped);
        var bones = options.Frames.Select(frame => project.Place(skeleton, frame).Position).ToArray();
        float ground = body.Ground;
        var shown = Enumerable.Range(0, skeleton.Bones.Length).Where(bone => Gta6AnimationProject.IsPosable(skeleton.Bones[bone])).ToArray();
        var points = bones.SelectMany(place => shown.Select(bone => place[bone])).ToArray();
        var low = points.Aggregate(Vector3.Min) with { Z = Math.Min(ground, points.Min(point => point.Z)) };
        var high = points.Aggregate(Vector3.Max);

        int cell = options.Size + Gap, width = options.Frames.Length * cell - Gap, height = options.Views.Length * cell - Gap;
        var sheet = new byte[width * height * 4];
        Array.Fill(sheet, (byte)255);
        for (int column = 0; column < options.Frames.Length; column++)
        {
            body.Pose(project, options.Frames[column]);
            for (int row = 0; row < options.Views.Length; row++)
            {
                var canvas = new Canvas(options.Size, options.Views[row], low, high);
                canvas.Ground(ground, low, high);
                foreach (var (positions, triangles) in body.Meshes)
                    canvas.Mesh(positions, triangles);
                foreach (int bone in shown)
                    if (skeleton.Parents[bone] is >= 0 and var parent && Gta6AnimationProject.IsPosable(skeleton.Bones[parent]))
                        canvas.Line(bones[column][parent], bones[column][bone], Side(skeleton.Bones[bone]));
                canvas.CopyTo(sheet, width, column * cell, row * cell);
            }
        }
        return PngCodec.Write(sheet, width, height);
    }

    static uint Side(string bone) => bone.StartsWith("SKEL_L_", StringComparison.Ordinal) ? 0x3C78FFu : bone.StartsWith("SKEL_R_", StringComparison.Ordinal) ? 0xE63C3Cu : 0xE6AA00u;

    // The ped's most detailed meshes, posed as the previews pose them.
    sealed class PosedBody
    {
        readonly SkeletonPose pose;
        readonly string[] names;
        readonly List<SkinnedGeometry> skinned = [];
        readonly List<(Vector3[] Bind, Vector3[] Posed, int Bone)> rigid = [];

        public List<(Vector3[] Positions, ushort[] Triangles)> Meshes { get; } = [];

        /// <summary>The height the ped stands on.</summary>
        public float Ground { get; }

        public PosedBody(Gta6Ped ped)
        {
            pose = new SkeletonPose(ped.ViewSkeleton);
            names = [.. ped.ViewSkeleton.Bones.Select(bone => bone.Name)];
            foreach (var geometry in ped.Drawables.SelectMany(drawable => drawable.Lods[0]).Where(geometry => geometry.LayoutMatchesStride()))
            {
                var bind = geometry.Positions();
                if (geometry.RigidBoneIndex == null && geometry.HasPackedBoneWeights)
                {
                    var skin = new SkinnedGeometry(geometry, bind, null, [], pose);
                    skinned.Add(skin);
                    Meshes.Add((skin.Positions, geometry.Indices));
                    continue;
                }
                var posed = (Vector3[])bind.Clone();
                if (geometry.RigidBoneIndex is { } bone && bone < names.Length)
                    rigid.Add((bind, posed, bone));
                Meshes.Add((posed, geometry.Indices));
            }
            Ground = Meshes.SelectMany(mesh => mesh.Positions).Select(position => position.Z).DefaultIfEmpty(0).Min();
        }

        public void Pose(Gta6AnimationProject project, int frame)
        {
            project.Pose(names, frame, pose.BeginPose());
            pose.Update();
            SkinnedGeometry.PoseAll(skinned, pose);
            foreach (var (bind, posed, bone) in rigid)
                for (int i = 0; i < bind.Length; i++)
                    posed[i] = Vector3.Transform(bind[i], pose.Deltas[bone]);
        }
    }

    // One picture: a view straight onto the ped, without perspective.
    sealed class Canvas
    {
        const uint Background = 0xEEF1F4, GroundColour = 0x9AA4AE;
        readonly int size;
        readonly Vector3 right, up, forward;
        readonly Vector2 middle;
        readonly float scale;
        readonly uint[] pixels;
        readonly float[] depths;

        public Canvas(int size, Gta6PoseView view, Vector3 low, Vector3 high)
        {
            this.size = size;
            // The ped faces -Y and its left is +X: from the front, its left is on the picture's right.
            (right, up, forward) = view switch
            {
                Gta6PoseView.Front => (Vector3.UnitX, Vector3.UnitZ, Vector3.UnitY),
                Gta6PoseView.Back => (-Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitY),
                Gta6PoseView.Left => (Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitX),
                Gta6PoseView.Right => (-Vector3.UnitY, Vector3.UnitZ, Vector3.UnitX),
                Gta6PoseView.Top => (Vector3.UnitX, Vector3.UnitY, -Vector3.UnitZ),
                _ => Quarter(),
            };
            var corners = Enumerable.Range(0, 8).Select(i => Flat(new Vector3((i & 1) == 0 ? low.X : high.X, (i & 2) == 0 ? low.Y : high.Y, (i & 4) == 0 ? low.Z : high.Z))).ToArray();
            var from = corners.Aggregate(Vector2.Min);
            var to = corners.Aggregate(Vector2.Max);
            middle = (from + to) / 2;
            scale = size / (Math.Max(to.X - from.X, to.Y - from.Y) + 2 * Margin);
            pixels = new uint[size * size];
            depths = new float[size * size];
            Array.Fill(pixels, Background);
            Array.Fill(depths, float.MaxValue);
        }

        static (Vector3 Right, Vector3 Up, Vector3 Forward) Quarter()
        {
            var forward = Vector3.Normalize(new Vector3(-1, 1.3f, -0.55f));
            var right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitZ));
            return (right, Vector3.Cross(right, forward), forward);
        }

        Vector2 Flat(Vector3 point) => new(Vector3.Dot(point, right), Vector3.Dot(point, up));

        // Pixels across and down, and the distance.
        Vector3 Project(Vector3 point)
        {
            var flat = (Flat(point) - middle) * scale;
            return new Vector3(size / 2f + flat.X, size / 2f - flat.Y, Vector3.Dot(point, forward));
        }

        public void Mesh(Vector3[] positions, ushort[] triangles)
        {
            var light = Vector3.Normalize(-forward + 0.5f * up - 0.35f * right);
            var projected = Array.ConvertAll(positions, Project);
            for (int i = 0; i + 2 < triangles.Length; i += 3)
            {
                int a = triangles[i], b = triangles[i + 1], c = triangles[i + 2];
                if (a >= positions.Length || b >= positions.Length || c >= positions.Length)
                    continue;
                var normal = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
                float length = normal.Length();
                if (length > 0)
                    Triangle(projected[a], projected[b], projected[c], 70 + (uint)(135 * MathF.Abs(Vector3.Dot(normal, light)) / length));
            }
        }

        void Triangle(Vector3 a, Vector3 b, Vector3 c, uint grey)
        {
            float area = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
            if (area == 0 || !float.IsFinite(area))
                return;
            int left = Math.Max(0, (int)MathF.Floor(Math.Min(a.X, Math.Min(b.X, c.X)))), top = Math.Max(0, (int)MathF.Floor(Math.Min(a.Y, Math.Min(b.Y, c.Y))));
            int last = Math.Min(size - 1, (int)MathF.Ceiling(Math.Max(a.X, Math.Max(b.X, c.X)))), bottom = Math.Min(size - 1, (int)MathF.Ceiling(Math.Max(a.Y, Math.Max(b.Y, c.Y))));
            for (int y = top; y <= bottom; y++)
                for (int x = left; x <= last; x++)
                {
                    float px = x + 0.5f, py = y + 0.5f;
                    float u = ((b.X - px) * (c.Y - py) - (c.X - px) * (b.Y - py)) / area, v = ((c.X - px) * (a.Y - py) - (a.X - px) * (c.Y - py)) / area, w = 1 - u - v;
                    if (u < 0 || v < 0 || w < 0)
                        continue;
                    float depth = u * a.Z + v * b.Z + w * c.Z;
                    int at = y * size + x;
                    if (depth >= depths[at])
                        continue;
                    depths[at] = depth;
                    pixels[at] = grey << 16 | grey << 8 | grey;
                }
        }

        public void Ground(float height, Vector3 low, Vector3 high)
        {
            if (MathF.Abs(up.Z) < 0.01f)
                return;
            var middleOfFloor = new Vector3((low.X + high.X) / 2, (low.Y + high.Y) / 2, height);
            float reach = 2 * size / scale;
            var along = Vector3.Normalize(right with { Z = 0 });
            Line(middleOfFloor - along * reach, middleOfFloor + along * reach, GroundColour);
        }

        public void Line(Vector3 from, Vector3 to, uint colour)
        {
            var a = Project(from);
            var b = Project(to);
            int steps = Math.Max(1, (int)Math.Ceiling(Math.Max(MathF.Abs(b.X - a.X), MathF.Abs(b.Y - a.Y))));
            int thick = Math.Max(1, size / 200);
            for (int i = 0; i <= steps; i++)
            {
                var at = Vector3.Lerp(a, b, i / (float)steps);
                for (int y = 0; y < thick; y++)
                    for (int x = 0; x < thick; x++)
                        if ((int)at.X + x is >= 0 and var px && px < size && (int)at.Y + y is >= 0 and var py && py < size)
                            pixels[py * size + px] = colour;
            }
        }

        public void CopyTo(byte[] sheet, int sheetWidth, int left, int top)
        {
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    uint pixel = pixels[y * size + x];
                    int at = ((top + y) * sheetWidth + left + x) * 4;
                    sheet[at] = (byte)pixel;
                    sheet[at + 1] = (byte)(pixel >> 8);
                    sheet[at + 2] = (byte)(pixel >> 16);
                }
        }
    }
}
