using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Imaging;
using OpenSix.Core.Mods;

namespace OpenSix.Core.Formats.Gta6.Packages;

/// <summary>
/// What installing a package would meet, found without changing anything (<see cref="Gta6PackageInstaller.Check"/>).
/// <see cref="Problems"/> stop the install; <see cref="Warnings"/> are for the user to read first.
/// </summary>
/// <param name="Installed">The version of the package already installed, which the install replaces.</param>
public sealed record Gta6PackageCheck(IReadOnlyList<string> Problems, IReadOnlyList<string> Warnings, Gta6InstalledPackage? Installed)
{
    /// <summary>The oldest mod loader with which it can be installed here.</summary>
    public Version? NeededLoader { get; init; }

    /// <summary>The mod loader is missing or older than that, which is one of the problems (offer to install or update it); null when it isn't.</summary>
    public Gta6LoaderException? Loader { get; init; }

    /// <summary>It has something, or needs a mod loader, that only a newer OpenSix brings.</summary>
    public bool NeedsNewerOpenSix { get; init; }

    public bool CanInstall => Problems.Count == 0;
}

/// <summary>An install or uninstall that did not finish, with what it did on the way (and undid, for an install).</summary>
public sealed class Gta6PackageException(string message, IReadOnlyList<string> log, Exception? inner = null) : Exception(message, inner)
{
    public IReadOnlyList<string> Log { get; } = log;
}

/// <summary>
/// Installs mod packages (<see cref="Gta6ModPackage"/>) into a GTA VI mods folder through the tools each item belongs to, and
/// takes them out again. Items go in a fixed order (peds and clothes, vehicles, props, weapons, animations, particles, replacements, textures, ASI plugins), each
/// recorded in <see cref="Gta6ModsPaths.PackageState"/> as it is made; when an item fails or the install is cancelled, the
/// ones made are taken out in reverse, so a failed install leaves nothing behind. A package whose id is installed already is
/// an update: the installed version comes out first. The package itself is kept in <see cref="Gta6ModsPaths.PackageFiles"/>.
/// What it has of one kind is uninstalled at once, but for ASI files.
/// <list type="bullet">
/// <item>ped, vehicle: <see cref="Gta6AddonInstaller"/>, <see cref="Gta6VehicleInstaller"/> (uninstalled by name);</item>
/// <item>prop, weapon: <see cref="Gta6ObjectPort.InstallPacks"/>, <see cref="Gta6WeaponPort.InstallPacks"/>, never over an
/// installed one of the same name;</item>
/// <item>animation: <see cref="Gta6AnimationImporter.Install"/> / <see cref="Gta6AnimationImporter.Uninstall"/>;</item>
/// <item>replace: <see cref="Gta6ModsEdits"/> under the package's own owner (<see cref="Owner"/>, layer
/// <see cref="Rpf9ManifestLayer.Packages"/>), taken back by <see cref="Gta6ModsEdits.RemoveOwner"/>;</item>
/// <item>texture: <see cref="Gta6TextureEdits"/> in the same way;</item>
/// <item>asi: copied into <see cref="ModsFolder.RunnerAsiFolder"/>, deleted again while each file is as the package wrote it.</item>
/// </list>
/// Sounds and asset items are refused: they need a newer OpenSix.
/// </summary>
public static class Gta6PackageInstaller
{
    public const string OwnerPrefix = "package:";
    public const string GameRunning = "The game is running: close it, then try again.";

    // How many names of what couldn't be taken out are said.
    const int MostNamed = 3;

    /// <summary>The folder of a running game's runner, if one runs (the tests put their own here, so a game being played doesn't change them).</summary>
    internal static Func<string?> RunningRunner { get; set; } = ModsFolder.FindRunningRunner;

    /// <summary>The manifest owner of a package's replacements.</summary>
    public static string Owner(string id) => OwnerPrefix + id;

    public static IReadOnlyList<Gta6InstalledPackage> List(string modsFolder) => Gta6PackageState.Load(modsFolder).Packages;

    /// <summary>The game's version (MicrosoftGame.Config's identity version), or null when it can't be read.</summary>
    public static string? GameBuild(string gameFolder)
    {
        string config = Path.Combine(gameFolder, "MicrosoftGame.Config");
        try
        {
            return File.Exists(config) ? XDocument.Load(config).Root?.Element("Identity")?.Attribute("Version")?.Value : null;
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }
    }

    static string IdOf(Gta6ModPackageManifest manifest) => Guid.Parse(manifest.Id).ToString("D");

    static bool Unsupported(Gta6ModPackageItem item) => item is Gta6PackageSoundsItem or Gta6PackageAssetItem;

    static bool NeedsKeys(Gta6ModPackageManifest manifest) => manifest.Items.Any(item => item is not (Gta6PackageAsiItem or Gta6PackageTextureItem));

    static string UnsupportedProblem(Gta6ModPackageManifest manifest) =>
        $"This package needs a newer OpenSix ({string.Join("/", manifest.Items.Where(Unsupported).Select(item => item.Type).Distinct())} items are not supported yet).";

