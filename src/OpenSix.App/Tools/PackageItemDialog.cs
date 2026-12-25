using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using OpenSix.App.Services;
using OpenSix.Core.Formats.Gta6.Packages;
using OpenSix.Core.Formats.Gta6.Port;

namespace OpenSix.App.Tools;

/// <summary>An item of the package builder: the manifest item, and the file on disk behind each package file it names.</summary>
sealed record PackageBuilderItem(Gta6ModPackageItem Item, IReadOnlyDictionary<string, string> Sources)
{
    /// <summary>What the builder calls its type: clothes are a type of their own there.</summary>
    public string Kind => Item is Gta6PackagePedItem { Clothes: true } ? PackageItemDialog.Clothes : Item.Type;
    public string Type => InterfaceLocalization.Text($"Ui.PackageBuilder.Type.{Kind}");
    public string Label => Gta6PackageItemLabels.Label(Item, null);
    public string Files => string.Join(", ", Item.PackageFiles().Select(Path.GetFileName));
}

/// <summary>
/// Adds or edits one package builder item: a form of the item type's fields, each empty one showing an example, with the
/// item's own problems (<see cref="Gta6ModPackageItem.Problems"/>) shown before it can be kept.
/// </summary>
sealed class PackageItemDialog : Window
{
    public const string Clothes = "clothes";

    /// <summary>The item types the builder adds, in the order of its Add menu.</summary>
    public static readonly string[] Types = ["ped", Clothes, "vehicle", "prop", "weapon", "replace", "texture", "animation", "particles", "asi"];

    readonly Grid form = new();
    readonly TextBlock problems = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
    Func<PackageBuilderItem?>? build;

