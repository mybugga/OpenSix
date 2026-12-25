using System.Numerics;
using OpenSix.Core.Animation;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Imaging;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>Where a pose picture looks at the ped from.</summary>
public enum Gta6PoseView { Front, Back, Left, Right, Top, Quarter }

/// <summary>Which frames a pose picture shows (its columns), from where (its rows), and each picture's size in pixels.</summary>
/// <param name="Near">What the pictures are of and follow, instead of the whole scene: a ped, object or effect, or a bone or spot of it (<c>ped2/R_Hand</c>).</param>
/// <param name="Camera">
/// The camera of the scene the pictures are seen through, instead of from the views; <see cref="Gta6AnimationProject.AllCuts"/> for the one that is on at each
/// frame. A picture is as wide as the size then and has the shape of a screen.
/// </param>
/// <param name="Walking">Whether peds walk with what doesn't play the animation (<see cref="Gta6PlaySettings.Part"/>), as in the game.</param>
public sealed record Gta6PosePictureOptions(int[] Frames, Gta6PoseView[] Views, int Size = 400, string? Near = null, bool Walking = false, string? Camera = null);

/// <summary>
/// Draws an animation project's poses without a window, for who can't see one: the peds shaded grey, the objects in a colour of
/// their own with their parts as they are moved, over them the peds' skeletons (the left side blue, the right side red, the middle yellow) and a line for the ground. Effects
/// play roughly (<see cref="Gta6ParticlePreview"/>), each with an orange cross where it is. All pictures of a sheet have the same scale, and the same place unless they
/// follow something, so that travel shows. Through a camera of the scene there are only the peds, objects and effects, over a floor of squares of a metre.
/// </summary>
public static class Gta6PosePicture
{
    const int Gap = 4, MostPictures = 64;

    /// <summary>How many pictures seen through a camera are in a row; pictures from the scene's sides have a row for each side.</summary>
    public const int MostAcross = 4;

    // What is left free around the scene, and what is shown around a bone that is looked at, in metres.
    const float Margin = 0.22f, Around = 0.1f;

