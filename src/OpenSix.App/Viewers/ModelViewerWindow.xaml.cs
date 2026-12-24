using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using OpenSix.App.Infrastructure;
using OpenSix.App.Services;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Imaging;
using Microsoft.Win32;

namespace OpenSix.App.Viewers;

/// <summary>Finds textures by name: embedded ones first, then dictionaries loaded on demand.</summary>
public sealed class TextureLookup(IEnumerable<(string Name, Func<byte[]> Load)> candidates,
    Func<byte[], TextureDictionary>? readDictionary = null)
{
    readonly Queue<(string Name, Func<byte[]> Load)> pending = new(candidates);
    readonly Dictionary<string, Texture> known = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<Texture, BitmapSource> bitmaps = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<Drawable, IReadOnlyList<TextureLookup>> componentTextures = new(ReferenceEqualityComparer.Instance);

    public void Add(TextureDictionary dictionary)
    {
        foreach (var t in dictionary.Textures)
            known.TryAdd(t.Name, t);
    }

    /// <summary>Adds a texture under a name of its own; one added under several is decoded once.</summary>
    internal void Add(string name, Texture texture) => known.TryAdd(name, texture);

    internal void AddExternal(TextureDictionary dictionary)
    {
        foreach (var texture in dictionary.Textures)
        {
            if (known.TryGetValue(texture.Name, out var existing))
                bitmaps.Remove(existing);
            known[texture.Name] = texture;
        }
    }

    internal void ReplaceCached(Texture original, Texture replacement)
    {
        bitmaps.Remove(original);
        if (known.TryGetValue(original.Name, out var cached) && ReferenceEquals(cached, original))
            known[original.Name] = replacement;
    }

    public BitmapSource? Find(string name) => Find(name, null, null);

    internal void PreloadDictionaries(CancellationToken cancellationToken)
    {
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LoadNextDictionary();
        }
        foreach (var linked in componentTextures.Values)
            foreach (var dictionary in linked)
                dictionary.PreloadDictionaries(cancellationToken);
    }

    internal void LinkComponent(Drawable component, IReadOnlyList<TextureLookup> dictionaries) =>
        componentTextures.Add(component, dictionaries);

    internal BitmapSource? FindComponent(string name, Drawable model, Drawable root)
    {
        if (componentTextures.TryGetValue(model, out var linked))
            foreach (var dictionary in linked)
                if (dictionary.Find(name, model.EmbeddedTextures, root.EmbeddedTextures) is { } bitmap)
                    return bitmap;
        return Find(name, model.EmbeddedTextures, root.EmbeddedTextures);
    }

    internal BitmapSource? Find(string name, TextureDictionary? modelTextures, TextureDictionary? parentTextures)
    {
        var texture = FindEmbedded(modelTextures, name) ?? FindEmbedded(parentTextures, name);
        while (texture == null && !known.TryGetValue(name, out texture) && pending.Count > 0)
            LoadNextDictionary();
        if (texture == null)
            return null;
        if (!bitmaps.TryGetValue(texture, out var bitmap))
        {
            // Display a mip level no bigger than 512 pixels to keep the viewer fast.
            int level = 0;
            while (level < texture.Levels - 1 && Math.Max(texture.Width, texture.Height) >> level > 512)
                level++;
            int w = Math.Max(1, texture.Width >> level), h = Math.Max(1, texture.Height >> level);
            bitmap = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, BcDecoder.DecodeToBgra(texture, level), w * 4);
            bitmap.Freeze();
            bitmaps.Add(texture, bitmap);
        }
        return bitmap;
    }

    void LoadNextDictionary()
    {
        var (_, load) = pending.Dequeue();
        try
        {
            byte[] data = load();
            Add(readDictionary == null ? TextureDictionary.Load(data) : readDictionary(data));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException)
        {
        }
    }

    static Texture? FindEmbedded(TextureDictionary? dictionary, string name) =>
        dictionary?.Textures.FirstOrDefault(texture => string.Equals(texture.Name, name, StringComparison.OrdinalIgnoreCase));
}