    // Everything that stops an install before it starts, whether or not Check ran.
    static void Refuse(Gta6ModPackage package, string modsFolder, Rpf9Keys? keys)
    {
        var manifest = package.Manifest;
        if (RunningRunner() != null)
            throw new InvalidOperationException(GameRunning);
        var problems = manifest.Validate(package.Has).ToList();
        if (manifest.Items.Any(Unsupported))
            problems.Add(UnsupportedProblem(manifest));
        if (keys == null && NeedsKeys(manifest))
            problems.Add("OpenSix's GTA VI keys are missing: import them first.");
        if (problems.Count > 0)
            throw new InvalidDataException($"{manifest.Name} can't be installed:{Environment.NewLine}{string.Join(Environment.NewLine, problems)}");
        if (Gta6ModsArchive.Missing(modsFolder, Gta6LoaderNeeds.Of(package)) is { } loader)
            throw loader;
    }

    /// <summary>
    /// Installs a package (replacing an installed version of it) and gives what was done. Throws
    /// <see cref="Gta6PackageException"/> when an item fails, after taking out the items made before it (cancelling throws
    /// <see cref="OperationCanceledException"/> the same way).
    /// </summary>
    public static IReadOnlyList<string> Install(Gta6ModPackage package, string gameFolder, string modsFolder, Rpf9Keys? keys,
        IProgress<string>? progress = null, CancellationToken cancellation = default)
    {
        Refuse(package, modsFolder, keys);
        var manifest = package.Manifest;
        string id = IdOf(manifest), stored = Path.Combine(Gta6ModsPaths.PackageFiles, id + Gta6ModPackage.Extension);
        bool fromStored = string.Equals(Path.GetFullPath(package.Path), Path.GetFullPath(Path.Combine(modsFolder, stored)), StringComparison.OrdinalIgnoreCase);
        var log = new List<string>();
        void Say(string line)
        {
            log.Add(line);
            progress?.Report(line);
        }
        foreach (string line in Gta6ModsLayout.Prepare(modsFolder))
            Say(line);

        var state = Gta6PackageState.Load(modsFolder);
        var kept = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (state.Packages.FirstOrDefault(p => p.Id == id) is { } old)
        {
            Say($"{old.Name} {old.Version} is installed: it comes out first.");
            var oldAsi = old.Records.Where(r => r.Type == "asi").Select(r => r.Name).ToList();
            if (!Remove(old.Id, gameFolder, modsFolder, keys, Say, keepFile: fromStored))
                throw new Gta6PackageException($"{old.Name} {old.Version} couldn't be fully taken out, so {manifest.Version} was not installed.", log);
            kept.UnionWith(oldAsi.Where(name => File.Exists(Path.Combine(new ModsFolder(gameFolder).RunnerAsiFolder, name))));
            state = Gta6PackageState.Load(modsFolder);
        }
        if (!fromStored)
        {
            Directory.CreateDirectory(Path.Combine(modsFolder, Gta6ModsPaths.PackageFiles));
            File.Copy(package.Path, Path.Combine(modsFolder, stored), overwrite: true);
        }
        var installed = new Gta6InstalledPackage
        {
            Id = id, Name = manifest.Name, Version = manifest.Version, Author = manifest.Author, Installed = DateTime.Now, File = stored,
            Items = [.. manifest.Items.Select(item => item.Describe())],
        };
        state.Packages.Add(installed);
        state.Save(modsFolder);

        var context = new Context(package, gameFolder, modsFolder, keys, id, installed, state, kept, Say, progress, cancellation);
        var staying = Rpf9Overlay.OwnFiles(modsFolder);
        try
        {
            foreach (var (type, _) in Gta6ModPackageItem.Types)
            {
                var items = manifest.Items.Where(item => item.Type == type).ToList();
                if (items.Count == 0)
                    continue;
                cancellation.ThrowIfCancellationRequested();
                InstallItems(context, type, items);
            }
            if (fromStored)
                package.LetGo();
            Rpf9Overlay.MoveInto(modsFolder, stored, staying);
            installed.Complete = true;
            state.Save(modsFolder);
            Say($"{manifest.Name} {manifest.Version} installed ({installed.Records.Count} change(s)).");
            return log;
        }
        catch (Exception error)
        {
            Say(error is OperationCanceledException ? "Cancelled: taking out what was installed." : $"Failed: {error.Message} Taking out what was installed.");
            bool clean = Remove(id, gameFolder, modsFolder, keys, Say, keepFile: fromStored);
            if (clean && fromStored)
            {
                // (It stays listed, as the list is the way to that copy.)
                (installed.Records, installed.Complete) = ([], false);
                state = Gta6PackageState.Load(modsFolder);
                state.Packages.Add(installed);
                state.Save(modsFolder);
            }
            if (error is OperationCanceledException && clean)
                throw;
            throw new Gta6PackageException(clean
                ? $"{manifest.Name} was not installed: {error.Message} What it had installed was taken out again."
                : $"{manifest.Name} was not installed: {error.Message} Some of what it had installed couldn't be taken out; uninstall it to try again.", log, error);
        }
    }

    /// <summary>Uninstalls a package (by id or name): its items' changes in reverse, then its copy and its row.</summary>
    public static IReadOnlyList<string> Uninstall(string idOrName, string gameFolder, string modsFolder, Rpf9Keys? keys, IProgress<string>? progress = null)
    {
        if (RunningRunner() != null)
            throw new InvalidOperationException(GameRunning);
        var log = new List<string>();
        void Say(string line)
        {
            log.Add(line);
            progress?.Report(line);
        }
        foreach (string line in Gta6ModsLayout.Prepare(modsFolder))
            Say(line);
        var package = Gta6PackageState.Load(modsFolder).Find(idOrName) ?? throw new InvalidOperationException($"No package {idOrName} is installed.");
        if (!Remove(package.Id, gameFolder, modsFolder, keys, Say, keepFile: false))
            throw new Gta6PackageException($"{package.Name} was not fully uninstalled: what couldn't be taken out is still listed; try again.", log);
        return log;
    }