    /// <param name="peds">Lucia (true) or Jason.</param>
    /// <param name="clips">The clips to walk with; only needed for that.</param>
    /// <param name="effects">The game's particle dictionaries; only needed for a scene with effects.</param>
    public static byte[] Draw(Func<bool, Gta6Ped> peds, Gta6SceneModels models, Gta6AnimationProject project, Gta6PosePictureOptions options, Func<string, bool, Gta6ClipDictionary>? clips = null,
        Func<string, Gta6ParticleEffects>? effects = null)
    {
        if (options.Frames.Length * (options.Camera == null ? options.Views.Length : 1) is 0 or > MostPictures)
            throw new ArgumentException($"A sheet has 1 to {MostPictures} pictures: the frames times the views.");
        if (options.Camera != null && options.Near != null)
            throw new ArgumentException("Pictures are seen through a camera or near something, not both.");
        if (options.Size is < 64 or > 1200)
            throw new ArgumentException("A picture is 64 to 1200 pixels in size.");
        if (options.Frames.FirstOrDefault(frame => frame < 0 || frame > project.LastFrame, -1) is >= 0 and var beyond)
            throw new ArgumentException($"Frame {beyond} is not in the animation, which has frames 0 to {project.LastFrame}.");
        var skeletons = project.Peds.Select(ped => ped.Female).Distinct().ToDictionary(female => female, female => Gta6TargetSkeleton.From(peds(female)));
        var assets = new Gta6SceneAssets(female => skeletons[female], models.Load, clips, effects);
        var scene = new Gta6Scene(project, assets, options.Walking ? Gta6Scene.Walking(assets, project.FramesPerSecond) : null);
        var bodies = project.Peds.Select(ped => new PosedBody(peds(ped.Female), skeletons[ped.Female], ped)).ToArray();
        var things = project.Objects.Select(thing => new PosedThing(models.Load(thing), thing)).ToArray();
        var particles = new Gta6SceneParticles(scene, assets);
        var bones = options.Frames.Select(frame => bodies.Select(body => scene.Bones(body.Ped, frame).Position).ToArray()).ToArray();
        // The bones of a ped, the ends of an object or the place of an effect in a column.
        IEnumerable<Vector3> Points(Gta6ScenePart part, int column)
        {
            if (part is Gta6SceneEffect effect)
                return [scene.Place(effect, options.Frames[column]).Position];
            if (part is Gta6ScenePed)
                return bodies.Zip(bones[column]).Where(item => item.First.Ped == part).SelectMany(item => item.First.Shown.Select(bone => item.Second[bone]));
            var posed = things.First(thing => thing.Thing == part);
            posed.Pose(scene, options.Frames[column]);
            return posed.Ends();
        }
        var through = options.Camera == null ? null : Through(scene, options.Camera);
        var shown = through != null ? null : options.Near == null ? Whole(project, options.Frames.Length, Points) : Near(project, assets, scene, options.Near, options.Frames, Points);

        int high = through == null ? options.Size : (int)MathF.Round(options.Size / Gta6CameraView.Aspect), across = through == null ? options.Frames.Length : Math.Min(MostAcross, options.Frames.Length);
        int down = through == null ? options.Views.Length : (options.Frames.Length + across - 1) / across;
        int width = across * (options.Size + Gap) - Gap, height = down * (high + Gap) - Gap;
        var sheet = new byte[width * height * 4];
        Array.Fill(sheet, (byte)255);
        for (int column = 0; column < options.Frames.Length; column++)
        {
            int frame = options.Frames[column];
            foreach (var body in bodies)
                body.Pose(scene, frame);
            foreach (var thing in things)
                thing.Pose(scene, frame);
            if (through != null)
            {
                // Nothing where the player's own camera is on: what that sees isn't known here.
                if (through(frame) is { } seen)
                    Picture(seen.On(options.Size, high), canvas => canvas.Floor(Gta6Scene.Ground)).CopyTo(sheet, width, column % across * (options.Size + Gap), column / across * (high + Gap));
                continue;
            }
            for (int row = 0; row < options.Views.Length; row++)
            {
                var (least, most, margin) = shown![column];
                var picture = Picture(Canvas.Of(options.Views[row], options.Size, least, most, margin), canvas => canvas.Ground(Gta6Scene.Ground, least, most));
                foreach (var effect in project.Effects.Where(effect => effect.From <= frame && !(scene.StopFrame(effect) < frame)))
                    picture.Cross(scene.Place(effect, frame).Position, EffectColour);
                foreach (var (body, place) in bodies.Zip(bones[column]))
                    foreach (int bone in body.Shown)
                        if (body.Skeleton.Parents[bone] is >= 0 and var parent && Gta6ScenePed.IsPosable(body.Skeleton.Bones[parent]))
                            picture.Line(place[parent], place[bone], Side(body.Skeleton.Bones[bone]));
                picture.CopyTo(sheet, width, column * (options.Size + Gap), row * (high + Gap));
            }

            // The peds, objects and effects as they are posed now.
            Canvas Picture(Gta6PictureCamera camera, Action<Canvas> drawGround)
            {
                var canvas = new Canvas(camera, options.Size, high);
                drawGround(canvas);
                // What a ped sits in or holds on to is drawn over it as if of glass.
                var glass = new Canvas(camera, options.Size, high);
                foreach (var thing in things)
                    foreach (var (positions, triangles) in thing.Meshes)
                        (project.IsUsed(thing.Thing) ? glass : canvas).Mesh(positions, triangles, ObjectColour);
                foreach (var (positions, triangles) in bodies.SelectMany(body => body.Meshes))
                    canvas.Mesh(positions, triangles, PedColour);
                canvas.Cover(glass);
                canvas.Play(particles, frame);
                return canvas;
            }
        }
        return PngCodec.Write(sheet, width, height);
    }

    // What is seen at a frame through a camera, or through the one that is on then; null for the player's own.
    static Func<int, Gta6CameraView?> Through(Gta6Scene scene, string name)
    {
        var project = scene.Project;
        if (name.Equals(Gta6AnimationProject.AllCuts, StringComparison.OrdinalIgnoreCase))
            return project.Cuts.Count == 0 ? throw new ArgumentException("The scene has no cuts: it is seen through the player's own camera.") : frame => project.CameraAt(frame) is { } on ? scene.View(on, frame) : null;
        var camera = project.Camera(name) ?? throw new ArgumentException($"The scene has no camera \"{name}\" to look through.");
        return frame => scene.View(camera, frame);
    }

    static (Vector3 Low, Vector3 High) Box(IEnumerable<Vector3> points) => (points.Aggregate(Vector3.Min), points.Aggregate(Vector3.Max));