public partial class ModelViewerWindow : Window
{

    sealed class Entry(Drawable drawable) : ObservableObject
    {
        bool isShown;
        public Drawable Drawable { get; } = drawable;

        // Component peds name their drawable dictionary entries by body part, which says more than the shared file name.
        public string Title => PedComponents.Name(Drawable.DictionaryHash) is { } component ? component
            : string.IsNullOrEmpty(Drawable.Name) ? "(unnamed)" : Drawable.Name.Replace(".#dr", "").Replace(".#dd", "");
        public bool IsShown { get => isShown; set => Set(ref isShown, value); }
        public override string ToString() => Title;
    }

    TextureLookup textures;
    readonly AppSettings settings;
    readonly IvAnimationViewportPreferences? ivAnimationViewport;
    readonly bool placementPreview;
    readonly bool fragmentViewer;
    readonly bool legacyFragmentViewer;
    readonly XenonFragmentFile? xenonFragment;
    readonly bool particleViewer;
    readonly ViewportOverlays overlays;
    readonly ViewportCameraControls cameraControls;
    Entry[] entries;
    FragmentVisibility? fragmentVisibility;
    bool multipleRendering;
    bool damagedView;
    bool sceneReady;

    public ModelViewerWindow(string fileName, IReadOnlyList<Drawable> drawables, TextureLookup textures, AppSettings settings)
        : this(fileName, drawables, textures, settings, particleEffects: null)
    {
    }

    internal ModelViewerWindow(string fileName, IReadOnlyList<Drawable> drawables, TextureLookup textures, AppSettings settings,
        bool separateFragmentMain)
        : this(fileName, drawables, textures, settings, particleEffects: null, separateFragmentMain: separateFragmentMain)
    {
    }

    internal ModelViewerWindow(string fileName, IReadOnlyList<Drawable> drawables, TextureLookup textures, AppSettings settings,
        IvAnimationViewportPreferences animationViewport)
        : this(fileName, drawables, textures, settings, particleEffects: null, ivAnimationViewport: animationViewport)
    {
    }

    internal ModelViewerWindow(string fileName, ParticleEffectsFile particleEffects, AppSettings settings)
        : this(fileName, particleEffects.Drawables, new TextureLookup([]), settings, particleEffects)
    {
    }

