using System.Text.RegularExpressions;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Crypto;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>Where a port is made for: the game, its mods folder, and the keys of both games.</summary>
public sealed record Gta6PortPlace(string Game, string Mods, Rpf9Keys Keys, GtaVKeys? GtavKeys);

/// <summary>How an option is chosen in a window.</summary>
public enum Gta6PortInput
{
    /// <summary>Typed.</summary>
    Text,
    /// <summary>One of its values, or none.</summary>
    Choice,
    /// <summary>One of its values, or typed.</summary>
    Suggestion,
    /// <summary>On or off.</summary>
    Flag,
    /// <summary>One of several flags, or none.</summary>
    OneFlag,
    /// <summary>A folder.</summary>
    Folder,
    /// <summary>A file of one of its values, which are extensions.</summary>
    File,
}

/// <summary>An option of a port, by the name the command line has for it (without the dashes).</summary>
/// <param name="Values">What it can be: values, or for <see cref="Gta6PortInput.OneFlag"/> the flags.</param>
public sealed record Gta6PortField(string Option, Gta6PortInput Input, params string[] Values)
{
    /// <summary>For people who know the porter: a window shows it only when asked for more options.</summary>
    public bool More { get; init; }

    /// <summary>Whether this field sets an option of the command line.</summary>
    public bool Sets(string option) => Input == Gta6PortInput.OneFlag ? Values.Contains(option) : Option == option;
}

/// <summary>Something a mod holds that can be ported by itself.</summary>
public sealed record Gta6PortItem(string Name, string What);

/// <summary>Something installed: its name, what it is, and the mod it came from (empty when that isn't kept).</summary>
/// <param name="Uses">What the game's console calls it: one name, or one for each colour of clothes. None when it takes the place of something of the game's.</param>
public sealed record Gta6PortedItem(string Name, string What, string From, IReadOnlyList<string> Uses)
{
    // What screen readers call its row.
    public override string ToString() => Name;
}

/// <summary>What a trial port came to.</summary>
/// <param name="Lines">What the porter said.</param>
/// <param name="Plan">What installing it copies first, or why it can't be installed; what is only detail is on further lines.</param>
/// <param name="Pack">The pack made, for the kinds that have one.</param>
public sealed record Gta6PortResult(IReadOnlyList<string> Lines, string Plan, string? Pack)
{
    public string Cost => Plan.Split('\n')[0];

    public IReadOnlyList<string> CostDetails => Plan.Split('\n')[1..];
}

/// <summary>A mod and what is chosen for its port: options by their command line names, flags with an empty value.</summary>
public sealed class Gta6PortSetup(string source, IReadOnlyDictionary<string, string> options)
{
    public string Source => source;

    public string? this[string option] => options.GetValueOrDefault(option);

    public bool Has(string option) => options.ContainsKey(option);

    /// <summary>The same for the same source and options, whatever order they were chosen in.</summary>
    public string Choices { get; } = string.Join('\n', options.OrderBy(o => o.Key, StringComparer.Ordinal).Select(o => $"{o.Key}={o.Value}").Prepend(source));

    /// <summary>The source's files as they are now, by size and time: another text when one has changed.</summary>
    public string Files()
    {
        var files = Directory.Exists(source) ? Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories)
            : File.Exists(source) ? LooseFiles(source) : [];
        return string.Join('\n', files.Order(StringComparer.Ordinal).Select(file => new FileInfo(file)).Select(file => $"{file.FullName}|{file.Length}|{file.LastWriteTimeUtc.Ticks}"));
    }

    // A loose model is read with what lies beside it: its textures, collision and skeleton, the last also from the folder above.
    static IEnumerable<string> LooseFiles(string file)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(file))!;
        return !Path.GetExtension(file).StartsWith(".y", StringComparison.OrdinalIgnoreCase) ? [file]
            : [.. Directory.EnumerateFiles(folder, "*.y*"), .. Path.GetDirectoryName(folder) is { } above ? Directory.EnumerateFiles(above, "*.yft") : []];
    }
}

/// <summary>
/// A kind of GTA V mod as a port window shows it: what is in a mod, the options, a trial port, installing, what is installed
/// and taking it out. Each calls its porter as the command line does, with the options of the same names.
/// </summary>
public abstract partial class Gta6PortKind
{
    public static readonly Gta6PortKind Clothing = new ClothingKind(), Weapon = new WeaponKind(), Object = new ObjectKind();