    sealed record Context(Gta6ModPackage Package, string Game, string Mods, Rpf9Keys? Keys, string Id, Gta6InstalledPackage Installed,
        Gta6PackageState State, IReadOnlySet<string> KeptAsi, Action<string> Say, IProgress<string>? Progress, CancellationToken Cancellation)
    {
        public Rpf9Keys RequiredKeys => Keys ?? throw new InvalidOperationException("OpenSix's GTA VI keys are missing: import them first.");

        public void Record(params IEnumerable<Gta6PackageRecord> records)
        {
            Installed.Records.AddRange(records);
            State.Save(Mods);
        }

        public void SayAll(IEnumerable<string> lines)
        {
            foreach (string line in lines)
                Say(line);
        }
    }

    static void InstallItems(Context context, string type, List<Gta6ModPackageItem> items)
    {
        switch (type)
        {
            case "ped":
                InstallPeds(context, [.. items.Cast<Gta6PackagePedItem>()]);
                break;
            case "vehicle":
                foreach (var item in items.Cast<Gta6PackageVehicleItem>())
                    InstallVehicle(context, item);
                break;
            case "prop":
                InstallProps(context, [.. items.Cast<Gta6PackagePropItem>().Select(item => context.Package.Extract(item.File))]);
                break;
            case "weapon":
                InstallWeapons(context, [.. items.Cast<Gta6PackageWeaponItem>().Select(item => context.Package.Extract(item.File))]);
                break;
            case "animation":
                InstallAnimations(context, [.. items.Cast<Gta6PackageAnimationItem>()]);
                break;
            case "particles":
                foreach (var item in items.Cast<Gta6PackageParticlesItem>())
                    InstallParticles(context, item);
                break;
            case "replace":
                var names = Rpf9Names.Shared();
                foreach (var item in items.Cast<Gta6PackageReplaceItem>())
                    InstallReplacement(context, item, names);
                break;
            case "texture":
                foreach (var item in items.Cast<Gta6PackageTextureItem>())
                    InstallTexture(context, item);
                break;
            case "asi":
                foreach (var item in items.Cast<Gta6PackageAsiItem>())
                    InstallAsi(context, item);
                break;
            default:
                throw new NotSupportedException(UnsupportedProblem(context.Package.Manifest));
        }
    }

    // All the peds in one rebuild. Recorded first: the ped installer lists a pack before it rebuilds, and taking out a ped it
    // doesn't list does nothing, so a rebuild that stops part way is undone too.
    static void InstallPeds(Context context, List<Gta6PackagePedItem> items)
    {
        var files = items.Select(item => context.Package.Extract(item.File)).ToList();
        foreach (string file in files)
        {
            using var pack = Gta6ModelPack.Open(file);
            context.Record(new Gta6PackageRecord("ped", pack.Manifest.Name));
            context.Say(pack.Manifest.Garments.Count > 0 ? $"Clothes {pack.Manifest.Name}." : $"Ped {pack.Manifest.Name} (on {pack.Manifest.Donor}).");
        }
        context.SayAll(Gta6AddonInstaller.Install(files, context.Game, context.Mods, context.RequiredKeys, new ForwardProgress(context.Progress), context.Cancellation));
    }

    static void InstallVehicle(Context context, Gta6PackageVehicleItem item)
    {
        string file = context.Package.Extract(item.File);
        var manifest = VehicleManifest(file);
        context.Record(new Gta6PackageRecord("vehicle", manifest.Name));
        context.Say($"Vehicle {manifest.Name} (on {manifest.Donor}).");
        context.SayAll(Gta6VehicleInstaller.Install(file, context.Game, context.Mods, context.RequiredKeys, item.DonorRedirect));
    }

    // Recorded first, as the peds are: taking out one that didn't get installed does nothing.
    static void InstallProps(Context context, List<string> files)
    {
        var props = files.SelectMany(Gta6ObjectPack.List).ToList();
        if (PropProblems(context.Mods, props, []) is [var problem, ..])
            throw new InvalidOperationException(problem);
        foreach (var prop in props)
            context.Record(new Gta6PackageRecord("prop", prop.Name));
        context.SayAll(Gta6ObjectPort.InstallPacks(files, context.Game, context.Mods, context.RequiredKeys));
    }

    static void InstallWeapons(Context context, List<string> files)
    {
        var weapons = files.SelectMany(Gta6WeaponPack.List).ToList();
        if (WeaponProblems(context.Mods, weapons, []) is [var problem, ..])
            throw new InvalidOperationException(problem);
        foreach (var weapon in weapons)
            context.Record(new Gta6PackageRecord("weapon", weapon.Name));
        context.SayAll(Gta6WeaponPort.InstallPacks(files, context.Game, context.Mods, context.RequiredKeys));
    }

