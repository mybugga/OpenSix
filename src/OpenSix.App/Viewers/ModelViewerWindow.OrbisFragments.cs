using System.Windows.Controls;
using OpenSix.App.Services;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App.Viewers;

public partial class ModelViewerWindow
{
    readonly OrbisFragmentFile? orbisFragment;
    OrbisFragmentPhysicsLod? orbisPhysicsLod;

    internal ModelViewerWindow(string fileName, OrbisFragmentFile file, TextureLookup textures, AppSettings settings)
        : this(fileName, [file.Drawable], textures, settings, particleEffects: null, orbisFragment: file)
    {
        InitializeConsoleDrawableViewer($"{fileName} - PlayStation 4 Fragment Viewer", file.Issues);
        ConfigureOrbisPhysicsLods(file);
        ConfigureOrbisCollisionView(file);
    }

    void ConfigureOrbisPhysicsLods(OrbisFragmentFile file)
    {
        if (file.PhysicsLods.Count < 2 || orbisPhysicsLod == null || fragmentVisibility == null)
            return;
        var initial = orbisPhysicsLod.Number;
        var visibility = file.PhysicsLods.ToDictionary(level => level.Number, level => level.Number == initial
            ? fragmentVisibility : new FragmentVisibility(file.Drawable, level.Parts.Concat(level.DamagedParts), level.Groups));
        AddPhysicsLodMenu(file.PhysicsLods.Select(level => level.Number), initial, number =>
        {
            var next = visibility[number];
            next.MainIsShown = fragmentVisibility.MainIsShown;
            fragmentVisibility = next;
            orbisPhysicsLod = file.PhysicsLods.First(level => level.Number == number);
            FragmentParts.ItemsSource = next.Roots;
            BuildScene(resetCamera: false);
        });
    }

    void AddPhysicsLodMenu(IEnumerable<int> numbers, int selected, Action<int> select)
    {
        var menu = new MenuItem { Header = "Physics LOD" };
        foreach (int number in numbers)
        {
            var option = new MenuItem { Header = $"Physics LOD {number}", IsCheckable = true, IsChecked = number == selected };
            option.Click += (_, _) =>
            {
                if (number != selected)
                {
                    select(number);
                    selected = number;
                }
                foreach (var choice in menu.Items.OfType<MenuItem>())
                    choice.IsChecked = choice == option;
            };
            menu.Items.Add(option);
        }
        DisplayMenu.Items.Add(menu);
    }
}