    public static IReadOnlyList<Gta6PortKind> All { get; } = [Clothing, Weapon, Object];

    /// <summary>The kind's name in the interface texts' keys.</summary>
    public abstract string Id { get; }

    /// <summary>Its command (<c>clothing-port</c>).</summary>
    public abstract string Command { get; }

    /// <summary>The option that takes only some of what a mod holds, and whether it takes several.</summary>
    public abstract (string Option, bool Several) Pick { get; }

    public abstract IReadOnlyList<Gta6PortField> Fields { get; }

    /// <summary>The kinds of files a mod can be, besides a folder.</summary>
    public abstract IReadOnlyList<string> Extensions { get; }

    /// <summary>What a mod holds; what is odd about it goes to <paramref name="notes"/>.</summary>
    public abstract IReadOnlyList<Gta6PortItem> Find(Gta6PortSetup setup, Gta6PortPlace place, List<string> notes);

    /// <summary>The name a port gets when none is given; null when each thing keeps its own.</summary>
    public virtual string? SuggestedName(string source) => null;

    /// <summary>Whether the alpha of its textures is how see-through they are.</summary>
    public virtual bool AlphaShows => true;

    /// <summary>
    /// Makes the port without changing the game or its mods folder. A <paramref name="watch"/> is told of each model's steps
    /// and stops the port by throwing <see cref="OperationCanceledException"/>.
    /// </summary>
    public abstract Gta6PortResult Port(Gta6PortSetup setup, Gta6PortPlace place, Action<Gta6PortStage>? watch = null);

    /// <summary>Installs what <see cref="Port"/> made: its pack, or for a kind without packs the same port again, into the mods folder.</summary>
    public abstract IReadOnlyList<string> Install(Gta6PortSetup setup, Gta6PortResult ported, Gta6PortPlace place,
        IProgress<Gta6ImportProgress>? progress = null, CancellationToken cancellation = default);

    /// <summary>
    /// Makes the pack of what was ported, to share or to put into a mod package: <paramref name="file"/>. One with something of
    /// GTA V's own in it is ported again without that. Gives what the porter said, when it did.
    /// </summary>
    public abstract IReadOnlyList<string> MakePack(Gta6PortSetup setup, Gta6PortResult ported, Gta6PortPlace place, string file, Action<Gta6PortStage>? watch = null);

    public abstract string PackExtension { get; }

    public abstract IReadOnlyList<Gta6PortedItem> Installed(string modsFolder);

    /// <summary>What is installed from the setup's mod.</summary>
    public virtual IReadOnlyList<Gta6PortedItem> InstalledFrom(Gta6PortSetup setup, string modsFolder) =>
        [.. Installed(modsFolder).Where(item => item.From == Path.GetFileName(Path.TrimEndingDirectorySeparator(setup.Source)))];

    public abstract IReadOnlyList<string> Uninstall(string name, Gta6PortPlace place, IProgress<Gta6ImportProgress>? progress = null, CancellationToken cancellation = default);

    /// <summary>Whether installing and uninstalling can be cancelled on the way, with everything left as it was.</summary>
    public virtual bool Cancellable(string modsFolder) => false;

    [GeneratedRegex(@" \(pack-uninstall [^)]*\)")]
    private static partial Regex UninstallCommand();

    [GeneratedRegex("--(?<option>[a-z][a-z-]*)")]
    private static partial Regex OptionName();

    /// <summary>A porter's line for a window: options go by what <paramref name="label"/> calls them, null leaves one as it is.</summary>
    public static string Plain(string line, Func<string, string?> label) => OptionName().Replace(UninstallCommand().Replace(line, ""),
        option => label(option.Groups["option"].Value) is { } text ? $"“{text}”" : option.Value);

    /// <summary>
    /// Whether a porter's line is one to act on or to know before installing (what an option decides, what was guessed or is
    /// missing), not one of the measurements it also gives. What only decides one of the <see cref="Gta6PortField.More"/>
    /// options isn't.
    /// </summary>
    public bool Matters(string line) => OptionName().Matches(line).Any(option => !Fields.Any(field => field.More && field.Sets(option.Groups["option"].Value)))
        || Telling.Any(words => line.Contains(words, StringComparison.OrdinalIgnoreCase));