    // Installed props (besides `own`) that a package's would take the place of: uninstalling it would then take them out.
    static List<string> PropProblems(string mods, IReadOnlyList<Gta6ObjectAddon> props, IReadOnlyCollection<string> own) =>
        [.. Gta6ObjectPort.InTheWay(mods, props).Where(o => !own.Contains(o.Name)).Select(o => props.Any(p => p.Name == o.Name)
            ? $"A prop named {o.Name} is installed already (from {o.Source}): uninstall it first."
            : $"{o.Replaces} is replaced already, by {o.Name} (from {o.Source}): uninstall it first.")];

    static List<string> WeaponProblems(string mods, IReadOnlyList<Gta6WeaponAddon> weapons, IReadOnlyCollection<string> own) =>
        [.. Gta6WeaponPort.Load(mods).Weapons.Where(w => !own.Contains(w.Name, StringComparer.OrdinalIgnoreCase)
                && weapons.Any(p => string.Equals(p.Name, w.Name, StringComparison.OrdinalIgnoreCase)))
            .Select(w => $"A weapon named {w.Name} (\"{w.DisplayName}\") is installed already (from {w.Source}): uninstall it first.")];

    // All in one go, recorded before the first is written: taking out one that didn't get installed does nothing.
    static void InstallAnimations(Context context, List<Gta6PackageAnimationItem> items)
    {
        context.Say(items.Count == 1 ? $"Animation dictionary {items[0].Dictionary}." : $"{items.Count} animation dictionaries.");
        Gta6ModsArchive.Ready(context.Game, context.Mods, "anim.rpf", context.RequiredKeys);
        var addons = items.Select(item => new Gta6AnimationAddon(item.Dictionary, context.Package.Read(item.File), item.Flags,
            [.. (item.Clips ?? []).Select(clip => (clip.Clip, clip.Label))], item.Archive, SceneOf(context.Package, item))).ToList();
        context.SayAll(Gta6AnimationImporter.Install(context.Mods, context.RequiredKeys, addons,
            starting: () => context.Record(items.Select(item => new Gta6PackageRecord("animation", item.Dictionary)))));
        foreach (var addon in addons.Where(addon => addon.Scene != null))
            context.Say($"In the game's console, animscene {addon.Dictionary} plays its clips together.");
    }

    static string? SceneOf(Gta6ModPackage package, Gta6PackageAnimationItem item) => item.Scene == null ? null : Gta6SceneFile.Read(package.Read(item.Scene), item.Dictionary);

    static void InstallParticles(Context context, Gta6PackageParticlesItem item)
    {
        context.Say($"Particle dictionary {item.Dictionary}.");
        var built = Gta6ParticleAddon.Read(context.Package.Read(item.File), item.Flags);
        if (built.Dictionary != item.Dictionary)
            throw new InvalidDataException($"{item.File} is the dictionary {built.Dictionary}, not {item.Dictionary}.");
        Gta6ModsArchive.Ready(context.Game, context.Mods, "data.rpf", context.RequiredKeys);
        var log = Gta6ParticleInstaller.Install(context.Mods, context.RequiredKeys, built, item.Label ?? item.Dictionary);
        context.Record(new Gta6PackageRecord("particles", item.Dictionary));
        context.SayAll(log);
    }

    static void InstallReplacement(Context context, Gta6PackageReplaceItem item, Rpf9Names? names)
    {
        string archive = Gta6ModsArchive.Ready(context.Game, context.Mods, item.Archive, context.RequiredKeys);
        byte[] data = context.Package.Read(item.File);
        IReadOnlyList<int> location;
        ulong? flags = null;
        using (var found = Gta6ArchivePath.Open(Path.Combine(archive, item.Path.Replace('/', Path.DirectorySeparatorChar)), context.RequiredKeys, names))
        {
            location = found.Location;
            if (found.Entry.ResourceFlags is ulong old)
                flags = item.Flags ?? (data.LongLength == (long)(old & 0xFFFFFFF0) + (long)(old >> 32 & 0xFFFFFFF0) ? old : Gta6ModsEdits.GrownFlags(old, data.LongLength));
        }
        Gta6ModsEdits.Replace(context.Mods, archive, location, data, context.RequiredKeys, flags, kind: null, Owner(context.Id), Rpf9ManifestLayer.Packages);
        context.Record(new Gta6PackageRecord("replace", item.Path, item.Archive));
        context.Say($"Replaced {item.Archive}/{item.Path} ({data.Length:N0} bytes{(flags is ulong f ? $", page flags {f:X16}" : "")}).");
    }

    static void InstallTexture(Context context, Gta6PackageTextureItem item)
    {
        string database = DatabaseOf(item);
        ulong hash = item.Hash();
        var entry = Gta6TexturePack.Open(Gta6ModsArchive.TexturesPath(context.Game, context.Mods, database)).Find(hash)
            ?? throw new InvalidOperationException($"{item.Pack} has no texture {item.Texture}.");
        byte[] pixels = ImageFile.ReadAs(context.Package.Extract(item.File), entry.Width, entry.Height, resize: false);
        Gta6TextureEdits.Replace(context.Game, context.Mods, database, hash, pixels, entry.Width, entry.Height, Owner(context.Id), Rpf9ManifestLayer.Packages);
        context.Record(new Gta6PackageRecord("texture", $"0x{hash:X16}", database));
        context.Say($"Texture {item.Texture} of {item.Pack} replaced.");
    }

    static string DatabaseOf(Gta6PackageTextureItem item) => Gta6ImportManifest.Normalize(item.Pack).Replace('/', '\\');