    ModelViewerWindow(string fileName, IReadOnlyList<Drawable> drawables, TextureLookup textures, AppSettings settings,
        ParticleEffectsFile? particleEffects, CutscenePlayback? cutscenePlayback = null, TextureDictionary? sharedTextures = null,
        OrbisFragmentFile? orbisFragment = null, XenonFragmentFile? xenonFragment = null, bool separateFragmentMain = false,
        bool particleContainer = false, IvAnimationViewportPreferences? ivAnimationViewport = null,
        ViewportSettings? placementViewport = null, bool placementList = false)
    {
        this.textures = textures;
        this.settings = settings;
        this.ivAnimationViewport = ivAnimationViewport;
        placementPreview = placementViewport != null;
        this.cutscenePlayback = cutscenePlayback;
        string extension = Path.GetExtension(fileName);
        legacyFragmentViewer = extension.Equals(".wft", StringComparison.OrdinalIgnoreCase);
        this.xenonFragment = xenonFragment;
        xenonPhysicsLod = xenonFragment?.DefaultPhysicsLod;
        this.orbisFragment = orbisFragment;
        orbisPhysicsLod = orbisFragment?.PhysicsLods.FirstOrDefault();
        fragmentViewer = orbisFragment != null || legacyFragmentViewer || xenonFragment != null ||
            extension.Equals(".yft", StringComparison.OrdinalIgnoreCase) || extension.Equals(".xft", StringComparison.OrdinalIgnoreCase);
        particleViewer = particleEffects != null || particleContainer;
        entries = drawables.Select(drawable => new Entry(drawable)).ToArray();
        if (fragmentViewer && entries.FirstOrDefault() is { } fragment)
            fragmentVisibility = CreateFragmentVisibility(fragment.Drawable, xenonPhysicsLod, separateMain: separateFragmentMain);
        InitializeXenonCollisionView();
        InitializeComponent();
        bool freeCamera = placementPreview || (ivAnimationViewport?.FreeCamera ??
            (fragmentViewer ? settings.FragmentViewerFreeCamera : settings.DrawableViewerFreeCamera));
        cameraControls = new ViewportCameraControls(this, ViewportHost, Camera, CameraMode, freeCamera);
        cameraControls.ModeChanged += CameraModeChanged;
        cameraControls.HelpChanged += () =>
        {
            ViewportKeyboardHelp.Content = cameraControls.KeyboardHelp;
            MouseCameraHelp.Text = cameraControls.MouseHelp;
        };
        ViewportKeyboardHelp.ToolTip = ViewportCameraControls.Shortcuts;
        var viewport = placementViewport ?? ivAnimationViewport?.Viewport ??
            (fragmentViewer ? settings.FragmentViewport : settings.DrawableViewport);
        overlays = new ViewportOverlays(OverlayLayer) { LiveMeshOverlays = ivAnimationViewport != null };
        if (TryParseRgbColor(viewport.EdgeColor, out var edgeColor))
            overlays.SetEdgeColor(edgeColor);
        // OpenIV always lists the models beside the render, even when the file holds one.
        bool hasSidebar = placementList || drawables.Count != 0 || fragmentVisibility != null;
        var viewMenu = new ViewportMenu(this, DisplayMenu, settings, viewport, hasSidebar ? ListColumn : null);
        faceEdgesMenu = viewMenu.AddDisplayControls(viewport, overlays,
            value => HelpPage.Visibility = value ? Visibility.Visible : Visibility.Collapsed, startWithOverlaysHidden: placementPreview);
        var edgeColorItem = new MenuItem { Header = "Edge color…" };
        edgeColorItem.Click += (_, _) => ChangeEdgeColor(viewport);
        DisplayMenu.Items.Add(edgeColorItem);
        ApplyViewportSettings(settings);
        // OpenIV opens particle effects in its Model Viewer too.
        Title = $"{fileName} - OpenSix Model Viewer";
        if (particleViewer)
            ConfigureParticleEffects();
        if (particleEffects?.Textures is { Textures.Count: > 0 } embedded)
            textures.Add(embedded);
        if (sharedTextures != null)
            textures.Add(sharedTextures);
        foreach (var d in drawables)
            if (d.EmbeddedTextures != null)
                textures.Add(d.EmbeddedTextures);
        Drawables.ItemsSource = entries;
        if (!hasSidebar)
        {
            ListColumn.MinWidth = 0;
            ListColumn.Width = new GridLength(0);
            ListSplitter.Visibility = Visibility.Collapsed;
        }
        Lod.SelectedIndex = 0;
        Drawables.SelectedIndex = 0;
        ConfigureEmbeddedTextures(fileName, particleEffects?.Textures ?? sharedTextures);
        ConfigureVisibility(viewMenu);
        ConfigureCollisionInspection();
        InitializeHud(drawables.Any(drawable => drawable.EmbeddedTextures != null) || particleEffects?.Textures is { Textures.Count: > 0 }
            ? fileName : null);
        InitializeTransport();
        sceneReady = true;
        BuildScene(resetCamera: true);
    }

    internal void ApplyViewportSettings(AppSettings settings)
    {
        // OpenIV renders over a blue-grey gradient unless Options sets a custom color.
        ViewportHost.Background = settings.UseCustomModelBackground && TryParseRgbColor(settings.ModelBackgroundColor, out var custom)
            ? new SolidColorBrush(custom) : (Brush)FindResource("ViewportGradient");
        RenderOptions.SetEdgeMode(Viewport, settings.ModelAntialiasing ? EdgeMode.Unspecified : EdgeMode.Aliased);
        cameraControls.SetLayout(settings.ModelCameraLayout);
    }