    // The whole scene in all columns, with the ground.
    static (Vector3 Low, Vector3 High, float Margin)[] Whole(Gta6AnimationProject project, int columns, Func<Gta6ScenePart, int, IEnumerable<Vector3>> points)
    {
        var (low, high) = Box([.. Enumerable.Range(0, columns).SelectMany(column => project.Parts.Where(part => part is not Gta6SceneCamera).SelectMany(part => points(part, column)))]);
        return [.. Enumerable.Repeat((low with { Z = Math.Min(Gta6Scene.Ground, low.Z) }, high, Margin), columns)];
    }

    // What is looked at, as large in every column.
    static (Vector3 Low, Vector3 High, float Margin)[] Near(Gta6AnimationProject project, Gta6SceneAssets assets, Gta6Scene scene, string near, int[] frames, Func<Gta6ScenePart, int, IEnumerable<Vector3>> points)
    {
        var (part, spot) = Gta6AnimationEdit.FindSpot(project, near, assets);
        if (part is Gta6SceneCamera)
            throw new ArgumentException($"{part.Name} is a camera: look through it instead.");
        if (spot != null)
        {
            // A hand or a finger fills the picture.
            var ((middle, around), margin) = part is Gta6ScenePed && Gta6HandPose.CloseUp(spot) is { } close ? (close, 0) : ((spot, Around), Margin);
            return [.. frames.Select(frame => scene.Spot(part.Name, middle, frame).Position).Select(at => (at - new Vector3(around), at + new Vector3(around), margin))];
        }
        var boxes = Enumerable.Range(0, frames.Length).Select(column => Box([.. points(part, column)])).ToArray();
        var half = boxes.Select(box => box.High - box.Low).Aggregate(Vector3.Max) / 2;
        return [.. boxes.Select(box => (box.Low + box.High) / 2).Select(middle => (middle - half, middle + half, Margin))];
    }

    // How much of its light each kind of thing gives back in red, green and blue.
    static readonly Vector3 PedColour = Vector3.One, ObjectColour = new(0.72f, 0.84f, 1);

    const uint EffectColour = 0xFF7A00;

    static uint Side(string bone) => bone.StartsWith("SKEL_L_", StringComparison.Ordinal) ? 0x3C78FFu : bone.StartsWith("SKEL_R_", StringComparison.Ordinal) ? 0xE63C3Cu : 0xE6AA00u;

    // A model's most detailed meshes, posed as the previews pose them.
    class PosedModel
    {
        readonly SkeletonPose pose;
        readonly List<SkinnedGeometry> skinned = [];
        readonly List<(Vector3[] Bind, Vector3[] Posed, int Bone)> rigid = [];

        public List<(Vector3[] Positions, ushort[] Triangles)> Meshes { get; } = [];

        protected PosedModel(Skeleton skeleton, IEnumerable<Drawable> drawables)
        {
            pose = new SkeletonPose(skeleton);
            foreach (var geometry in drawables.SelectMany(drawable => drawable.Lods.FirstOrDefault(lod => lod.Count > 0) ?? []).Where(geometry => geometry.LayoutMatchesStride()))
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
                if (geometry.RigidBoneIndex is { } bone && bone < skeleton.Bones.Count)
                    rigid.Add((bind, posed, bone));
                Meshes.Add((posed, geometry.Indices));
            }
        }

        protected delegate void WritePose(Span<(Vector3 Translation, Quaternion Rotation, Vector3 Scale)> pose);