    // A file kept from the installed version (changed by the user, so its uninstall left it) stays as the user has it.
    static void InstallAsi(Context context, Gta6PackageAsiItem item)
    {
        string folder = new ModsFolder(context.Game).RunnerAsiFolder;
        Directory.CreateDirectory(folder);
        foreach (string file in item.PackageFiles())
        {
            string name = Path.GetFileName(file), target = Path.Combine(folder, name);
            if (context.KeptAsi.Contains(name))
            {
                context.Say($"asi\\{name}: your changed copy from the version before is kept.");
                continue;
            }
            if (File.Exists(target))
                throw new IOException($"asi\\{name} is there already (from another mod?): take it out first.");
            byte[] data = context.Package.Read(file);
            File.WriteAllBytes(target, data);
            context.Record(new Gta6PackageRecord("asi", name, Sha256: Hash(data)));
            context.Say($"asi\\{name} added.");
        }
    }

    /// <summary>
    /// Takes an installed package's changes out in reverse; then, when every one came out, its row and (unless
    /// <paramref name="keepFile"/>) its copy. What couldn't be taken out stays listed. Gives whether all came out.
    /// </summary>
    static bool Remove(string id, string gameFolder, string modsFolder, Rpf9Keys? keys, Action<string> say, bool keepFile)
    {
        var state = Gta6PackageState.Load(modsFolder);
        var package = state.Packages.First(p => p.Id == id);
        bool Undone(IReadOnlyList<Gta6PackageRecord> records)
        {
            try
            {
                Undo(records, id, gameFolder, modsFolder, keys, say);
                return true;
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                say($"Couldn't take out {records[0].Type} {string.Join(", ", records.Take(MostNamed).Select(record => record.Name))}" +
                    $"{(records.Count > MostNamed ? $" and {records.Count - MostNamed} more" : "")}: {error.Message}");
                return false;
            }
        }
        var left = Steps(Enumerable.Reverse(package.Records)).Where(records => !Undone(records)).SelectMany(records => records).Reverse().ToList();
        // Replacements of an item that failed before it was recorded.
        foreach (var (type, owners) in new[] { ("replace", Gta6ModsEdits.Owners(modsFolder)), ("texture", Gta6TextureEdits.Owners(modsFolder)) })
            if (new Gta6PackageRecord(type, Owner(id)) is var replacements && owners.Contains(Owner(id)) && !left.Any(r => r.Type == type) && !Undone([replacements]))
                left.Add(replacements);
        state = Gta6PackageState.Load(modsFolder);
        package = state.Packages.First(p => p.Id == id);
        if (left.Count > 0)
        {
            package.Records = left;
            package.Complete = false;
            state.Save(modsFolder);
            return false;
        }
        if (package.File.Length > 0)
            Rpf9Overlay.MoveOutOf(modsFolder, package.File);
        state.Packages.Remove(package);
        state.Save(modsFolder);
        if (!keepFile && File.Exists(Path.Combine(modsFolder, package.File)))
            File.Delete(Path.Combine(modsFolder, package.File));
        say($"{package.Name} {package.Version} uninstalled.");
        return true;
    }

    // All of a kind at once, but for the ASI files, which are deleted one by one: each time an archive is changed, everything
    // behind the change is moved or built again.
    static IEnumerable<IReadOnlyList<Gta6PackageRecord>> Steps(IEnumerable<Gta6PackageRecord> records) =>
        records.GroupBy(record => record.Type).SelectMany(kind => kind.Key == "asi" ? kind.Chunk(1) : [[.. kind]]);

