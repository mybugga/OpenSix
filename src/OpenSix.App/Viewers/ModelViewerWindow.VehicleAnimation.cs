using System.IO;
using System.Numerics;
using System.Windows.Media.Media3D;
using OpenSix.Core.Animation;
using OpenSix.Core.Formats.Gtav;
using Quaternion = System.Numerics.Quaternion;

namespace OpenSix.App.Viewers;

public partial class ModelViewerWindow
{
    /// <summary>Applies the animations to the scene at the transport's position.</summary>
    bool ApplyVehiclePose()
    {
        try
        {
            double position = Transport.Position;
            float elapsed = (float)position;
            vehiclePose?.Apply(elapsed);
            if (ivModelMotion != null)
                ivModelTransform!.Matrix = ToMatrix3D(ivModelMotion.Sample(elapsed));
            ivMaterialPlayback?.Apply(position);
            if (cutscenePlayback?.UpdateOutfits(elapsed) == true)
                BuildScene(resetCamera: false);
            else
            {
                cutscenePlayback?.Apply(position);
                cutsceneWireframe?.Refresh();
            }
            UpdateCutsceneCamera(elapsed);
            overlays.UpdateLiveMeshOverlays();
            vehiclePoseActive = true;
            return true;
        }
        catch (InvalidDataException error)
        {
            Transport.Pause();
            Transport.SetStatus(error.Message);
            return false;
        }
    }

    /// <summary>
    /// Poses a skeleton from a clip sampler and moves the meshes attached to it: rigid parts follow their bone and skinned
    /// geometry is blended from its bones. The clip dictionary window's viewport shares it with the model viewer.
    /// </summary>
    internal sealed class VehiclePose
    {
        public delegate void ReadLocalPose(float elapsed, Span<(Vector3 Translation, Quaternion Rotation, Vector3 Scale)> pose);

        sealed class RigidBinding(MatrixTransform3D transform, Matrix3D bind, int bone)
        {
            public MatrixTransform3D Transform { get; } = transform;
            public Matrix3D Bind { get; } = bind;
            public int Bone { get; } = bone;
            // A part attached since the last pose takes its bone's place even when the bone has not moved.
            public bool Placed { get; set; }
        }

        readonly SkeletonPose pose;
        readonly List<RigidBinding> rigid = [];
        readonly List<SkinBinding> skins = [];
        readonly List<SkinnedGeometry> skinned = [];

        public bool HasTracks => Reader != null;
        public Skeleton Skeleton { get; }

        /// <summary>The sampler the pose reads; another clip can replace it without attaching the geometry again.</summary>
        public ReadLocalPose? Reader { get; set; }

        public VehiclePose(Skeleton skeleton, ReadLocalPose? readLocalPose)
        {
            Skeleton = skeleton;
            pose = new SkeletonPose(skeleton);
            Reader = readLocalPose;
        }

        public VehiclePose(Skeleton skeleton, YcdClipPart clip)
            : this(skeleton, CreateYcdSampler(skeleton, clip))
        {
        }

