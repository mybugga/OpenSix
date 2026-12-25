using System.Globalization;
using System.Numerics;
using System.Runtime.ExceptionServices;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Mods;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>A vehicle, prop or weapon that the game has.</summary>
/// <param name="Class">What it is among, such as <c>flyers</c> or <c>roadside/benches</c>; <see cref="Gta6SceneModels.Ported"/> for one that isn't its own.</param>
/// <param name="Title">What people know it by, where the game has a text for it.</param>
public sealed record Gta6ModelName(string Name, string Class, string? Title = null);

/// <summary>
/// The game's vehicles, props and weapons for scenes, and those that were ported to it. Where each is, and each that is used, is read once.
/// </summary>
/// <param name="modsFolder">Where the ported ones are installed; none are known without it.</param>
public sealed class Gta6SceneModels(string gameFolder, Rpf9Keys keys, string? modsFolder = null)
{
    /// <summary>What the ported ones are among.</summary>
    public const string Ported = "ported";
    /// <summary>How the name of a vehicle's body for close by ends.</summary>
    internal const string Detailed = "_hi";
    const string VehicleFolder = "levels/americas/vehicles/vehicles_", PropFolder = "levels/americas/props/", PropArchive = "am_", FragmentExtension = ".zft", DrawableExtension = ".zdr";
    // What vehicles are modded with is no vehicle.
    const string VehicleMods = "mods_common";
    const int MostArchivesAtOnce = 6;

    // The models of props for a distance, alone or of many together.
    static readonly string[] FarEndings = ["_lod", "_batchlod", "_slod", "_batchslod"];

    // The archive in levels.rpf each model is in, by the model's name, and the models people choose from.
    sealed record Catalogue(IReadOnlyDictionary<string, string> Archives, IReadOnlyList<Gta6ModelName> Listed);

    readonly Gta6SceneWeapons weapons = new(gameFolder, keys);
    readonly Dictionary<Gta6ObjectKind, Catalogue> catalogues = [];
    // The models used last, each with when that was. A scene has them all.
    const int MostKept = 2 * Gta6AnimationProject.MostObjects;
    readonly Dictionary<(Gta6ObjectKind, string?, Vector3, Gta6PortedModel?), (Lazy<Gta6SceneModel> Model, long Used)> kept = [];
    long uses;
    // Those installed now: looked up again whenever someone searches for models. Used under the lock of the kept ones.
    IReadOnlyList<Gta6PortedModel>? ported;
    readonly Dictionary<string, IReadOnlyList<Gta6ModelPart>> partsOfProps = [];

    /// <summary>The model of an object; says so when the game has none of its name.</summary>
    public Gta6SceneModel Load(Gta6SceneObject thing)
    {
        var (kind, name, size) = (thing.Kind, thing.Model?.ToLowerInvariant(), thing.Kind == Gta6ObjectKind.Box ? thing.Size : default);
        var port = PortOf(kind, name);
        Lazy<Gta6SceneModel> model;
        lock (kept)
        {
            if (kept.TryGetValue((kind, name, size, port), out var known))
                model = known.Model;
            else
            {
                if (kept.Count == MostKept)
                    kept.Remove(kept.MinBy(item => item.Value.Used).Key);
                model = new(() => kind == Gta6ObjectKind.Box ? Gta6SceneModel.Box(size) : port?.Read() ?? Read(kind, name ?? ""));
            }
            kept[(kind, name, size, port)] = (model, ++uses);
        }
        try
        {
            // Read without the lock: meanwhile the others can be drawn.
            return model.Value;
        }
        catch (Exception)
        {
            // What went wrong may go right the next time.
            lock (kept)
                if (kept.TryGetValue((kind, name, size, port), out var failed) && failed.Model == model)
                    kept.Remove((kind, name, size, port));
            throw;
        }
    }

    /// <summary>The vehicles, props or weapons that have every word of a text in their names or class, or its hash after 0x, by name, the ported ones first.</summary>
    public IReadOnlyList<Gta6ModelName> Find(Gta6ObjectKind kind, string words)
    {
        var wanted = words.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(WithWord).ToArray();
        var installed = Installed();
        lock (kept)
            ported = installed;
        var ports = installed.Where(port => port.Kind == kind).Select(port => new Gta6ModelName(port.Name, Ported)).OrderBy(port => port.Name, StringComparer.Ordinal).ToArray();
        var listed = kind == Gta6ObjectKind.Weapon ? weapons.Listed : Models(kind).Listed;
        return [.. ports.Concat(listed.ExceptBy(ports.Select(port => port.Name), model => model.Name, StringComparer.OrdinalIgnoreCase)).Where(model => wanted.All(fits => fits(model)))];
    }