    static void Undo(IReadOnlyList<Gta6PackageRecord> records, string id, string gameFolder, string modsFolder, Rpf9Keys? keys, Action<string> say)
    {
        Rpf9Keys Keys() => keys ?? throw new InvalidOperationException("OpenSix's GTA VI keys are missing.");
        void SayAll(IEnumerable<string> lines)
        {
            foreach (string line in lines)
                say(line);
        }
        // What was made and is installed still.
        List<string> StillThere(IEnumerable<string> installed)
        {
            var made = records.Select(record => record.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return [.. installed.Where(made.Contains)];
        }
        switch (records[0].Type)
        {
            case "ped" when StillThere(Gta6AddonInstaller.Removable(modsFolder)) is { Count: > 0 } peds:
                SayAll(Gta6AddonInstaller.Uninstall(peds, gameFolder, modsFolder, Keys()));
                break;
            case "vehicle" when StillThere(Gta6VehicleInstaller.Removable(modsFolder)) is { Count: > 0 } vehicles:
                SayAll(Gta6VehicleInstaller.Uninstall(vehicles, gameFolder, modsFolder, Keys()));
                break;
            case "prop" when StillThere(Gta6ObjectPort.Load(modsFolder).Objects.Select(o => o.Name)) is { Count: > 0 } props:
                SayAll(Gta6ObjectPort.Uninstall(props, gameFolder, modsFolder, Keys()));
                break;
            case "weapon" when StillThere(Gta6WeaponPort.Load(modsFolder).Weapons.Select(w => w.Name)) is { Count: > 0 } weapons:
                SayAll(Gta6WeaponPort.Uninstall(weapons, gameFolder, modsFolder, Keys()));
                break;
            case "animation":
                SayAll(Gta6AnimationImporter.Uninstall(modsFolder, Keys(), [.. records.Select(record => record.Name)]));
                break;
            case "particles":
                if (StillThere(Gta6ParticleInstaller.OfTools(modsFolder)) is { Count: > 0 } particles)
                    SayAll(Gta6ParticleInstaller.Uninstall(modsFolder, Keys(), particles));
                Gta6ParticleInstaller.Unlist(modsFolder, [.. records.Select(record => record.Name)]);
                break;
            case "replace" when Gta6ModsEdits.Owners(modsFolder).Contains(Owner(id)):
                Gta6ModsEdits.RemoveOwner(modsFolder, Owner(id), Keys());
                say("The package's replacements were taken back.");
                break;
            case "texture":
                var textures = Gta6TextureEdits.Load(modsFolder).Where(edit => Gta6TextureEdits.OwnerOf(edit) == Owner(id)).ToList();
                SayAll(Gta6TextureEdits.Remove(gameFolder, modsFolder, textures));
                SayAll(textures.Select(edit => $"Texture {edit.Texture} of {edit.Database} put back."));
                SayAll(records.Where(record => record.File != null && !textures.Any(edit => edit.Texture == record.Name && edit.Database.Equals(record.File, StringComparison.OrdinalIgnoreCase)))
                    .Select(record => $"Texture {record.Name} of {record.File} was changed since the package replaced it: left as it is."));
                break;
            case "asi":
                UndoAsi(records[0], gameFolder, say);
                break;
        }
    }

    static void UndoAsi(Gta6PackageRecord record, string gameFolder, Action<string> say)
    {
        string path = Path.Combine(new ModsFolder(gameFolder).RunnerAsiFolder, record.Name);
        if (!File.Exists(path))
            return;
        if (Hash(File.ReadAllBytes(path)) != record.Sha256)
        {
            say($"asi\\{record.Name} was changed since the package added it: kept.");
            return;
        }
        File.Delete(path);
        say($"asi\\{record.Name} deleted.");
    }

    /// <summary>
    /// What installing the package would meet, found without changing anything: problems that stop it (the game running,
    /// no keys, a mod loader that is missing or too old, items this OpenSix can't install, targets that aren't there) and warnings
    /// (what it takes the place of, a different game version, ASI plugins).
    /// </summary>
    public static Gta6PackageCheck Check(Gta6ModPackage package, ModsFolder mods, Rpf9Keys? keys)
    {
        var check = Check(package, mods.GameRoot, mods.Root, keys);
        if (check.Loader is not { } loader || mods.RunnerPluginVersion is not { } there || there == loader.Installed)
            return check;
        // Not the one that the mods folder names, and a new one names none.
        mods.RecordRunner();
        return Check(package, mods.GameRoot, mods.Root, keys);
    }

    /// <summary>The same with the mod loader that the mods folder names.</summary>
    public static Gta6PackageCheck Check(Gta6ModPackage package, string gameFolder, string modsFolder, Rpf9Keys? keys)
    {
        var manifest = package.Manifest;
        var problems = new List<string>(manifest.Validate(package.Has));
        var warnings = new List<string>();
        bool valid = problems.Count == 0, unsupported = manifest.Items.Any(Unsupported);
        if (unsupported)
            problems.Add(UnsupportedProblem(manifest));
        if (keys == null && NeedsKeys(manifest))
            problems.Add("OpenSix's GTA VI keys are missing: import them first.");
        bool readable = problems.Count == 0;
        if (RunningRunner() != null)
            problems.Add(GameRunning);
        if (manifest.GameBuild is { Length: > 0 } build && GameBuild(gameFolder) is { } current && build != current)
            warnings.Add($"It was made for game version {build}; yours is {current}. It may not work.");

        var state = Gta6PackageState.Load(modsFolder);
        var old = Guid.TryParse(manifest.Id, out var guid) ? state.Packages.FirstOrDefault(p => p.Id == guid.ToString("D")) : null;
        var targets = new CheckTargets(package, gameFolder, modsFolder, keys, old, problems, warnings);
        if (readable)
            targets.Run();
        var needed = valid ? targets.NeededLoader() : null;
        var loader = targets.WithReason(Gta6ModsArchive.Missing(modsFolder, needed));
        if (loader != null)
            problems.Add(loader.Message);
        return new Gta6PackageCheck(problems, warnings, old) { NeededLoader = needed, Loader = loader, NeedsNewerOpenSix = unsupported || loader is { NeedsNewerOpenSix: true } };
    }

    // The item-by-item part of Check: what each item's target is now.
    sealed class CheckTargets(Gta6ModPackage package, string game, string mods, Rpf9Keys? keys, Gta6InstalledPackage? old,
        List<string> problems, List<string> warnings)
    {
        readonly string id = IdOf(package.Manifest);
        // The game's files that the package changes.
        readonly HashSet<string> changed = new(StringComparer.OrdinalIgnoreCase);
        readonly List<string> pedFiles = [];
        // That the particles installed with the package's are more than an older mod loader has room for.
        Gta6ParticleRefusal? manyParticles;

        /// <summary>The oldest mod loader that the items work with and that needs no more Legacy copies than there are.</summary>
        public Version? NeededLoader() => new[] { Gta6LoaderNeeds.Of(package), Gta6ModsArchive.NeededFor(mods, changed), manyParticles?.Loader }.Max();

        /// <summary>A mod loader that won't do, with what else helps when that is only because of the particles.</summary>
        public Gta6LoaderException? WithReason(Gta6LoaderException? loader) =>
            loader != null && manyParticles?.Loader == loader.Needed ? new(loader.Needed, loader.Installed, manyParticles.Message) : loader;

        bool OldMade(string type, string name) => old?.Records.Any(r => r.Type == type && string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase)) == true;

        public void Run()
        {
            var items = package.Manifest.Items;
            CheckPeds(items.OfType<Gta6PackagePedItem>());
            CheckVehicles(items.OfType<Gta6PackageVehicleItem>());
            CheckProps([.. items.OfType<Gta6PackagePropItem>().Select(item => package.Extract(item.File))]);
            CheckWeapons([.. items.OfType<Gta6PackageWeaponItem>().Select(item => package.Extract(item.File))]);
            var animations = Gta6AnimationImporter.Installed(mods).ToHashSet();
            foreach (var item in items.OfType<Gta6PackageAnimationItem>())
            {
                if (animations.Contains(item.Dictionary) && !OldMade("animation", item.Dictionary))
                    warnings.Add($"An animation dictionary named {item.Dictionary} is installed already: the package's takes its place.");
                try
                {
                    SceneOf(package, item);
                }
                catch (Exception error) when (error is InvalidDataException or NotSupportedException)
                {
                    problems.Add(error.Message);
                }
                changed.Add("anim.rpf");
            }
            CheckParticles([.. items.OfType<Gta6PackageParticlesItem>().Select(item => item.Dictionary)]);
            var names = items.Any(item => item is Gta6PackageReplaceItem) ? Rpf9Names.Shared() : null;
            foreach (var item in items.OfType<Gta6PackageReplaceItem>())
                CheckReplacement(item, names);
            foreach (var item in items.OfType<Gta6PackageTextureItem>())
                CheckTexture(item);
            var asi = items.OfType<Gta6PackageAsiItem>().ToList();
            if (asi.Count > 0)
                warnings.Add($"It has {asi.Count} ASI plugin(s): they run code inside your game, so only install it if you trust its author.");
            string folder = new ModsFolder(game).RunnerAsiFolder;
            foreach (string name in asi.SelectMany(item => item.PackageFiles()).Select(Path.GetFileName).OfType<string>())
                if (File.Exists(Path.Combine(folder, name)) && !OldMade("asi", name))
                    problems.Add($"asi\\{name} is there already (from another mod?): take it out first.");
        }

        void CheckPeds(IEnumerable<Gta6PackagePedItem> items)
        {
            var installed = Gta6AddonInstaller.Load(mods).Packs.Where(p => !OldMade("ped", p.Name)).ToList();
            var replaced = installed.Select(p => Path.Combine(mods, p.File)).Where(File.Exists).SelectMany(file =>
            {
                using var pack = Gta6ModelPack.Open(file);
                return pack.Manifest.Garments.Where(g => g.Replaces != null).Select(g => (Part: g.Replaces!, By: pack.Manifest.Name)).ToList();
            }).ToList();
            foreach (var item in items)
            {
                string file = package.Extract(item.File);
                using var pack = Gta6ModelPack.Open(file);
                string name = pack.Manifest.Name;
                if (installed.Any(p => p.Name == name))
                    warnings.Add($"{(pack.Manifest.Garments.Count > 0 ? "Clothes" : "A ped")} named {name} {(pack.Manifest.Garments.Count > 0 ? "are" : "is")} installed already: " +
                        "what the package has takes that place, and uninstalling the package takes it out.");
                foreach (var same in replaced.Where(r => r.By != name && pack.Manifest.Garments.Any(g => string.Equals(g.Replaces, r.Part, StringComparison.OrdinalIgnoreCase))))
                    warnings.Add($"{name} and {same.By}, which is installed, are both worn in place of the game's {same.Part}: the one installed last shows.");
                pedFiles.Add(file);
            }
            if (pedFiles.Count == 0)
                return;
            if (Gta6AddonInstaller.Refusal(mods, pedFiles) is { } refusal)
                problems.Add(refusal);
            if (Gta6ModsRoom.Problem(mods, Gta6AddonInstaller.Need(mods, pedFiles)) is { } problem)
                problems.Add(problem);
            changed.UnionWith(Gta6AddonInstaller.Files(mods, pedFiles));
        }

        void CheckProps(List<string> files)
        {
            if (files.Count == 0 || keys == null)
                return;
            var own = OldNames("prop");
            var found = PropProblems(mods, [.. files.SelectMany(Gta6ObjectPack.List)], own);
            problems.AddRange(found);
            if (found.Count == 0 && Gta6ObjectPort.Refusal(files, game, mods, keys, own) is { } refusal)
                problems.Add(refusal);
            changed.Add("levels.rpf");
        }

        void CheckWeapons(List<string> files)
        {
            if (files.Count == 0 || keys == null)
                return;
            var own = OldNames("weapon");
            var weapons = files.SelectMany(Gta6WeaponPack.List).ToList();
            var found = WeaponProblems(mods, weapons, own);
            problems.AddRange(found);
            if (found.Count == 0 && Gta6WeaponPort.Refusal(files, game, mods, keys, own) is { } refusal)
                problems.Add(refusal);
            changed.UnionWith(Gta6WeaponPort.Archives(weapons.Any(w => w.OwnShot)));
        }

        void CheckParticles(List<string> dictionaries)
        {
            if (dictionaries.Count == 0 || keys == null)
                return;
            var installed = Gta6ParticleInstaller.OfTools(mods);
            foreach (string dictionary in dictionaries.Where(name => installed.Contains(name) && !OldMade("particles", name)))
                warnings.Add($"A particle dictionary named {dictionary} is installed already: the package's takes its place, and uninstalling the package takes it out.");
            manyParticles = Gta6ParticleInstaller.Refusal(game, mods, keys, dictionaries, OldNames("particles"));
            if (manyParticles is { Loader: null })
                problems.Add(manyParticles.Message);
            changed.Add("data.rpf");
        }

        List<string> OldNames(string type) => [.. (old?.Records ?? []).Where(r => r.Type == type).Select(r => r.Name)];

        void CheckVehicles(IEnumerable<Gta6PackageVehicleItem> items)
        {
            var installed = Gta6VehicleInstaller.Load(mods).Vehicles.Where(v => !OldMade("vehicle", v.Name)).ToList();
            var donors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in items)
            {
                var manifest = VehicleManifest(package.Extract(item.File));
                if (installed.Any(v => v.Name == manifest.Name))
                    warnings.Add($"A vehicle named {manifest.Name} is installed already: the package's takes its place, and uninstalling the package takes it out.");
                if (installed.FirstOrDefault(v => v.Name != manifest.Name && string.Equals(v.Donor, manifest.Donor, StringComparison.OrdinalIgnoreCase)) is { } other)
                    problems.Add($"{manifest.Name} is built on {manifest.Donor}, which already carries {other.Name}: uninstall {other.Name} first.");
                if (!donors.TryAdd(manifest.Donor, manifest.Name))
                    problems.Add($"{manifest.Name} and {donors[manifest.Donor]} are both built on {manifest.Donor}; one donor carries one addon.");
                changed.UnionWith(Gta6VehicleInstaller.Archives);
            }
        }