    PackageItemDialog(Window owner, string type, bool adding)
    {
        Owner = owner;
        Title = string.Format(CultureInfo.CurrentUICulture, InterfaceLocalization.Text(adding ? "Ui.PackageBuilder.AddTitle" : "Ui.PackageBuilder.EditTitle"),
            InterfaceLocalization.Text($"Ui.PackageBuilder.Type.{type}"));
        Width = 620;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontFamily = owner.FontFamily;
        FontSize = owner.FontSize;
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/OpenSix.App;component/Tools/ToolStyles.xaml", UriKind.Relative) });
        SetResourceReference(BackgroundProperty, "AppSurfaceBrush");
        SetResourceReference(ForegroundProperty, "AppTextBrush");
        problems.SetResourceReference(TextBlock.ForegroundProperty, "AppErrorTextBrush");
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
        form.ColumnDefinitions.Add(new ColumnDefinition());
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var ok = new Button { Content = InterfaceLocalization.Text("Ui.Common.OK"), Width = 76, Height = 25, IsDefault = true };
        var cancel = new Button { Content = InterfaceLocalization.Text("Ui.Common.Cancel"), Width = 76, Height = 25, Margin = new Thickness(6, 0, 0, 0), IsCancel = true };
        ok.Click += (_, _) => Accept();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 8, 0), Children = { ok, cancel } };
        var hint = new TextBlock { Text = InterfaceLocalization.Text($"Ui.PackageBuilder.About.{type}"), Style = (Style)FindResource("Hint"), Margin = new Thickness(0) };
        var body = new StackPanel { Margin = new Thickness(12, 10, 12, 12), Children = { hint, form, problems } };
        var root = new DockPanel();
        var footer = DialogFooter.Create(buttons);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(body);
        Content = root;
    }

    /// <summary>
    /// Asks for an item of <paramref name="type"/> (or changes <paramref name="old"/>); null when cancelled.
    /// <paramref name="packagePath"/> names a picked file inside the package, given the paths the item has taken already.
    /// </summary>
    public static PackageBuilderItem? Edit(Window owner, string type, PackageBuilderItem? old,
        Func<string, IReadOnlyDictionary<string, string>, string> packagePath)
    {
        var dialog = new PackageItemDialog(owner, type, old == null);
        string? Source(string? file) => file != null && old?.Sources.TryGetValue(file, out var source) == true ? source : null;
        // The item, given each picked file's path in the package.
        PackageBuilderItem Make(Func<Func<string, string>, Gta6ModPackageItem> item, params string[] files)
        {
            var sources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string file in files.Distinct(StringComparer.OrdinalIgnoreCase))
                sources[packagePath(file, sources)] = file;
            var paths = sources.ToDictionary(pair => pair.Value, pair => pair.Key, StringComparer.OrdinalIgnoreCase);
            return new PackageBuilderItem(item(file => paths[file]), sources);
        }
        static string Clean(TextBox box) => box.Text.Trim().Replace('\\', '/');
        switch (type)
        {
            case "ped":
                PackItem("Ped", "PedFile", Gta6ModelPack.Extension, (old?.Item as Gta6PackagePedItem)?.File, name => new Gta6PackagePedItem(name));
                break;
            case Clothes:
                PackItem("Clothes", "ClothesFile", Gta6ModelPack.Extension, (old?.Item as Gta6PackagePedItem)?.File, name => new Gta6PackagePedItem(name, true));
                break;
            case "prop":
                PackItem("Props", "PropFile", Gta6ObjectPack.Extension, (old?.Item as Gta6PackagePropItem)?.File, name => new Gta6PackagePropItem(name));
                break;
            case "weapon":
                PackItem("Weapon", "WeaponFile", Gta6WeaponPack.Extension, (old?.Item as Gta6PackageWeaponItem)?.File, name => new Gta6PackageWeaponItem(name));
                break;
            case "vehicle":
            {
                var item = old?.Item as Gta6PackageVehicleItem;
                var file = dialog.FileField("Vehicle", "VehicleFile", $"Vehicle pack (*{Gta6VehiclePackManifest.Extension})|*{Gta6VehiclePackManifest.Extension}", Source(item?.File));
                var redirect = dialog.ChoiceField("DonorRedirect", ["RedirectKeep", "RedirectYes", "RedirectNo"], item?.DonorRedirect switch { true => 1, false => 2, _ => 0 });
                dialog.build = () => dialog.Files(file) is not [var path] ? null
                    : Make(name => new Gta6PackageVehicleItem(name(path), redirect.SelectedIndex switch { 1 => true, 2 => false, _ => null }), path);
                break;
            }
            case "replace":
            {
                var item = old?.Item as Gta6PackageReplaceItem;
                var archive = dialog.TextField("Archive", "ArchiveExample", item?.Archive);
                var entry = dialog.TextField("Entry", "EntryExample", item?.Path);
                var file = dialog.FileField("File", "ReplaceFile", "All files (*.*)|*.*", Source(item?.File));
                var flags = dialog.TextField("Flags", "FlagsOptional", item?.Flags is { } f ? $"0x{f:X}" : null);
                dialog.build = () => dialog.Files(file) is not [var path] || !dialog.Flags(flags, optional: true, out ulong? value) ? null
                    : Make(name => new Gta6PackageReplaceItem(archive.Text.Trim(), Clean(entry), name(path), value), path);
                break;
            }
            case "texture":
            {
                var item = old?.Item as Gta6PackageTextureItem;
                var pack = dialog.TextField("TexturePack", "TexturePackExample", item?.Pack);
                var texture = dialog.TextField("Texture", "TextureExample", item?.Texture);
                var file = dialog.FileField("Image", "ImageFile", "Images (*.png;*.dds;*.tga)|*.png;*.dds;*.tga", Source(item?.File));
                dialog.build = () => dialog.Files(file) is not [var path] ? null
                    : Make(name => new Gta6PackageTextureItem(Clean(pack), texture.Text.Trim(), name(path)), path);
                break;
            }
            case "animation":
            {
                var item = old?.Item as Gta6PackageAnimationItem;
                var file = dialog.FileField("Dictionary", "DictionaryFile", "Built dictionaries (*.zcd)|*.zcd|All files (*.*)|*.*", Source(item?.File));
                var dictionary = dialog.TextField("DictionaryName", "DictionaryNameExample", item?.Dictionary);
                var flags = dialog.TextField("Flags", "AnimationFlagsExample", item?.Flags is { } f and > 0 ? f.ToString(CultureInfo.InvariantCulture) : null);
                var clips = dialog.LinesField("Clips", "ClipsExample", item?.Clips == null ? null : string.Join(Environment.NewLine, item.Clips.Select(c => $"{c.Clip} = {c.Label}")));
                var scene = dialog.FileField("Scene", "SceneOptional", "Scene files (*.txt)|*.txt", Source(item?.Scene));
                var nested = dialog.TextField("ClipArchive", "ClipArchiveOptional", item?.Archive);
                dialog.build = () =>
                {
                    if (dialog.Files(file) is not [var path] || dialog.Files(scene, optional: true) is not { } scenes || !dialog.Flags(flags, optional: false, out ulong? value))
                        return null;
                    var list = Lines(clips).Select(line => line.Split('=', 2, StringSplitOptions.TrimEntries))
                        .Select(parts => new Gta6PackageClip(parts[0], parts.Length > 1 ? parts[1] : "")).ToList();
                    return Make(name => new Gta6PackageAnimationItem(dictionary.Text.Trim(), name(path), value ?? 0, list,
                        string.IsNullOrWhiteSpace(nested.Text) ? null : Clean(nested), scenes is [var together] ? name(together) : null), [path, .. scenes]);
                };
                break;
            }
            case "particles":
            {
                var item = old?.Item as Gta6PackageParticlesItem;
                var file = dialog.FileField("Dictionary", "ParticlesFile", "Particle dictionaries (*.zpt)|*.zpt", Source(item?.File));
                var dictionary = dialog.TextField("DictionaryName", "ParticlesNameExample", item?.Dictionary);
                var flags = dialog.TextField("Flags", "ParticlesFlagsExample", item?.Flags is { } f and > 0 ? $"0x{f:X}" : null);
                var label = dialog.TextField("Label", "LabelOptional", item?.Label);
                dialog.build = () => dialog.Files(file) is not [var path] || !dialog.Flags(flags, optional: false, out ulong? value) ? null
                    : Make(name => new Gta6PackageParticlesItem(dictionary.Text.Trim(), name(path), value ?? 0,
                        string.IsNullOrWhiteSpace(label.Text) ? null : label.Text.Trim()), path);
                break;
            }
            case "asi":
            {
                var item = old?.Item as Gta6PackageAsiItem;
                var file = dialog.FileField("Asi", "AsiFile", "ASI plugins (*.asi)|*.asi", Source(item?.File));
                var extras = dialog.FilesField("Extras", "ExtrasExample", "All files (*.*)|*.*", item?.Extras?.Select(Source).OfType<string>());
                dialog.build = () => dialog.Files(file) is not [var path] || dialog.Files(extras, optional: true) is not { } more ? null
                    : Make(name => new Gta6PackageAsiItem(name(path), more.Count == 0 ? null : [.. more.Select(name)]), [path, .. more]);
                break;
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(type));
        }
        return dialog.ShowDialog() == true ? dialog.Result : null;

        // An item that is a pack and nothing else.
        void PackItem(string label, string hint, string extension, string? pack, Func<string, Gta6ModPackageItem> item)
        {
            var file = dialog.FileField(label, hint, $"{Text($"Ui.PackageBuilder.Field.{label}")} (*{extension})|*{extension}", Source(pack));
            dialog.build = () => dialog.Files(file) is not [var path] ? null : Make(name => item(name(path)), path);
        }
    }

    PackageBuilderItem? Result { get; set; }

    void Accept()
    {
        problems.Visibility = Visibility.Collapsed;
        if (build?.Invoke() is not { } result)
            return;
        var found = result.Item.Problems().ToList();
        if (found.Count > 0)
        {
            Say(string.Join(Environment.NewLine, found.Select(problem => "•  " + char.ToUpper(problem[0], CultureInfo.CurrentCulture) + problem[1..] + ".")));
            return;
        }
        Result = result;
        DialogResult = true;
    }

    void Say(string text)
    {
        problems.Text = text;
        problems.Visibility = Visibility.Visible;
    }

    static string Text(string key) => InterfaceLocalization.Text(key);

    int AddRow(string label)
    {
        form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        int row = form.RowDefinitions.Count - 1;
        var caption = new TextBlock { Text = Text($"Ui.PackageBuilder.Field.{label}"), Style = (Style)FindResource("FieldLabel"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 9, 8, 0) };
        Grid.SetRow(caption, row);
        form.Children.Add(caption);
        return row;
    }

    T Place<T>(T control, int row, int column, int span = 1) where T : UIElement
    {
        Grid.SetRow(control, row);
        Grid.SetColumn(control, column);
        Grid.SetColumnSpan(control, span);
        form.Children.Add(control);
        return control;
    }

    TextBox Box(string hint, string? value, int row, int span)
    {
        var box = new TextBox { Text = value ?? "", Style = (Style)FindResource("Field"), VerticalContentAlignment = VerticalAlignment.Center };
        FieldHint.SetText(box, Text($"Ui.PackageBuilder.Hint.{hint}"));
        return Place(box, row, 1, span);
    }

    TextBox TextField(string label, string hint, string? value) => Box(hint, value, AddRow(label), 2);

    TextBox FileField(string label, string hint, string filter, string? value)
    {
        int row = AddRow(label);
        var box = Box(hint, value, row, 1);
        var browse = Place(new Button { Content = "...", Width = 26, Height = 22, Margin = new Thickness(4, 6, 0, 0), VerticalAlignment = VerticalAlignment.Top }, row, 2);
        browse.Click += (_, _) =>
        {
            var pick = new OpenFileDialog { Filter = filter, FileName = File.Exists(box.Text) ? box.Text : "" };
            if (pick.ShowDialog(this) == true)
                box.Text = pick.FileName;
        };
        return box;
    }

    TextBox LinesField(string label, string hint, string? value)
    {
        var box = Box(hint, value, AddRow(label), 2);
        box.Height = 70;
        box.AcceptsReturn = true;
        box.TextWrapping = TextWrapping.NoWrap;
        box.VerticalContentAlignment = VerticalAlignment.Top;
        box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        return box;
    }

    TextBox FilesField(string label, string hint, string filter, IEnumerable<string>? value)
    {
        int row = AddRow(label);
        var box = Box(hint, value == null ? null : string.Join(Environment.NewLine, value), row, 1);
        box.Height = 54;
        box.AcceptsReturn = true;
        box.TextWrapping = TextWrapping.NoWrap;
        box.VerticalContentAlignment = VerticalAlignment.Top;
        box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        var browse = Place(new Button { Content = "...", Width = 26, Height = 22, Margin = new Thickness(4, 6, 0, 0), VerticalAlignment = VerticalAlignment.Top }, row, 2);
        browse.Click += (_, _) =>
        {
            var pick = new OpenFileDialog { Filter = filter, Multiselect = true };
            if (pick.ShowDialog(this) == true)
                box.Text = string.Join(Environment.NewLine, Lines(box).Concat(pick.FileNames).Distinct(StringComparer.OrdinalIgnoreCase));
        };
        return box;
    }

    ComboBox ChoiceField(string label, string[] options, int selected)
    {
        var combo = Place(new ComboBox { Style = (Style)FindResource("FieldCombo"), SelectedIndex = -1 }, AddRow(label), 1, 2);
        foreach (string option in options)
            combo.Items.Add(Text($"Ui.PackageBuilder.Choice.{option}"));
        combo.SelectedIndex = selected;
        return combo;
    }

    static IEnumerable<string> Lines(TextBox box) => box.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    // The files a field names, each one there; null (after saying why) when one is missing or a required one isn't given.
    List<string>? Files(TextBox box, bool optional = false)
    {
        var files = Lines(box).Select(line => line.Trim('"')).ToList();
        if (files.Count == 0 && !optional)
        {
            Say(Text("Ui.PackageBuilder.NoFile"));
            return null;
        }
        if (files.FirstOrDefault(file => !File.Exists(file)) is { } missing)
        {
            Say(string.Format(CultureInfo.CurrentUICulture, Text("Ui.PackageBuilder.MissingFile"), missing));
            return null;
        }
        return files.Select(Path.GetFullPath).ToList();
    }

    // Page flags as decimal or 0x hex.
    bool Flags(TextBox box, bool optional, out ulong? value)
    {
        string text = box.Text.Trim();
        value = null;
        if (text.Length == 0)
        {
            if (optional)
                return true;
            Say(Text("Ui.PackageBuilder.NoFlags"));
            return false;
        }
        bool hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        if (ulong.TryParse(hex ? text[2..] : text, hex ? NumberStyles.HexNumber : NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong parsed))
        {
            value = parsed;
            return true;
        }
        Say(string.Format(CultureInfo.CurrentUICulture, Text("Ui.PackageBuilder.BadFlags"), text));
        return false;
    }
}