    internal static bool TryParseRgbColor(string? value, out Color color)
    {
        var text = value.AsSpan().Trim();
        if (text.Length == 7 && text[0] == '#' &&
            uint.TryParse(text[1..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint rgb))
        {
            color = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            return true;
        }

        color = default;
        return false;
    }

    Entry? SelectedEntry => Drawables.SelectedItem as Entry;
    Drawable? Current => SelectedEntry?.Drawable;

    void ConfigureVisibility(ViewportMenu menu)
    {
        if (fragmentVisibility != null)
        {
            Drawables.Visibility = Visibility.Collapsed;
            FragmentParts.ItemsSource = fragmentVisibility.Roots;
            FragmentParts.Visibility = Visibility.Visible;
            VisibilityActions.Visibility = Visibility.Visible;
            if (fragmentVisibility.UsesBones)
            {
                HideDescendants.Visibility = Visibility.Visible;
                HideDescendants.IsChecked = fragmentVisibility.HideDescendants = settings.FragmentHideDescendants;
            }
            if (Current is { } drawable && (drawable.DamagedDrawable != null || drawable.DamagedParts.Count > 0 ||
                xenonFragment?.PhysicsLods.Any(level => level.DamagedParts.Count > 0 || level.Collisions.Any(collision => collision.Damaged)) == true ||
                orbisFragment?.PhysicsLods.Any(level => level.DamagedParts.Count > 0 || level.DamagedCollisions.Count > 0) == true))
            {
                var damage = new MenuItem { Header = "Damaged geometry", IsCheckable = true, IsChecked = damagedView };
                damage.Click += (_, _) =>
                {
                    damagedView = damage.IsChecked;
                    BuildScene(resetCamera: false);
                };
                DisplayMenu.Items.Add(damage);
            }
        }
        else if (entries.Length > 1 && cutscenePlayback != null)
        {
            ApplyMultipleRendering(true);
            foreach (var entry in entries)
                entry.IsShown = true;
        }
        else if (entries.Length > 1 && !particleViewer)
        {
            ApplyMultipleRendering(settings.DrawableMultipleRendering);
            menu.Add("Render multiple models", multipleRendering, Key.None, value =>
            {
                settings.DrawableMultipleRendering = value;
                ApplyMultipleRendering(value);
                BuildScene(resetCamera: !value);
            });
        }
    }

    void ApplyMultipleRendering(bool enabled)
    {
        multipleRendering = enabled;
        var initial = enabled ? SelectedEntry ?? entries.FirstOrDefault() : null;
        foreach (var entry in entries)
            entry.IsShown = ReferenceEquals(entry, initial);
        Drawables.ItemTemplate = (DataTemplate)Resources[enabled ? "DrawableVisibilityTemplate" : "DrawableNameTemplate"];
        VisibilityActions.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
    }

    void Visibility_Changed(object sender, RoutedEventArgs e) => BuildScene(resetCamera: false);

    void HideDescendants_Click(object sender, RoutedEventArgs e)
    {
        if (fragmentVisibility == null)
            return;
        fragmentVisibility.HideDescendants = settings.FragmentHideDescendants = HideDescendants.IsChecked == true;
        settings.Save();
        BuildScene(resetCamera: false);
    }

    void ShowAll_Click(object sender, RoutedEventArgs e) => SetAllVisible(true);
    void HideAll_Click(object sender, RoutedEventArgs e) => SetAllVisible(false);

    void SetAllVisible(bool visible)
    {
        if (fragmentVisibility != null)
            fragmentVisibility.SetAll(visible);
        else if (multipleRendering)
            foreach (var entry in entries)
                entry.IsShown = visible;
        BuildScene(resetCamera: false);
    }

    void ChangeEdgeColor(ViewportSettings viewport)
    {
        const string title = "Edge color";
        var initial = TryParseRgbColor(viewport.EdgeColor, out _) ? viewport.EdgeColor : "#000000";
        var input = Prompt.Show(this, title, "Enter an RGB color in #RRGGBB format.", initial);
        if (input == null)
            return;
        if (!TryParseRgbColor(input, out var color))
        {
            AppMessageBox.Show(this, "Enter six hexadecimal digits after #.", title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        viewport.EdgeColor = FormattableString.Invariant($"#{color.R:X2}{color.G:X2}{color.B:X2}");
        overlays.SetEdgeColor(color);
        settings.Save();
    }

    void ViewerLayout_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ListSplitter.Visibility == Visibility.Visible)
            ListColumn.MaxWidth = Math.Max(ListColumn.MinWidth, e.NewSize.Width - 145);
    }

    void Option_Changed(object sender, RoutedEventArgs e)
    {
        if (sceneReady && (!multipleRendering || sender != Drawables))
            BuildScene(resetCamera: sender == Drawables);
    }

    void BuildScene(bool resetCamera)
    {
        if (!sceneReady || Lod.SelectedIndex < 0)
            return;
        if (showIvFragmentCollisions)
        {
            ShowIvFragmentCollisions(resetCamera);
            return;
        }
        if (particleViewer && entries.Length == 0)
        {
            Status.Content = "This particle effects file has no embedded models.";
            return;
        }
        Entry[] visible = multipleRendering ? entries.Where(entry => entry.IsShown).ToArray()
            : SelectedEntry is { } selected ? [selected] : [];
        var group = new Model3DGroup();
        var boneVisibility = fragmentVisibility?.GetBoneVisibility() ?? [];
        posedEntries = entries;
        vehiclePose?.ClearGeometry();
        cutscenePlayback?.ClearGeometry();
        ivMaterialPlayback?.Clear();
        VehiclePose? animated = null;
        CutscenePose? cutActor = null;
        var target = group;
        Transport.IsEnabled = !damagedView && !waitingForCutsceneAudio;
        if (damagedView)
            Transport.Pause();
        bool anyBoneVisible = fragmentVisibility?.MainUsesSeparateToggle == true ||
            boneVisibility.Length == 0 || boneVisibility.Any(shown => shown);
        int triangles = 0, vertices = 0, skipped = 0, missingTextures = 0;
        int parts = 0;
        int requestedLod = Lod.SelectedIndex;
        int displayLod = requestedLod;
        foreach (var entry in visible)
        {
            var drawable = entry.Drawable;
            cutActor = cutscenePlayback?.ForModel(drawable);
            animated = damagedView ? null : cutActor?.SkeletonPose ?? vehiclePose;
            target = cutActor == null ? group : new Model3DGroup();
            bool keepMain = legacyFragmentViewer || orbisFragment != null || xenonFragment != null;
            var mainModel = damagedView ? drawable.DamagedDrawable ?? (keepMain ? drawable : null) : drawable;
            displayLod = mainModel == null ? requestedLod : ResolveLod(mainModel, requestedLod);
            if (mainModel != null && anyBoneVisible && cutActor?.Displays(drawable) != false)
                AddDrawable(mainModel, drawable, displayLod, null, isMain: true, partBone: -1);
            foreach (var part in VisibleFragmentParts(drawable))
            {
                if (fragmentVisibility?.Includes(part) == false || cutActor?.Displays(part.Drawable) == false)
                    continue;
                AddDrawable(part.Drawable, drawable, displayLod, ToMatrix3D(part.Transform), isMain: false, partBone: part.BoneIndex);
                parts++;
            }
            if (xenonFragment?.ClothPart is { } cloth && fragmentVisibility?.Includes(cloth) != false)
            {
                AddDrawable(cloth.Drawable, drawable, requestedLod, null, isMain: false, partBone: -1);
                parts++;
            }
            if (cutActor != null && target.Children.Count > 0)
            {
                if (cutActor.Transform != null)
                    target.Transform = cutActor.Transform;
                group.Children.Add(target);
            }
        }
        if (!damagedView && ivModelTransform != null)
            group.Transform = ivModelTransform;
        if (placementTransform != null)
            group.Transform = placementTransform;
        if (vehiclePoseActive)
        {
            double position = Transport.Position;
            if (!damagedView)
            {
                vehiclePose?.Apply((float)position);
                ivMaterialPlayback?.Apply(position);
            }
            cutscenePlayback?.Apply(position);
        }
        var displayed = ComposeCollisionView(group, out int collisionCount);
        ShowSceneGeometry(displayed);
        overlays.SetScene(displayed);
        if (resetCamera)
            FrameVisible();
        string description = visible.Length == 1 ? $"{visible[0].Title}   LOD {displayLod}"
            : $"{visible.Length:N0} models";
        Status.Content = description + (parts > 0 ? $" + {parts:N0} parts" : "") +
            $"   {vertices:N0} vertices   {triangles:N0} triangles" +
            (collisionCount >= 0 ? $"   {collisionCount:N0} collision {(collisionCount == 1 ? "bound" : "bounds")}" : "") +
            (missingTextures > 0 ? $"   {missingTextures} texture(s) not found" : "") + (skipped > 0 ? $"   {skipped} skipped" : "");
        ShowHudStatistics(triangles, vertices);

        void AddDrawable(Drawable source, Drawable root, int lod, Matrix3D? transform, bool isMain, int partBone)
        {
            var partGroup = new Model3DGroup();
            var shaders = source.Shaders.Count > 0 ? source.Shaders : root.Shaders;
            foreach (var geometry in source.Lods[ResolveLod(source, lod)])
            {
                if (isMain && fragmentVisibility?.Includes(geometry) == false)
                    continue;
                if (!geometry.LayoutMatchesStride())
                {
                    skipped++;
                    continue;
                }
                var positions = geometry.Positions();
                bool usesActorPose = isMain || animateIvActorComponents || cutActor?.Assembled == true;
                bool animateSkin = usesActorPose && animated != null && geometry.RigidBoneIndex == null && geometry.HasPackedBoneWeights;
                // Geometry skinned wholly to one bone (hair cards on the head) moves as a part of it: its vertices aren't sent again.
                int? skinBone = animateSkin ? animated!.RigidSkinBone(geometry, boneVisibility) : null;
                animateSkin &= skinBone == null;
                var bindPositions = animateSkin && boneVisibility.Length != 0 ? (System.Numerics.Vector3[])positions.Clone() : positions;
                var normals = geometry.Normals();
                if (isMain && geometry.RigidBoneIndex == null &&
                    !geometry.ApplyBoneVisibility(positions, boneVisibility, normals))
                    continue;
                var mesh = CreateMesh(geometry, positions, normals, out var uv);
                bool animatedUv = uv != null && !damagedView && ShowTextures.IsChecked == true && ReferenceEquals(shaders, root.Shaders) &&
                    (cutActor?.MaterialPlayback ?? ivMaterialPlayback)?.Attach(mesh, geometry.ShaderIndex, uv) == true;
                if (animateSkin)
                    animated!.AttachSkin(mesh, geometry, bindPositions, normals, boneVisibility);
                else if (!animatedUv)
                    mesh.Freeze();

                BitmapSource? bitmap = null;
                var shader = geometry.ShaderIndex < shaders.Count ? shaders[geometry.ShaderIndex] : null;
                if (ShowTextures.IsChecked == true && shader?.DiffuseTexture is { } textureName && mesh.TextureCoordinates.Count > 0)
                {
                    bitmap = cutActor?.Textures.FindComponent(textureName, source, root) ?? textures.FindComponent(textureName, source, root);
                    if (bitmap == null)
                        missingTextures++;
                }
                var material = CreateMaterial(bitmap);
                var model = new GeometryModel3D(mesh, material) { BackMaterial = material };
                if (skinBone is int skinnedBone)
                    animated!.AttachRigidSkin(model, skinnedBone);
                else if (usesActorPose && geometry.RigidBoneIndex is int bone)
                    animated?.AttachRigid(model, bone, Matrix3D.Identity);
                partGroup.Children.Add(model);
                triangles += geometry.Indices.Length / 3;
                vertices += geometry.VertexCount;
            }
            if (transform is { } matrix)
            {
                if (animated == null || !animated.AttachRigid(partGroup, partBone, matrix))
                    partGroup.Transform = new MatrixTransform3D(matrix);
            }
            if (partGroup.Children.Count > 0)
                target.Children.Add(partGroup);
        }
    }

    /// <summary>A geometry's texture coordinates and triangles as WPF draws them, frozen so that every mesh of it can share them.</summary>
    sealed record MeshParts(System.Numerics.Vector2[]? Uv, PointCollection? TextureCoordinates, Int32Collection TriangleIndices);

    // Rebuilding a scene (another model shown again, textures switched off and on) converts only positions and normals again.
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DrawableGeometry, MeshParts> meshParts = new();

    /// <summary>A geometry's mesh: the positions and normals given (posed or as stored), its first UV set and its triangles.</summary>
    internal static MeshGeometry3D CreateMesh(DrawableGeometry geometry, System.Numerics.Vector3[] positions, System.Numerics.Vector3[]? normals,
        out System.Numerics.Vector2[]? uv)
    {
        // Collections built from arrays copy them whole; built from sequences, they grow an item at a time.
        var points = new Point3D[positions.Length];
        for (int i = 0; i < points.Length; i++)
            points[i] = new Point3D(positions[i].X, positions[i].Y, positions[i].Z);
        var mesh = new MeshGeometry3D { Positions = new Point3DCollection(points) };
        if (normals != null)
        {
            var directions = new Vector3D[normals.Length];
            for (int i = 0; i < directions.Length; i++)
                directions[i] = new Vector3D(normals[i].X, normals[i].Y, normals[i].Z);
            mesh.Normals = new Vector3DCollection(directions);
        }
        var parts = meshParts.GetValue(geometry, CreateMeshParts);
        uv = parts.Uv;
        if (parts.TextureCoordinates != null)
            mesh.TextureCoordinates = parts.TextureCoordinates;
        mesh.TriangleIndices = parts.TriangleIndices;
        return mesh;
    }

    static MeshParts CreateMeshParts(DrawableGeometry geometry)
    {
        var uv = geometry.TexCoords();
        PointCollection? coordinates = null;
        if (uv != null)
        {
            var items = new Point[uv.Length];
            for (int i = 0; i < items.Length; i++)
                items[i] = new Point(uv[i].X, uv[i].Y);
            coordinates = new PointCollection(items);
            coordinates.Freeze();
        }
        var indices = new int[geometry.Indices.Length];
        for (int i = 0; i < indices.Length; i++)
            indices[i] = geometry.Indices[i];
        var triangles = new Int32Collection(indices);
        triangles.Freeze();
        return new MeshParts(uv, coordinates, triangles);
    }

    /// <summary>The frozen material of a mesh: its diffuse texture, or plain grey when it has none.</summary>
    internal static Material CreateMaterial(BitmapSource? bitmap)
    {
        Material material = new DiffuseMaterial(new SolidColorBrush(Color.FromRgb(0xC8, 0xC8, 0xC8)));
        if (bitmap != null)
        {
            // Tiled absolute brush so UVs outside 0..1 wrap like the game's samplers.
            var brush = new ImageBrush(bitmap) { ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, 1, 1), TileMode = TileMode.Tile };
            brush.Freeze();
            material = new DiffuseMaterial(brush);
        }
        material.Freeze();
        return material;
    }