        void CheckReplacement(Gta6PackageReplaceItem item, Rpf9Names? names)
        {
            if (keys == null)
                return;
            string copy = Path.Combine(mods, item.Archive), source = Path.Combine(game, item.Archive);
            string? archive = Rpf9Overlay.Exists(copy) ? copy : File.Exists(source) ? source : null;
            if (archive == null)
            {
                problems.Add($"The game has no {item.Archive}.");
                return;
            }
            changed.Add(item.Archive);
            try
            {
                using var found = Gta6ArchivePath.Open(Path.Combine(archive, item.Path.Replace('/', Path.DirectorySeparatorChar)), keys, names);
                if (found.Location.Count > 2)
                {
                    problems.Add($"{item.Archive}/{item.Path} is in an archive nested two deep; only files of an archive or of an archive in it can be replaced.");
                    return;
                }
                string entry = $"redirect {found.Archive.Header.ArchiveId:X16} {found.Archive.TablePlace(found.Entry).RecordAt:X} ";
                WarnOfOthers($"{item.Archive}/{item.Path}", Rpf9Manifest.Read(mods).Where(file => file.Lines.Any(line => line.StartsWith(entry, StringComparison.Ordinal))).Select(file => file.Owner));
            }
            catch (Exception error) when (error is FileNotFoundException or InvalidOperationException or InvalidDataException)
            {
                problems.Add($"{item.Archive}/{item.Path}: {error.Message}");
            }
        }