        /// <summary>Samples a clip segment's bone tracks onto the skeleton; null when it drives none of its bones.</summary>
        internal static ReadLocalPose? CreateYcdSampler(Skeleton skeleton, YcdClipPart clip)
        {
            var motion = clip.Animation.DecodeMotion();
            var byTag = new Dictionary<ushort, int>();
            for (int i = 0; i < skeleton.Bones.Count; i++)
                byTag.TryAdd(skeleton.Bones[i].Tag, i);
            var matches = new List<(int Track, int Bone)>();
            for (int i = 0; i < motion.Tracks.Count; i++)
                if (motion.Tracks[i] is { Track: <= 2 } track && byTag.TryGetValue(track.BoneTag, out int bone))
                    matches.Add((i, bone));
            if (matches.Count == 0)
                return null;
            return (elapsed, pose) =>
            {
                float time = Math.Min(clip.EndTime, clip.StartTime + elapsed * clip.Rate);
                foreach (var (track, bone) in matches)
                {
                    Vector4 value = motion.Sample(track, time);
                    if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) || !float.IsFinite(value.Z) || !float.IsFinite(value.W))
                        throw new InvalidDataException("The animation pose contains a non-finite value.");
                    var xyz = new Vector3(value.X, value.Y, value.Z);
                    switch (motion.Tracks[track].Track)
                    {
                        case 0: pose[bone].Translation = xyz; break;
                        case 1: pose[bone].Rotation = new Quaternion(xyz, value.W); break;
                        case 2: pose[bone].Scale = xyz; break;
                    }
                }
            };
        }

        public void ClearGeometry()
        {
            skins.Clear();
            skinned.Clear();
            rigid.Clear();
        }

        public bool AttachRigid(Model3D model, int bone, Matrix3D bind)
        {
            if ((uint)bone >= (uint)pose.BoneCount)
                return false;
            var transform = new MatrixTransform3D(bind);
            model.Transform = transform;
            rigid.Add(new RigidBinding(transform, bind, bone));
            return true;
        }

        /// <summary>The bone a skinned geometry moves with as a whole, to attach it as a rigid part of; null when it bends.</summary>
        public int? RigidSkinBone(DrawableGeometry geometry, bool[] visibility) => SkinnedGeometry.RigidBone(geometry, visibility, pose.BoneCount);

        /// <summary>Attaches geometry skinned wholly to one bone (<see cref="RigidSkinBone"/>) as a rigid part of it.</summary>
        public void AttachRigidSkin(GeometryModel3D model, int bone)
        {
            AttachRigid(model, bone, Matrix3D.Identity);
            SceneBounds.MeasureByVertices(model);
        }

        public void AttachSkin(MeshGeometry3D mesh, DrawableGeometry geometry, Vector3[] positions, Vector3[]? normals, bool[] visibility)
        {
            var skin = new SkinnedGeometry(geometry, positions, normals, visibility, pose);
            skins.Add(new SkinBinding(mesh, skin));
            skinned.Add(skin);
        }

        public void Apply(float elapsed)
        {
            long start = ViewerTiming.Start();
            var local = pose.BeginPose();
            Reader?.Invoke(elapsed, local);
            pose.Update();
            long sampled = ViewerTiming.Start();
            var deltas = pose.Deltas;
            foreach (var binding in rigid)
            {
                if (binding.Placed && !pose.Moved(binding.Bone))
                    continue;
                binding.Transform.Matrix = binding.Bind * ToMatrix3D(deltas[binding.Bone]);
                binding.Placed = true;
            }
            // Blending runs across the cores, writing straight into the collections WPF shows next; swapping them in stays on
            // this thread.
            foreach (var binding in skins)
                if (binding.Skin.NeedsPose(pose))
                    binding.Prepare();
            SkinnedGeometry.PoseAll(skinned, pose, (index, first, end) => skins[index].Write(first, end));
            long blended = ViewerTiming.Start();
            int uploaded = 0;
            foreach (var binding in skins)
                if (binding.Skin.Changed)
                {
                    binding.Swap();
                    uploaded += binding.Skin.VertexCount;
                }
            ViewerTiming.Frame(start, sampled, blended, uploaded);
        }
    }

    /// <summary>
    /// A skinned mesh's link to WPF. Each pose is written into whichever of two position (and normal) collections the mesh
    /// is not showing, then swapped in: a detached collection changes without notifying anything, and swapping replaces
    /// the mesh's vertices at once without allocating megabytes every frame.
    /// </summary>
    sealed class SkinBinding(MeshGeometry3D mesh, SkinnedGeometry skin)
    {
        Point3DCollection? sparePositions;
        Vector3DCollection? spareNormals;
        // The spare collections' own storage, written while blending; null where WPF's internals are not as expected.
        Point3D[]? positionStore;
        Vector3D[]? normalStore;

        public SkinnedGeometry Skin { get; } = skin;

        /// <summary>Readies the collections the next pose goes into, before blending starts.</summary>
        public void Prepare()
        {
            sparePositions = Spare(sparePositions, mesh.Positions, Skin.VertexCount);
            positionStore = MeshStorage.Of(sparePositions);
            if (Skin.Normals != null)
            {
                spareNormals = Spare(spareNormals, mesh.Normals, Skin.VertexCount);
                normalStore = MeshStorage.Of(spareNormals);
            }
        }

        /// <summary>Copies posed vertices into the spare collections' storage; called from the blending threads.</summary>
        public void Write(int start, int end)
        {
            if (positionStore != null)
            {
                var source = Skin.Positions;
                for (int i = start; i < end; i++)
                    positionStore[i] = new Point3D(source[i].X, source[i].Y, source[i].Z);
            }
            if (normalStore != null && Skin.Normals is { } normals)
                for (int i = start; i < end; i++)
                    normalStore[i] = new Vector3D(normals[i].X, normals[i].Y, normals[i].Z);
        }

        /// <summary>Shows the pose, keeping the collections it replaces for the next.</summary>
        public void Swap()
        {
            var positions = sparePositions!;
            if (positionStore == null)
                for (int i = 0; i < Skin.VertexCount; i++)
                    positions[i] = new Point3D(Skin.Positions[i].X, Skin.Positions[i].Y, Skin.Positions[i].Z);
            sparePositions = Reusable(mesh.Positions, positions);
            mesh.Positions = positions;
            if (spareNormals is { } normals && Skin.Normals is { } posedNormals)
            {
                if (normalStore == null)
                    for (int i = 0; i < posedNormals.Length; i++)
                        normals[i] = new Vector3D(posedNormals[i].X, posedNormals[i].Y, posedNormals[i].Z);
                spareNormals = Reusable(mesh.Normals, normals);
                mesh.Normals = normals;
            }
            positionStore = null;
            normalStore = null;
        }

        // The collection the mesh shows until the swap, kept for the next pose unless it is frozen.
        static T? Reusable<T>(T? shown, T replacement) where T : System.Windows.Freezable =>
            shown == null || shown.IsFrozen || ReferenceEquals(shown, replacement) ? null : shown;

        static Point3DCollection Spare(Point3DCollection? spare, Point3DCollection? shown, int count)
        {
            if (spare != null && spare.Count == count && !ReferenceEquals(spare, shown))
                return spare;
            return new Point3DCollection(new Point3D[count]);
        }

        static Vector3DCollection Spare(Vector3DCollection? spare, Vector3DCollection? shown, int count)
        {
            if (spare != null && spare.Count == count && !ReferenceEquals(spare, shown))
                return spare;
            return new Vector3DCollection(new Vector3D[count]);
        }
    }
}