    IEnumerable<DrawablePart> VisibleFragmentParts(Drawable drawable)
    {
        IReadOnlyList<DrawablePart> parts = orbisPhysicsLod?.Parts ?? xenonPhysicsLod?.Parts ?? drawable.Parts;
        IReadOnlyList<DrawablePart> damagedParts = orbisPhysicsLod?.DamagedParts ?? xenonPhysicsLod?.DamagedParts ?? drawable.DamagedParts;
        if (!damagedView)
            return parts;
        if (orbisFragment == null && xenonFragment == null)
            return damagedParts;

        // A damaged child replaces the intact drawable from the same physics child record.
        var damagedIndices = damagedParts.Select(part => part.SourceIndex).ToHashSet();
        return damagedParts.Concat(parts.Where(part => !damagedIndices.Contains(part.SourceIndex)))
            .OrderBy(part => part.SourceIndex);
    }

    internal static int ResolveLod(Drawable drawable, int lod)
    {
        while (lod > 0 && drawable.Lods[lod].Count == 0)
            lod--;
        return lod;
    }

    internal static Matrix3D ToMatrix3D(System.Numerics.Matrix4x4 m) =>
        new(m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44);

    void FrameVisible()
    {
        Point3D center;
        double radius;
        bool frameScene = multipleRendering || damagedView || showIvFragmentCollisions || placementTransform != null ||
            (drawableBounds != null && collisionView == CollisionView.Only) ||
            (xenonFragment != null && (collisionView != CollisionView.Hidden || xenonFragment.ClothPart != null));
        if (frameScene)
        {
            if ((cutsceneMeshes ?? Scene.Content) is not { } content || SceneBounds.Of(content) is not { IsEmpty: false } bounds)
                return;
            if (framePlacementRadar)
                bounds.Union(new Point3D(bounds.X + bounds.SizeX / 2, bounds.Y + bounds.SizeY / 2, 0));
            var size = new Vector3D(bounds.SizeX, bounds.SizeY, bounds.SizeZ);
            center = new Point3D(bounds.X, bounds.Y, bounds.Z) + size / 2;
            radius = size.Length / 2;
        }
        else if (Current is { } drawable)
        {
            var min = drawable.BoundsMin;
            var max = drawable.BoundsMax;
            var middle = (min + max) / 2;
            center = new Point3D(middle.X, middle.Y, middle.Z);
            radius = (max - min).Length() / 2;
        }
        else
            return;
        radius = Math.Max(0.1, radius);
        double halfAngle = Camera.FieldOfView * Math.PI / 360;
        if (frameScene && Viewport.ActualWidth > 0 && Viewport.ActualHeight > 0)
            halfAngle = Math.Atan(Math.Tan(halfAngle) * Math.Min(1, Viewport.ActualHeight / Viewport.ActualWidth));
        cameraControls.Frame(center, radius / (frameScene ? Math.Sin(halfAngle) : Math.Tan(halfAngle)) * 1.1);
    }

    void CameraModeChanged(bool freeCamera)
    {
        if (!freeCamera)
            FrameVisible();
        if (placementPreview)
            return;
        if (ivAnimationViewport != null)
            ivAnimationViewport.FreeCamera = freeCamera;
        else if (fragmentViewer)
            settings.FragmentViewerFreeCamera = freeCamera;
        else
            settings.DrawableViewerFreeCamera = freeCamera;
        settings.Save();
    }

    void ResetCamera_Click(object sender, RoutedEventArgs e) => FrameVisible();

    async void LoadTextures_Click(object sender, RoutedEventArgs e)
    {
        if (ivTextureFolder != null)
        {
            await BrowseIvLooseTextures();
            return;
        }
        var dialog = new OpenFileDialog { Filter = "Texture dictionary (*.ytd)|*.ytd", Multiselect = true };
        if (dialog.ShowDialog(this) != true)
            return;
        foreach (var file in dialog.FileNames)
        {
            try
            {
                textures.Add(TextureDictionary.Load(File.ReadAllBytes(file)));
                hudTextureNames.Add(Path.GetFileName(file));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException)
            {
                AppMessageBox.Show(this, $"{Path.GetFileName(file)}: {ex.Message}", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        BuildScene(resetCamera: false);
    }
}