        void CheckTexture(Gta6PackageTextureItem item)
        {
            string database = DatabaseOf(item);
            ulong hash = item.Hash();
            if (!File.Exists(Path.Combine(game, database)))
            {
                problems.Add($"The game has no {item.Pack}.");
                return;
            }
            if (Gta6TexturePack.Open(Gta6ModsArchive.TexturesPath(game, mods, database)).Find(hash) == null)
                problems.Add($"{item.Pack} has no texture {item.Texture}.");
            WarnOfOthers($"{item.Texture} of {item.Pack}", Gta6TextureEdits.Load(mods).Where(edit => edit.Hash == hash && edit.Database.Equals(database, StringComparison.OrdinalIgnoreCase))
                .Select(Gta6TextureEdits.OwnerOf));
            changed.Add(database);
        }

        void WarnOfOthers(string what, IEnumerable<string> owners)
        {
            var others = owners.Where(owner => owner != Owner(id)).Select(owner => Gta6ModsOwners.Describe(mods, owner)).Distinct().ToList();
            if (others.Count > 0)
                warnings.Add($"{what} is changed by {string.Join(" and ", others)} too: the one loaded later wins in the game (your own edits always do).");
        }
    }

    static Gta6VehiclePackManifest VehicleManifest(string file)
    {
        using var zip = ZipFile.OpenRead(file);
        using var stream = (zip.GetEntry("manifest.json") ?? throw new InvalidDataException($"{Path.GetFileName(file)} is not a vehicle pack (no manifest.json).")).Open();
        return JsonSerializer.Deserialize<Gta6VehiclePackManifest>(stream, Gta6PortOptions.Json)
            ?? throw new InvalidDataException($"{Path.GetFileName(file)} has an empty manifest.");
    }

    static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

    // The ped installer's progress as lines (not kept in the log: it reports every part).
    sealed class ForwardProgress(IProgress<string>? to) : IProgress<Gta6ImportProgress>
    {
        public void Report(Gta6ImportProgress value) => to?.Report(value.Message);
    }
}
