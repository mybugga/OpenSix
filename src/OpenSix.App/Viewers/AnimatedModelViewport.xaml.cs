using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using OpenSix.App.Services;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App.Viewers;

/// <summary>
/// The model viewer's render as a control: shows an <see cref="AnimationModel"/> and poses it live from a clip sampler at
/// the time given, with the model viewer's camera, meshes, skinning and text overlay. Windows that play animations
/// embed it beside their clip list instead of opening the model viewer.
/// </summary>
public partial class AnimatedModelViewport : UserControl
{
    ViewportCameraControls? cameraControls;
    readonly ViewportOverlays overlays;
    AppSettings? settings;
    AnimationModel? model;
    ModelViewerWindow.VehiclePose? pose;
    ModelViewerWindow.VehiclePose.ReadLocalPose? reader;
    bool showTextures = true;
    bool framed;
    // Once the user moves the camera, another clip no longer frames the model again.
    bool cameraMoved;
    double time, motionDuration;
    (Model3DGroup? Group, int Vertices, int Triangles) ownModel;
    // The space the model takes over the clip, found once per model and clip.
    Rect3D? motionBounds;

    public AnimatedModelViewport()
    {
        InitializeComponent();
        // The model viewer's floor grid, under the model as it stands.
        overlays = new ViewportOverlays(OverlayLayer) { ShowGrid = true };
        UpdateTexturesLink();
        Loaded += (_, _) =>
        {
            if (cameraControls != null || Window.GetWindow(this) is not { } window)
                return;
            cameraControls = new ViewportCameraControls(window, ViewportHost, Camera, CameraMode, freeCamera: false);
            cameraControls.HelpChanged += () => CameraHelp.Text = cameraControls.MouseHelp;
            cameraControls.Moved += () => ViewMoved?.Invoke();
            if (settings != null)
                cameraControls.SetLayout(settings.ModelCameraLayout);
            CameraHelp.Text = cameraControls.MouseHelp;
            FrameModel();
        };
        ViewportHost.MouseDown += (_, _) =>
        {
            ViewportHost.Focus();
            cameraMoved = true;
        };
        ViewportHost.MouseWheel += (_, _) => cameraMoved = true;
    }

    /// <summary>Raised when posing fails, such as on a clip with non-finite values; the argument says why.</summary>
    public event Action<string>? PoseFailed;

    /// <summary>The user moved the view, or is about to have it framed around the model again.</summary>
    internal event Action? ViewMoved, ViewResetting;

    internal AnimationModel? Model => model;
    internal Skeleton? Skeleton => model?.Skeleton;

    /// <summary>The camera and the element that takes the mouse, for a control drawn over the render.</summary>
    internal PerspectiveCamera ViewCamera => Camera;
    internal UIElement MouseHost => ViewportHost;

    /// <summary>How far ahead what the view goes round is.</summary>
    internal double ViewDistance => cameraControls?.Distance ?? 1;

    /// <summary>Takes another view over, which the user goes on from. One that is the same already goes on being dragged.</summary>
    /// <param name="ahead">How far ahead of it what it goes round is.</param>
    internal void LookAs(PerspectiveCamera view, double ahead)
    {
        const double Same = 1e-4;
        static Vector3D Unit(Vector3D way)
        {
            way.Normalize();
            return way;
        }
        cameraMoved = true;
        if ((view.Position - Camera.Position).Length < Same && (Unit(view.LookDirection) - Unit(Camera.LookDirection)).Length < Same &&
            (Unit(Vector3D.CrossProduct(view.LookDirection, view.UpDirection)) - Unit(Vector3D.CrossProduct(Camera.LookDirection, Camera.UpDirection))).Length < Same &&
            Math.Abs(view.FieldOfView - Camera.FieldOfView) < Same)
            return;
        Camera.FieldOfView = view.FieldOfView;
        cameraControls?.AdoptView(view, ahead);
    }

    public bool IsLoading => LoadingBox.Visibility == Visibility.Visible;

    /// <summary>The model viewer's background, antialiasing and camera keys from Options.</summary>
    internal void ApplySettings(AppSettings appSettings)
    {
        settings = appSettings;
        ViewportHost.Background = appSettings.UseCustomModelBackground &&
            ModelViewerWindow.TryParseRgbColor(appSettings.ModelBackgroundColor, out var custom)
            ? new SolidColorBrush(custom) : (Brush)FindResource("ViewportGradient");
        RenderOptions.SetEdgeMode(Viewport, appSettings.ModelAntialiasing ? EdgeMode.Unspecified : EdgeMode.Aliased);
        cameraControls?.SetLayout(appSettings.ModelCameraLayout);
    }

    /// <summary>Says a model is loading, over the render, which keeps showing the previous model until the new one is ready.</summary>
    internal void ShowLoading(string text)
    {
        LoadingText.Text = text;
        LoadingBox.Visibility = Visibility.Visible;
    }

    internal void HideLoading() => LoadingBox.Visibility = Visibility.Collapsed;

