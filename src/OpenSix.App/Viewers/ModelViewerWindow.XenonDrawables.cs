using System.Windows.Controls;
using System.Windows.Media.Media3D;
using OpenSix.App.Services;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App.Viewers;

public partial class ModelViewerWindow
{
    XenonFragmentPhysicsLod? xenonPhysicsLod;
    MenuItem? xenonChildCollisionMenu;
    FragmentVisibility.Node? xenonClothRow;

    internal ModelViewerWindow(string fileName, XenonParticleEffectsFile file, AppSettings settings)
        : this(fileName, file.Drawables, new TextureLookup([]), settings, particleEffects: null, sharedTextures: file.Textures?.Dictionary)
    {
        InitializeConsoleDrawableViewer($"{fileName} - Xbox 360 Particle Effects", file.Issues);
    }

    internal ModelViewerWindow(string fileName, XenonFragmentFile file, TextureLookup textures, AppSettings settings)
        : this(fileName, [file.Drawable], textures, settings, particleEffects: null, xenonFragment: file)
    {
        InitializeConsoleDrawableViewer($"{fileName} - Xbox 360 Fragment Viewer", file.Issues);
        if (file.RootCollision is { } bound)
            AddXenonCollisionMenu("View root collision…", () => new SpatialViewerWindow(fileName, bound, settings)
            {
                Title = $"{fileName} - Xbox 360 Fragment Root Collision",
            });
        ConfigureXenonChildCollisions(fileName, file);
        ConfigureXenonPhysicsLods(fileName, file);
    }

    FragmentVisibility CreateFragmentVisibility(Drawable drawable, XenonFragmentPhysicsLod? level, bool separateMain = false)
    {
        var parts = level?.Parts.Concat(level.DamagedParts).Concat(level.Collisions.Select(collision => collision.Part))
            .Distinct<DrawablePart>(ReferenceEqualityComparer.Instance);
        var visibility = new FragmentVisibility(drawable, parts, separateMain: separateMain);
        if (xenonFragment?.ClothPart is { } cloth)
            visibility.AddStandalonePart(cloth, xenonClothRow ??= new FragmentVisibility.Node(cloth.BoneName));
        return visibility;
    }

    void ConfigureXenonPhysicsLods(string fileName, XenonFragmentFile file)
    {
        if (file.PhysicsLods.Count < 2 || xenonPhysicsLod == null || fragmentVisibility == null)
            return;
        int initial = xenonPhysicsLod.Number;
        var visibility = file.PhysicsLods.ToDictionary(level => level.Number, level => level.Number == initial
            ? fragmentVisibility : CreateFragmentVisibility(file.Drawable, level));
        AddPhysicsLodMenu(file.PhysicsLods.Select(level => level.Number), initial, number =>
        {
            var next = visibility[number];
            next.MainIsShown = fragmentVisibility.MainIsShown;
            next.HideDescendants = fragmentVisibility.HideDescendants;
            fragmentVisibility = next;
            xenonPhysicsLod = file.PhysicsLods.First(level => level.Number == number);
            FragmentParts.ItemsSource = next.Roots;
            UpdateXenonChildCollisionMenu(fileName);
            BuildScene(resetCamera: false);
        });
    }

    void InitializeXenonCollisionView()
    {
        if (xenonFragment is { ClothPart: null, ChildCollisions.Count: > 0, Drawable: var drawable } &&
            drawable.Lods.All(lod => lod.Count == 0) && drawable.Parts.Count == 0 && drawable.DamagedParts.Count == 0)
        {
            collisionView = CollisionView.Only;
            damagedView = xenonFragment.ChildCollisions.All(collision => collision.Damaged);
        }
    }

    void ConfigureXenonChildCollisions(string fileName, XenonFragmentFile file)
    {
        if (file.PhysicsLods.All(level => level.Collisions.Count == 0))
            return;
        AddCollisionMenu();
        xenonChildCollisionMenu = new MenuItem { Header = "Inspect child collision" };
        DisplayMenu.Items.Add(xenonChildCollisionMenu);
        UpdateXenonChildCollisionMenu(fileName);
    }

    void UpdateXenonChildCollisionMenu(string fileName)
    {
        if (xenonChildCollisionMenu == null || xenonPhysicsLod == null)
            return;
        xenonChildCollisionMenu.Items.Clear();
        xenonChildCollisionMenu.IsEnabled = xenonPhysicsLod.Collisions.Count != 0;
        foreach (var collision in xenonPhysicsLod.Collisions)
        {
            string label = $"{collision.Part.BoneName} · {(collision.Damaged ? "Damaged" : "Intact")}";
            var item = new MenuItem { Header = label };
            item.Click += (_, _) => new SpatialViewerWindow($"{fileName} · {label}", collision.Bound, settings) { Owner = this }.Show();
            xenonChildCollisionMenu.Items.Add(item);
        }
    }

    void AddVisibleXenonChildCollisions(XenonFragmentPhysicsLod level, Model3DGroup bounds, bool overlay)
    {
        foreach (var collision in level.Collisions)
            if (collision.Damaged == damagedView && fragmentVisibility?.Includes(collision.Part) != false)
                bounds.Children.Add(CollisionGeometry(collision.Bound, collision.Transform, overlay));
    }

    internal ModelViewerWindow(string fileName, XenonDrawableFile file, TextureLookup textures, AppSettings settings)
        : this(fileName, file.Drawables, textures, settings)
    {
        InitializeConsoleDrawableViewer($"{fileName} - Xbox 360 Model Viewer", [.. file.Issues, .. file.Collision.Issues]);
        if (file.Collision.Entries.Count > 0)
            AddXenonCollisionMenu("View collision bounds…", () => SpatialViewerWindow.CreateXenonDrawableCollision(fileName, file.Collision, settings));
    }

    void AddXenonCollisionMenu(string header, Func<SpatialViewerWindow> createViewer)
    {
        var collision = new MenuItem { Header = header };
        collision.Click += (_, _) =>
        {
            var viewer = createViewer();
            viewer.Owner = this;
            viewer.Show();
        };
        DisplayMenu.Items.Add(collision);
    }
}