    static readonly string[] Telling = ["look at this", "left out", "not ported", "not carried over", "warning", "keeps its donor's look", "no model", "stays where it is", "replace mod", "taken for", "can't share"];

    static T InScratch<T>(Func<string, T> work)
    {
        string folder = Directory.CreateTempSubdirectory("opensix-port-").FullName;
        try
        {
            return work(folder);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    static string Count(int number, string one) => $"{number} {one}{(number == 1 ? "" : "s")}";

    /// <summary>A port of a kind without packs: made in a folder that is thrown away. Its porter's last line is what installing it copies.</summary>
    static Gta6PortResult Trial(Func<string, IReadOnlyList<string>> port)
    {
        var lines = InScratch(port);
        return new([.. lines.SkipLast(1)], lines[^1], null);
    }

    internal sealed class ClothingKind : Gta6PortKind
    {
        public override string Id => "Clothing";
        public override string Command => "clothing-port";
        public override (string, bool) Pick => ("only", true);
        public override IReadOnlyList<string> Extensions { get; } = [".zip", ".rar", ".7z", ".oiv", ".rpf", ".ydd"];
        public override bool Cancellable(string modsFolder) => Gta6AddonInstaller.ChangesClothesBeside(modsFolder);

        public override IReadOnlyList<Gta6PortField> Fields { get; } =
        [
            new("name", Gta6PortInput.Text),
            new("label", Gta6PortInput.Text),
            new("for", Gta6PortInput.Choice, "jason", "lucia"),
            new("as", Gta6PortInput.Choice, [.. Gta6ClothingPort.Kinds]),
            new("replace", Gta6PortInput.Suggestion, "worn"),
            new("keep-skin", Gta6PortInput.Flag),
            new("donor", Gta6PortInput.Text) { More = true },
            new("donor-masks", Gta6PortInput.OneFlag, "donor-masks", "no-donor-masks") { More = true },
        ];

        public override string? SuggestedName(string source) => Gta6ClothingPort.PackName(source);

        public override IReadOnlyList<Gta6PortItem> Find(Gta6PortSetup setup, Gta6PortPlace place, List<string> notes) => InScratch(folder =>
            (IReadOnlyList<Gta6PortItem>)[.. Gta6ClothingSource.Read(setup.Source, folder, place.GtavKeys, notes).GroupBy(garment => garment.Name, StringComparer.OrdinalIgnoreCase)
                .Select(same => new Gta6PortItem(same.Key, (same.Count() > 1 ? Count(same.Count(), "garment") + ", " : "") + Count(same.Sum(garment => garment.Colours.Count), "colour")))]);

        public static Gta6ClothingOptions Options(Gta6PortSetup setup) => new()
        {
            Name = Gta6PortSource.ModelName(setup["name"] ?? Gta6ClothingPort.PackName(setup.Source)),
            Label = setup["label"],
            Wearer = setup["for"],
            Kind = setup["as"],
            Donor = setup["donor"],
            Replace = setup["replace"] is { } replace ? replace.Equals("worn", StringComparison.OrdinalIgnoreCase) ? "" : replace : null,
            Only = [.. (setup["only"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)],
            KeepSkin = setup.Has("keep-skin"),
            DonorMasks = setup.Has("no-donor-masks") ? false : setup.Has("donor-masks") ? true : null,
        };

        public override Gta6PortResult Port(Gta6PortSetup setup, Gta6PortPlace place, Action<Gta6PortStage>? watch)
        {
            var options = Options(setup);
            options.Watch = watch;
            string work = Path.Combine(AppDataFolder.Path, "Porter", options.Name), pack = Path.Combine(work, options.Name + Gta6ModelPack.Extension);
            var lines = Gta6ClothingPort.Build(setup.Source, options, place.Game, place.Keys, work, pack, place.GtavKeys);
            return new(lines, Gta6AddonInstaller.Refusal(place.Mods, [pack]) ?? Gta6ModsWriter.Plan(place.Mods, Gta6AddonInstaller.Need(place.Game, place.Mods, [pack])), pack);
        }

        public override IReadOnlyList<string> Install(Gta6PortSetup setup, Gta6PortResult ported, Gta6PortPlace place, IProgress<Gta6ImportProgress>? progress, CancellationToken cancellation) =>
            Gta6AddonInstaller.Install(ported.Pack!, place.Game, place.Mods, place.Keys, progress, cancellation);

        public override string PackExtension => Gta6ModelPack.Extension;

        public override IReadOnlyList<string> MakePack(Gta6PortSetup setup, Gta6PortResult ported, Gta6PortPlace place, string file, Action<Gta6PortStage>? watch)
        {
            File.Copy(ported.Pack!, file, overwrite: true);
            return [];
        }

        // The packs of peds are the model porter's.
        public override IReadOnlyList<Gta6PortedItem> Installed(string modsFolder) =>
            [.. Gta6AddonInstaller.Load(modsFolder).Packs.Where(pack => pack.Donor.Length == 0).Select(pack => Describe(pack.Name, Path.Combine(modsFolder, pack.File)))];

        static Gta6PortedItem Describe(string name, string file)
        {
            if (!File.Exists(file))
                return new(name, "its pack is missing", "", []);
            using var pack = Gta6ModelPack.Open(file);
            var garments = pack.Manifest.Garments;
            string what = $"{string.Join(", ", garments.Select(g => g.Kind).Distinct())}, {Count(garments.Sum(g => g.Colours.Count), "colour")}";
            return new(name, garments.Any(g => g.Replaces != null) ? what + ", in place of the game's" : what, pack.Manifest.Options.Source,
                [.. garments.Where(g => g.Replaces == null).SelectMany(g => g.Colours).Select(colour => colour.Kit)]);
        }

        // A pack has one name, whatever its mod's file is called.
        public override IReadOnlyList<Gta6PortedItem> InstalledFrom(Gta6PortSetup setup, string modsFolder) =>
            [.. Installed(modsFolder).Where(item => item.Name == Options(setup).Name)];

        public override IReadOnlyList<string> Uninstall(string name, Gta6PortPlace place, IProgress<Gta6ImportProgress>? progress, CancellationToken cancellation) =>
            Gta6AddonInstaller.Uninstall(name, place.Game, place.Mods, place.Keys, progress, cancellation);
    }

    sealed class WeaponKind : Gta6PortKind
    {
        public override string Id => "Weapon";
        // It picks the paint.
        public override bool AlphaShows => false;
        public override string Command => "weapon-port";
        public override (string, bool) Pick => ("weapon", false);
        public override IReadOnlyList<string> Extensions { get; } = [".zip", ".rar", ".7z", ".rpf"];

        public override IReadOnlyList<Gta6PortField> Fields { get; } =
        [
            new("donor", Gta6PortInput.Suggestion, [.. Gta6WeaponPort.Donors.Values.SelectMany(donors => donors)]),
            new("gtav", Gta6PortInput.Folder),
            new("shot", Gta6PortInput.File, ".wav"),
        ];

        public override IReadOnlyList<Gta6PortItem> Find(Gta6PortSetup setup, Gta6PortPlace place, List<string> notes) =>
            [.. Gta6WeaponPort.WeaponsOf(setup.Source, Gta6WeaponSource.ModelFiles(setup.Source, place.GtavKeys), setup["gtav"], place.GtavKeys, notes)
                .DistinctBy(weapon => weapon.Name, StringComparer.OrdinalIgnoreCase)
                .Select(weapon => new Gta6PortItem(weapon.Name, $"{weapon.DisplayName} ({weapon.Group.Replace("GROUP_", "", StringComparison.OrdinalIgnoreCase).ToLowerInvariant()})"))];

        static IReadOnlyList<string> Run(Gta6PortSetup setup, Gta6PortPlace place, string? buildOnly, Action<Gta6PortStage>? watch = null, string? pack = null) =>
            Gta6WeaponPort.Install([setup.Source], place.Game, place.Mods, place.Keys, place.GtavKeys, setup["donor"], setup["weapon"], setup["gtav"], buildOnly, watch, pack, setup["shot"]);

        public override string PackExtension => Gta6WeaponPack.Extension;

        public override IReadOnlyList<string> MakePack(Gta6PortSetup setup, Gta6PortResult ported, Gta6PortPlace place, string file, Action<Gta6PortStage>? watch) =>
            [.. Run(setup, place, null, watch, file).SkipLast(1)];

        public override Gta6PortResult Port(Gta6PortSetup setup, Gta6PortPlace place, Action<Gta6PortStage>? watch) => Trial(folder => Run(setup, place, folder, watch));

        public override IReadOnlyList<string> Install(Gta6PortSetup setup, Gta6PortResult ported, Gta6PortPlace place, IProgress<Gta6ImportProgress>? progress, CancellationToken cancellation) =>
            Run(setup, place, null);

        public override IReadOnlyList<Gta6PortedItem> Installed(string modsFolder) =>
            [.. Gta6WeaponPort.Load(modsFolder).Weapons.Select(weapon => new Gta6PortedItem(weapon.Name, $"{weapon.DisplayName}, on {weapon.Donor}", weapon.Source, [weapon.Name]))];

        public override IReadOnlyList<string> Uninstall(string name, Gta6PortPlace place, IProgress<Gta6ImportProgress>? progress, CancellationToken cancellation) =>
            Gta6WeaponPort.Uninstall(name, place.Game, place.Mods, place.Keys);
    }

    sealed class ObjectKind : Gta6PortKind
    {
        public override string Id => "Object";
        public override string Command => "object-port";
        public override (string, bool) Pick => ("object", false);
        public override IReadOnlyList<string> Extensions { get; } = [".zip", ".rar", ".7z", ".rpf", ".ydr", ".yft", .. Gta6PortSource.ModelExtensions];

        public override IReadOnlyList<Gta6PortField> Fields { get; } =
        [
            new("name", Gta6PortInput.Text),
            new("replace", Gta6PortInput.Text),
            new("size", Gta6PortInput.Text),
            new("gtav", Gta6PortInput.Folder),
            new("movable", Gta6PortInput.Flag),
            new("colours", Gta6PortInput.Flag),
        ];

        public override IReadOnlyList<Gta6PortItem> Find(Gta6PortSetup setup, Gta6PortPlace place, List<string> notes)
        {
            var mod = new Gta6ObjectSource(setup.Source, place.GtavKeys, notes);
            return [.. mod.Models.Select(model => new Gta6PortItem(model, !mod.Describes(model) ? "" : mod.Moves(model) ? "falls and is pushed" : "stays where it is put"))];
        }

        static IReadOnlyList<string> Run(Gta6PortSetup setup, Gta6PortPlace place, string? buildOnly, Action<Gta6PortStage>? watch = null, string? pack = null) =>
            Gta6ObjectPort.Install(setup.Source, place.Game, place.Mods, place.Keys, place.GtavKeys, setup["object"], setup["name"], setup["replace"], setup["gtav"],
                setup.Has("movable"), setup.Has("colours"), buildOnly, watch, pack, Gta6ObjectPort.Size(setup["size"]));

        public override string PackExtension => Gta6ObjectPack.Extension;

        public override IReadOnlyList<string> MakePack(Gta6PortSetup setup, Gta6PortResult ported, Gta6PortPlace place, string file, Action<Gta6PortStage>? watch) =>
            [.. Run(setup, place, null, watch, file).SkipLast(1)];

        public override Gta6PortResult Port(Gta6PortSetup setup, Gta6PortPlace place, Action<Gta6PortStage>? watch) => Trial(folder => Run(setup, place, folder, watch));

        public override IReadOnlyList<string> Install(Gta6PortSetup setup, Gta6PortResult ported, Gta6PortPlace place, IProgress<Gta6ImportProgress>? progress, CancellationToken cancellation) =>
            Run(setup, place, null);

        public override IReadOnlyList<Gta6PortedItem> Installed(string modsFolder) =>
            [.. Gta6ObjectPort.Load(modsFolder).Objects.Select(o => new Gta6PortedItem(o.Name, o.Replaces != null ? $"instead of {o.Replaces}" : o.Movable ? "falls and is pushed" : "stays where it is put", o.Source,
                o.Replaces != null ? [] : [o.Name]))];

        public override IReadOnlyList<string> Uninstall(string name, Gta6PortPlace place, IProgress<Gta6ImportProgress>? progress, CancellationToken cancellation) =>
            Gta6ObjectPort.Uninstall(name, place.Game, place.Mods, place.Keys);
    }
}