        protected void Pose(WritePose write)
        {
            var local = pose.BeginPose();
            write(local);
            pose.Update();
            SkinnedGeometry.PoseAll(skinned, pose);
            foreach (var (bind, posed, bone) in rigid)
                for (int i = 0; i < bind.Length; i++)
                    posed[i] = Vector3.Transform(bind[i], pose.Deltas[bone]);
        }
    }

    sealed class PosedBody(Gta6Ped body, Gta6TargetSkeleton skeleton, Gta6ScenePed ped) : PosedModel(body.ViewSkeleton, body.Drawables)
    {
        public Gta6ScenePed Ped { get; } = ped;
        public Gta6TargetSkeleton Skeleton { get; } = skeleton;

        /// <summary>The bones drawn.</summary>
        public int[] Shown { get; } = [.. Enumerable.Range(0, body.ViewSkeleton.Bones.Count).Where(bone => Gta6ScenePed.IsPosable(body.ViewSkeleton.Bones[bone].Name))];

        public void Pose(Gta6Scene scene, int frame) => Pose(local =>
        {
            scene.Pose(Ped, frame, local);
            Gta6Scene.Stand(scene.Place(Ped, frame), Skeleton, local);
        });
    }

    // An object's meshes are in its model's space: its place in the scene is put on them afterwards.
    sealed class PosedThing
    {
        readonly PosedParts? parts;
        readonly (Vector3[] Bind, Vector3[] Placed)[] meshes;

        public Gta6SceneObject Thing { get; }
        public (Vector3[] Positions, ushort[] Triangles)[] Meshes { get; }

        public PosedThing(Gta6SceneModel model, Gta6SceneObject thing)
        {
            Thing = thing;
            parts = model.Parts.Moved(thing).Any() ? new PosedParts(model) : null;
            var drawn = parts?.Meshes ?? [.. model.Drawables.SelectMany(drawable => drawable.Lods.FirstOrDefault(lod => lod.Count > 0) ?? [])
                .Where(geometry => geometry.LayoutMatchesStride()).Select(geometry => (geometry.Positions(), geometry.Indices))];
            meshes = [.. drawn.Select(mesh => (mesh.Positions, new Vector3[mesh.Positions.Length]))];
            Meshes = [.. meshes.Zip(drawn, (mesh, source) => (mesh.Placed, source.Triangles))];
        }

        public void Pose(Gta6Scene scene, int frame)
        {
            parts?.Pose(Thing, frame);
            var place = scene.Place(Thing, frame).Apply(new Gta6Placement(Vector3.Zero, Gta6SceneModel.Facing));
            foreach (var (bind, placed) in meshes)
                for (int i = 0; i < bind.Length; i++)
                    placed[i] = place.Apply(bind[i]);
        }

        /// <summary>The corners of the space it takes as it is posed.</summary>
        public IEnumerable<Vector3> Ends()
        {
            var (low, high) = Box(Meshes.SelectMany(mesh => mesh.Positions));
            return [low, high];
        }

        sealed class PosedParts(Gta6SceneModel model) : PosedModel(model.Skeleton, model.Drawables)
        {
            public void Pose(Gta6SceneObject thing, int frame) => Pose(local => model.Parts.Pose(thing, frame, local));
        }
    }

    // One picture, seen by a camera or straight on without perspective.
    sealed class Canvas(Gta6PictureCamera camera, int width, int height)
    {
        const uint Background = 0xEEF1F4, GroundColour = 0x9AA4AE;
        readonly uint[] pixels = Filled(width * height, Background);
        readonly float[] depths = Filled(width * height, float.MaxValue);

        static T[] Filled<T>(int count, T value)
        {
            var filled = new T[count];
            Array.Fill(filled, value);
            return filled;
        }

        /// <summary>A view straight onto a space, without perspective.</summary>
        public static Gta6PictureCamera Of(Gta6PoseView view, int size, Vector3 low, Vector3 high, float margin)
        {
            // The ped faces -Y and its left is +X: from the front, its left is on the picture's right.
            var (right, up, forward) = view switch
            {
                Gta6PoseView.Front => (Vector3.UnitX, Vector3.UnitZ, Vector3.UnitY),
                Gta6PoseView.Back => (-Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitY),
                Gta6PoseView.Left => (Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitX),
                Gta6PoseView.Right => (-Vector3.UnitY, Vector3.UnitZ, Vector3.UnitX),
                Gta6PoseView.Top => (Vector3.UnitX, Vector3.UnitY, -Vector3.UnitZ),
                _ => Quarter(),
            };
            var corners = Enumerable.Range(0, 8).Select(i => new Vector3((i & 1) == 0 ? low.X : high.X, (i & 2) == 0 ? low.Y : high.Y, (i & 4) == 0 ? low.Z : high.Z))
                .Select(corner => new Vector2(Vector3.Dot(corner, right), Vector3.Dot(corner, up))).ToArray();
            var from = corners.Aggregate(Vector2.Min);
            var to = corners.Aggregate(Vector2.Max);
            var middle = (from + to) / 2;
            float scale = size / (Math.Max(to.X - from.X, to.Y - from.Y) + 2 * margin);
            return new Gta6PictureCamera(Vector3.Zero, right, up, forward, scale, new Vector2(size / 2f - middle.X * scale, size / 2f + middle.Y * scale), true);
        }

        static (Vector3 Right, Vector3 Up, Vector3 Forward) Quarter()
        {
            var forward = Vector3.Normalize(new Vector3(-1, 1.3f, -0.55f));
            var right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitZ));
            return (right, Vector3.Cross(right, forward), forward);
        }

        // Metres to the right, up and ahead of the camera, and from there pixels across and down, and the distance.
        Vector3 Before(Vector3 point)
        {
            var from = point - camera.Eye;
            return new Vector3(Vector3.Dot(from, camera.Right), Vector3.Dot(from, camera.Up), Vector3.Dot(from, camera.Forward));
        }

        Vector3 Pixel(Vector3 before)
        {
            float metre = camera.IsFlat ? camera.Scale : camera.Scale / before.Z;
            return new Vector3(camera.Middle.X + before.X * metre, camera.Middle.Y - before.Y * metre, before.Z);
        }

        bool IsSeen(Vector3 before) => camera.IsFlat || before.Z >= Gta6PictureCamera.Near;

        // Where the way between two points comes into what the camera sees.
        static Vector3 Edge(Vector3 from, Vector3 to) => Vector3.Lerp(from, to, (Gta6PictureCamera.Near - from.Z) / (to.Z - from.Z));

        public void Mesh(Vector3[] positions, ushort[] triangles, Vector3 colour)
        {
            var light = Vector3.Normalize(-camera.Forward + 0.5f * camera.Up - 0.35f * camera.Right);
            var before = Array.ConvertAll(positions, Before);
            for (int i = 0; i + 2 < triangles.Length; i += 3)
            {
                int a = triangles[i], b = triangles[i + 1], c = triangles[i + 2];
                if (a >= positions.Length || b >= positions.Length || c >= positions.Length)
                    continue;
                var normal = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
                float length = normal.Length();
                if (length > 0)
                {
                    var shade = colour * (70 + 135 * MathF.Abs(Vector3.Dot(normal, light)) / length);
                    Visible(before[a], before[b], before[c], (uint)shade.X << 16 | (uint)shade.Y << 8 | (uint)shade.Z);
                }
            }
        }

        // Draws the part of a triangle that is before the camera: up to four corners.
        void Visible(Vector3 a, Vector3 b, Vector3 c, uint colour)
        {
            if (IsSeen(a) && IsSeen(b) && IsSeen(c))
            {
                Triangle(Pixel(a), Pixel(b), Pixel(c), colour);
                return;
            }
            ReadOnlySpan<Vector3> triangle = [a, b, c];
            Span<Vector3> corners = stackalloc Vector3[4];
            int count = 0;
            for (int i = 0; i < 3; i++)
            {
                var (from, to) = (triangle[i], triangle[(i + 1) % 3]);
                if (IsSeen(from))
                    corners[count++] = Pixel(from);
                if (IsSeen(from) != IsSeen(to))
                    corners[count++] = Pixel(Edge(from, to));
            }
            for (int i = 2; i < count; i++)
                Triangle(corners[0], corners[i - 1], corners[i], colour);
        }

        void Triangle(Vector3 a, Vector3 b, Vector3 c, uint colour)
        {
            float area = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
            if (area == 0 || !float.IsFinite(area))
                return;
            int left = Math.Max(0, (int)MathF.Floor(Math.Min(a.X, Math.Min(b.X, c.X)))), top = Math.Max(0, (int)MathF.Floor(Math.Min(a.Y, Math.Min(b.Y, c.Y))));
            int last = Math.Min(width - 1, (int)MathF.Ceiling(Math.Max(a.X, Math.Max(b.X, c.X)))), bottom = Math.Min(height - 1, (int)MathF.Ceiling(Math.Max(a.Y, Math.Max(b.Y, c.Y))));
            for (int y = top; y <= bottom; y++)
                for (int x = left; x <= last; x++)
                {
                    float px = x + 0.5f, py = y + 0.5f;
                    float u = ((b.X - px) * (c.Y - py) - (c.X - px) * (b.Y - py)) / area, v = ((c.X - px) * (a.Y - py) - (a.X - px) * (c.Y - py)) / area, w = 1 - u - v;
                    if (u < 0 || v < 0 || w < 0)
                        continue;
                    float depth = camera.IsFlat ? u * a.Z + v * b.Z + w * c.Z : 1 / (u / a.Z + v / b.Z + w / c.Z);
                    int at = y * width + x;
                    if (depth >= depths[at])
                        continue;
                    depths[at] = depth;
                    pixels[at] = colour;
                }
        }

        /// <summary>Tints what is behind the meshes of a canvas of the same view with their colour.</summary>
        public void Cover(Canvas glass)
        {
            for (int i = 0; i < pixels.Length; i++)
                if (glass.depths[i] < depths[i])
                    pixels[i] = (pixels[i] >> 1 & 0x7F7F7F) + (glass.pixels[i] >> 1 & 0x7F7F7F);
        }

        /// <summary>Draws effects as they are at a frame, behind what is before them.</summary>
        public void Play(Gta6SceneParticles particles, int frame) => particles.Draw(pixels, width, height, camera, frame, depths);

        /// <summary>Marks a point, as large in every picture.</summary>
        public void Cross(Vector3 at, uint colour)
        {
            const float Reach = 0.015f;
            float reach = Reach * width / camera.Scale;
            Line(at - (camera.Right + camera.Up) * reach, at + (camera.Right + camera.Up) * reach, colour);
            Line(at - (camera.Right - camera.Up) * reach, at + (camera.Right - camera.Up) * reach, colour);
        }

        /// <summary>A line for the ground in a view without perspective.</summary>
        public void Ground(float ground, Vector3 low, Vector3 high)
        {
            if (MathF.Abs(camera.Up.Z) < 0.01f)
                return;
            var middleOfFloor = new Vector3((low.X + high.X) / 2, (low.Y + high.Y) / 2, ground);
            float reach = 2 * width / camera.Scale;
            var along = Vector3.Normalize(camera.Right with { Z = 0 });
            Line(middleOfFloor - along * reach, middleOfFloor + along * reach, GroundColour);
        }

        /// <summary>The ground as a camera sees it: squares of a metre that fade into the distance.</summary>
        public void Floor(float ground)
        {
            const float Farthest = 40;
            var (light, dark, far) = (new Vector3(0xD6, 0xDB, 0xE0), new Vector3(0xC2, 0xC9, 0xD0), new Vector3(0xE4, 0xE8, 0xEC));
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    var way = camera.Forward + ((x + 0.5f - camera.Middle.X) * camera.Right - (y + 0.5f - camera.Middle.Y) * camera.Up) / camera.Scale;
                    float depth = (ground - camera.Eye.Z) / way.Z;
                    if (!(depth >= Gta6PictureCamera.Near) || !float.IsFinite(depth))
                        continue;
                    var at = camera.Eye + way * Math.Min(depth, Farthest);
                    var colour = Vector3.Lerp((((int)MathF.Floor(at.X) + (int)MathF.Floor(at.Y)) & 1) == 0 ? light : dark, far, Math.Min(depth / Farthest, 1));
                    pixels[y * width + x] = (uint)colour.X << 16 | (uint)colour.Y << 8 | (uint)colour.Z;
                    depths[y * width + x] = depth;
                }
        }

        public void Line(Vector3 from, Vector3 to, uint colour)
        {
            var (a, b) = (Pixel(Before(from)), Pixel(Before(to)));
            int steps = Math.Max(1, (int)Math.Ceiling(Math.Max(MathF.Abs(b.X - a.X), MathF.Abs(b.Y - a.Y))));
            int thick = Math.Max(1, width / 200);
            for (int i = 0; i <= steps; i++)
            {
                var at = Vector3.Lerp(a, b, i / (float)steps);
                for (int y = 0; y < thick; y++)
                    for (int x = 0; x < thick; x++)
                        if ((int)at.X + x is >= 0 and var px && px < width && (int)at.Y + y is >= 0 and var py && py < height)
                            pixels[py * width + px] = colour;
            }
        }

        public void CopyTo(byte[] sheet, int sheetWidth, int left, int top)
        {
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    uint pixel = pixels[y * width + x];
                    int at = ((top + y) * sheetWidth + left + x) * 4;
                    sheet[at] = (byte)pixel;
                    sheet[at + 1] = (byte)(pixel >> 8);
                    sheet[at + 2] = (byte)(pixel >> 16);
                }
        }
    }
}