    /// <summary>A note under the model's name, for what the user should know about the preview; null hides it.</summary>
    internal void SetNote(string? note)
    {
        NoteText.Text = note ?? "";
        NoteBox.Visibility = string.IsNullOrEmpty(note) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>The line under the model's name: how well the clip that plays fits it.</summary>
    internal void SetFit(string? text) => FitText.Text = text ?? "";

    /// <summary>Shows a model in its bind pose, or as the current clip poses it, and frames it.</summary>
    internal void ShowModel(AnimationModel shown)
    {
        change = null;
        ShowModel(shown, keepCamera: false);
    }

    void ShowModel(AnimationModel shown, bool keepCamera)
    {
        // A clip's tracks are bound to the bones of one skeleton: another model shows in its bind pose until its own are set.
        if (!ReferenceEquals(model?.Skeleton, shown.Skeleton))
            reader = null;
        model = shown;
        ModelName.Text = shown.Name;
        BuildScene();
        cameraMoved = keepCamera;
        if (keepCamera)
            return;
        framed = false;
        FrameModel();
    }

    /// <summary>
    /// Plays a sampler on the model from now on: the bound clip's local pose at a clip time, or null for the bind pose.
    /// Unless the user has moved the camera, the view is framed around where the clip takes the model.
    /// </summary>
    internal void SetMotion(ModelViewerWindow.VehiclePose.ReadLocalPose? motion, double duration = 0)
    {
        reader = motion;
        motionDuration = motion == null ? 0 : duration;
        motionBounds = null;
        if (pose != null)
            pose.Reader = motion;
        if (cameraMoved)
            ShowTime(time);
        else
            FrameModel();
    }

    /// <summary>Poses the model at a clip time.</summary>
    internal void ShowTime(double seconds)
    {
        time = seconds;
        ShowCompanions(seconds);
        if (pose == null)
            return;
        try
        {
            pose.Apply((float)seconds);
        }
        catch (InvalidDataException error)
        {
            pose.Reader = reader = null;
            pose.Apply(0);
            PoseFailed?.Invoke(error.Message);
        }
    }

    /// <summary>Clears the render, as when no model can be shown.</summary>
    internal void Clear(string? name = null)
    {
        model = null;
        pose = null;
        change = null;
        blended.Clear();
        companions.Clear();
        ownModel = (null, 0, 0);
        Scene.Content = null;
        overlays.SetScene(new Model3DGroup());
        ModelName.Text = name ?? "";
        GeometryText.Text = "";
        FitText.Text = "";
    }

    void BuildScene()
    {
        if (model == null)
            return;
        pose = null;
        blended.Clear();
        changedVertices = 0;
        if (model.Skeleton is { Bones.Count: > 0 } skeleton)
        {
            try
            {
                pose = new ModelViewerWindow.VehiclePose(skeleton, reader);
            }
            catch (InvalidDataException error)
            {
                SetNote(error.Message);
            }
        }
        ownModel = BuildModel(model, pose, null);
        for (int i = 0; i < companions.Count; i++)
            companions[i] = Build(companions[i].Companion);
        ShowScene();
    }

    // The model and its companions as they are built.
    void ShowScene()
    {
        if (ownModel.Group == null)
            return;
        var scene = new Model3DGroup();
        scene.Children.Add(ownModel.Group);
        foreach (var companion in companions)
            scene.Children.Add(companion.Group);
        Scene.Content = scene;
        overlays.SetScene(scene);
        motionBounds = null;
        GeometryText.Text = $"{ownModel.Vertices + companions.Sum(companion => companion.Vertices):N0} vertices   {ownModel.Triangles + companions.Sum(companion => companion.Triangles):N0} triangles";
        ShowTime(time);
    }

    // A model's meshes, attached to the bones that move them; in one material when it is given.
    (Model3DGroup Group, int Vertices, int Triangles) BuildModel(AnimationModel built, ModelViewerWindow.VehiclePose? posed, Material? look)
    {
        var group = new Model3DGroup();
        int triangles = 0, vertices = 0;
        foreach (var drawable in built.Drawables)
        {
            AddDrawable(drawable, drawable, null, -1, skinned: true);
            foreach (var part in drawable.Parts)
                AddDrawable(part.Drawable, drawable, ModelViewerWindow.ToMatrix3D(part.Transform), part.BoneIndex, skinned: false);
        }
        return (group, vertices, triangles);

        // As the model viewer's scene, at the most detailed level: skinned geometry follows its bones, rigid geometry and
        // fragment parts the bone they sit on.
        void AddDrawable(Drawable source, Drawable root, Matrix3D? transform, int partBone, bool skinned)
        {
            var partGroup = new Model3DGroup();
            var shaders = source.Shaders.Count > 0 ? source.Shaders : root.Shaders;
            foreach (var geometry in source.Lods[ModelViewerWindow.ResolveLod(source, 0)])
            {
                if (!geometry.LayoutMatchesStride())
                    continue;
                var positions = geometry.Positions();
                var normals = geometry.Normals();
                var mesh = ModelViewerWindow.CreateMesh(geometry, positions, normals, out _);
                bool animateSkin = skinned && posed != null && geometry.RigidBoneIndex == null && geometry.HasPackedBoneWeights;
                // Geometry skinned wholly to one bone (hair cards on the head) moves as a part of it: its vertices aren't sent again.
                int? skinBone = animateSkin ? posed!.RigidSkinBone(geometry, []) : null;
                if (animateSkin && skinBone == null)
                    posed!.AttachSkin(mesh, geometry, positions, normals, []);
                else
                    mesh.Freeze();
                BitmapSource? bitmap = null;
                if (look == null && showTextures && geometry.ShaderIndex < shaders.Count && shaders[geometry.ShaderIndex].DiffuseTexture is { } texture &&
                    mesh.TextureCoordinates.Count > 0)
                    bitmap = built.Textures.FindComponent(texture, source, root);
                if (bitmap != null && !AlphaShows)
                    bitmap = new FormatConvertedBitmap(bitmap, PixelFormats.Bgr32, null, 0);
                var material = look ?? ModelViewerWindow.CreateMaterial(bitmap);
                triangles += geometry.Indices.Length / 3;
                vertices += geometry.VertexCount;
                if (change != null)
                {
                    foreach (var changed in Changed(mesh, material))
                        partGroup.Children.Add(changed);
                    continue;
                }
                var shown = new GeometryModel3D(mesh, material) { BackMaterial = material };
                if (skinBone is int skinnedBone)
                    posed!.AttachRigidSkin(shown, skinnedBone);
                else if (skinned && geometry.RigidBoneIndex is int bone)
                    posed?.AttachRigid(shown, bone, Matrix3D.Identity);
                partGroup.Children.Add(shown);
            }
            if (transform is { } matrix && (posed == null || !posed.AttachRigid(partGroup, partBone, matrix)))
                partGroup.Transform = new MatrixTransform3D(matrix);
            if (partGroup.Children.Count > 0)
                group.Children.Add(partGroup);
        }
    }

    void FrameModel()
    {
        if (cameraControls == null || MotionBounds() is not { IsEmpty: false } bounds)
            return;
        var size = new Vector3D(bounds.SizeX, bounds.SizeY, bounds.SizeZ);
        var center = new Point3D(bounds.X, bounds.Y, bounds.Z) + size / 2;
        cameraControls.Frame(center, DistanceFor(Math.Max(0.1, size.Length / 2)));
        framed = true;
    }

    // From how far away a ball of a radius fills the view.
    double DistanceFor(double radius)
    {
        double halfAngle = Camera.FieldOfView * Math.PI / 360;
        if (Viewport.ActualWidth > 0 && Viewport.ActualHeight > 0)
            halfAngle = Math.Atan(Math.Tan(halfAngle) * Math.Min(1, Viewport.ActualHeight / Viewport.ActualWidth));
        return radius / Math.Sin(halfAngle) * 1.05;
    }

    /// <summary>Goes so close to a point that what is within a radius of it fills the view, on the side the view is on.</summary>
    /// <param name="way">Where to look; null for the way it is looked now.</param>
    internal void GoCloser(Point3D middle, double radius, Vector3D? way = null)
    {
        var view = Camera.Clone();
        var ahead = view.LookDirection = way ?? Camera.LookDirection;
        ahead.Normalize();
        double distance = DistanceFor(radius);
        view.Position = middle - ahead * distance;
        LookAs(view, distance);
    }

    /// <summary>
    /// The space the model takes over the clip: its bounds at a few times through it (a clip such as getting up moves the
    /// whole body), or as it stands when nothing plays. The model is left posed at the current time.
    /// </summary>
    Rect3D? MotionBounds()
    {
        if (motionBounds != null)
            return motionBounds;
        if (Scene.Content is not { } content)
            return null;
        if (pose == null || reader == null || motionDuration <= 0)
            return motionBounds = SceneBounds.Of(content);
        var bounds = Rect3D.Empty;
        try
        {
            const int Samples = 6;
            for (int i = 0; i <= Samples; i++)
            {
                pose.Apply((float)(motionDuration * i / Samples));
                bounds.Union(SceneBounds.Of(content));
            }
        }
        catch (InvalidDataException)
        {
            bounds = SceneBounds.Of(content);
        }
        ShowTime(time);
        return motionBounds = bounds;
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        // Until the user moves the camera, the model stays framed as the render is resized (as the details panel opens).
        if (!framed || !cameraMoved)
            FrameModel();
    }

    void ResetCamera_Click(object sender, RoutedEventArgs e)
    {
        ViewResetting?.Invoke();
        cameraMoved = false;
        FrameModel();
    }

    void Textures_Click(object sender, RoutedEventArgs e)
    {
        showTextures = !showTextures;
        UpdateTexturesLink();
        BuildScene();
    }

    void Grid_Click(object sender, RoutedEventArgs e)
    {
        overlays.ShowGrid = !overlays.ShowGrid;
        overlays.Refresh();
        UpdateTexturesLink();
    }

    void UpdateTexturesLink()
    {
        TexturesLink.Content = showTextures ? "[ Textures: on ]" : "[ Textures: off ]";
        GridLink.Content = overlays.ShowGrid ? "[ Grid: on ]" : "[ Grid: off ]";
    }
}