    IReadOnlyList<Gta6PortedModel> Installed() => modsFolder == null ? [] : Gta6PortedModel.In(modsFolder);

    Gta6PortedModel? PortOf(Gta6ObjectKind kind, string? name)
    {
        lock (kept)
            return (ported ??= Installed()).FirstOrDefault(port => port.Kind == kind && port.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The game's own vehicle that one is, or that a ported one is built on.</summary>
    internal string StockOf(string vehicle) => PortOf(Gta6ObjectKind.Vehicle, vehicle)?.Donor ?? vehicle.ToLowerInvariant();

    /// <summary>The ported vehicles and props an animation has, which others need to have installed for it.</summary>
    public IReadOnlyList<string> PortedIn(Gta6AnimationProject project) =>
        [.. project.Objects.Select(thing => PortOf(thing.Kind, thing.Model)).Where(port => port is { IsNew: true }).Select(port => port!.Name).Distinct()];

    /// <summary>What one of the game's own vehicles or props is among (<see cref="Gta6ModelName.Class"/>); null when it has none of the name.</summary>
    public string? ClassOf(Gta6ObjectKind kind, string name) => Models(kind).Listed.FirstOrDefault(model => model.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Class;

    static Func<Gta6ModelName, bool> WithWord(string word) =>
        word.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && ulong.TryParse(word.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong hash)
            ? model => Rpf9Names.Hash(model.Name) == hash
            : model => model.Name.Contains(word, StringComparison.OrdinalIgnoreCase) || model.Class.Contains(word, StringComparison.OrdinalIgnoreCase) ||
                model.Title?.Contains(word, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Has the in-game console know the vehicles and props by name (its <c>near</c>, Tab), unless it does already.</summary>
    public void NameForConsole(string modsFolder)
    {
        foreach (var (kind, word) in new[] { (Gta6ObjectKind.Vehicle, "vehicle"), (Gta6ObjectKind.Prop, "object") })
            if (!Gta6Console.HasNames(modsFolder, word))
                Gta6Console.WriteNames(modsFolder, word, Models(kind).Listed.Select(model => model.Name));
    }

    /// <summary>
    /// Those of some props that have parts which move by themselves, with these. All of the game's take some 20 seconds, once.
    /// A ported prop is in one piece (<see cref="Port.Gta6ObjectModel"/>).
    /// </summary>
    public IReadOnlyList<(Gta6ModelName Prop, IReadOnlyList<Gta6ModelPart> Parts)> WithParts(IReadOnlyList<Gta6ModelName> props, IProgress<float>? progress = null, CancellationToken cancellation = default)
    {
        var archives = Models(Gta6ObjectKind.Prop).Archives;
        props = [.. props.Where(prop => prop.Class != Ported)];
        ILookup<string, string> unread;
        lock (partsOfProps)
            unread = props.Where(prop => !partsOfProps.ContainsKey(prop.Name)).ToLookup(prop => archives[prop.Name], prop => prop.Name);
        ForArchives([.. unread.Select(group => group.Key)], (archive, path, _) =>
        {
            foreach (string name in unread[path])
            {
                var parts = PartsOf(archive, name);
                lock (partsOfProps)
                    partsOfProps[name] = parts;
            }
        }, progress, cancellation);
        lock (partsOfProps)
            return [.. props.Select(prop => (prop, partsOfProps[prop.Name])).Where(found => found.Item2.Count > 0)];
    }

    static IReadOnlyList<Gta6ModelPart> PartsOf(Rpf9Archive archive, string name)
    {
        try
        {
            return Read(archive, name).Parts.All;
        }
        catch (InvalidDataException)
        {
            // Some of the game's props are only there for their sound or collision and show nothing.
            return [];
        }
    }

    Gta6SceneModel Read(Gta6ObjectKind kind, string name)
    {
        if (kind == Gta6ObjectKind.Weapon)
            return weapons.Read(name, PropOf);
        if (!Models(kind).Archives.TryGetValue(name, out string? path))
            throw new ArgumentException($"The game has no {kind.ToString().ToLowerInvariant()} \"{name}\"." + (kind == Gta6ObjectKind.Vehicle ? " anim-vehicles lists them." : " anim-props lists them."));
        using var levels = OpenLevels();
        using var archive = OpenNested(levels, path);
        return Read(archive, name);
    }

    // The model of a prop by the hash of its name; null when the game has none such.
    Gta6Drawable? PropOf(ulong hash) =>
        Models(Gta6ObjectKind.Prop).Archives.Keys.FirstOrDefault(name => Rpf9Names.Hash(name) == hash) is { } prop ? Read(Gta6ObjectKind.Prop, prop).Sources[0] : null;

    static Gta6SceneModel Read(Rpf9Archive archive, string name)
    {
        // Props that can be moved or broken are fragments as vehicles are, the others drawables.
        var entry = archive.Find(name + FragmentExtension) ?? archive.Find(name + DrawableExtension)!;
        var file = Load(archive, entry);
        return Gta6SceneModel.From(name, archive.Find(name + Detailed + Path.GetExtension(entry.Path)) is { } detailed ? Load(archive, detailed) : file, file);
    }

    static Gta6DrawableFile Load(Rpf9Archive archive, Rpf9Entry entry) => Gta6DrawableFile.Load(archive.Extract(entry), entry.ResourceFlags!.Value, entry.Flags & 0xFF);

    // ------------------------------------------------------------------ archives

    Catalogue Models(Gta6ObjectKind kind)
    {
        lock (catalogues)
            return catalogues.TryGetValue(kind, out var known) ? known : catalogues[kind] = List(kind);
    }

    Catalogue List(Gta6ObjectKind kind)
    {
        bool vehicles = kind == Gta6ObjectKind.Vehicle;
        string folder = vehicles ? VehicleFolder : PropFolder;
        string[] paths;
        using (var levels = OpenLevels())
            paths = [.. levels.Entries.Where(entry => entry.IsArchive && entry.Path.Replace('\\', '/').StartsWith(folder, StringComparison.OrdinalIgnoreCase)).Select(entry => entry.Path)];
        var names = new string[paths.Length][];
        ForArchives(paths, (archive, _, index) => names[index] = [.. archive.Entries.Where(entry => entry.IsResource && Path.GetExtension(entry.Path).ToLowerInvariant() is var extension &&
            (extension == FragmentExtension || extension == DrawableExtension && !vehicles)).Select(entry => Path.GetFileNameWithoutExtension(entry.Path).ToLowerInvariant()).Where(name => name.Length > 0)]);
        var archives = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < paths.Length; i++)
            foreach (string name in names[i])
                archives.TryAdd(name, paths[i]);
        string ClassOf(string name) => Path.ChangeExtension(archives[name].Replace('\\', '/')[folder.Length..], null).Replace("/" + PropArchive, "/");
        // The parts to mod or damage a vehicle with are named after it.
        bool IsVehicle(string name) => archives.ContainsKey(name + Detailed) && ClassOf(name) != VehicleMods;
        var listed = vehicles ? archives.Keys.Where(name => IsVehicle(name) && !Starts(name).Any(IsVehicle)) : archives.Keys.Where(name => !FarEndings.Any(name.EndsWith));
        return new Catalogue(archives, [.. listed.Order(StringComparer.Ordinal).Select(name => new Gta6ModelName(name, ClassOf(name)))]);
    }

    // "bison" and "bison_aerial" of "bison_aerial_mnt".
    static IEnumerable<string> Starts(string name) => Enumerable.Range(1, name.Length - 1).Where(i => name[i] == '_').Select(i => name[..i]);

    // Does something with each of some archives, several of them at once.
    void ForArchives(IReadOnlyList<string> paths, Action<Rpf9Archive, string, int> work, IProgress<float>? progress = null, CancellationToken cancellation = default)
    {
        int done = 0;
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Min(MostArchivesAtOnce, Environment.ProcessorCount), CancellationToken = cancellation };
        try
        {
            Parallel.For(0, paths.Count, options, OpenLevels, (index, _, levels) =>
            {
                using (var archive = OpenNested(levels, paths[index]))
                    work(archive, paths[index], index);
                progress?.Report(Interlocked.Increment(ref done) / (float)paths.Count);
                return levels;
            }, levels => levels.Dispose());
        }
        catch (AggregateException errors)
        {
            ExceptionDispatchInfo.Throw(errors.Flatten().InnerExceptions[0]);
        }
    }

    Rpf9Archive OpenLevels() => Rpf9Archive.Open(Path.Combine(gameFolder, "levels.rpf"), keys, Rpf9Names.Shared());

    static Rpf9Archive OpenNested(Rpf9Archive levels, string path) => levels.OpenNested(levels.Entries.First(entry => entry.Path == path));
}
