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
/// <param name="ModsSupportMissing">The runner was found and OpenSix's plugin isn't beside it (offer to install it).</param>
/// <param name="Installed">The version of the package already installed, which the install replaces.</param>
public sealed record Gta6PackageCheck(IReadOnlyList<string> Problems, IReadOnlyList<string> Warnings, bool ModsSupportMissing, Gta6InstalledPackage? Installed)
{
    /// <summary>The plugin beside the runner is an older one that has no room for the package (offer to update it).</summary>
    public bool ModsSupportTooOld { get; init; }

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
/// <list type="bullet">
/// <item>ped, vehicle: <see cref="Gta6AddonInstaller"/>, <see cref="Gta6VehicleInstaller"/> (uninstalled by name);</item>
/// <item>prop, weapon: <see cref="Gta6ObjectPort.InstallPacks"/>, <see cref="Gta6WeaponPort.InstallPacks"/>, never over an
/// installed one of the same name (all of a package's are uninstalled at once);</item>
/// <item>animation: <see cref="Gta6AnimationImporter.Install"/> / <see cref="Gta6AnimationImporter.Uninstall"/>;</item>
/// <item>replace: <see cref="Gta6ModsEdits"/> under the package's own owner (<see cref="Owner"/>, layer
/// <see cref="Rpf9ManifestLayer.Packages"/>), all taken back at once by <see cref="Gta6ModsEdits.RemoveOwner"/>;</item>
/// <item>texture: written in place in the database's copy, the blocks it overwrote saved under
/// <see cref="Gta6ModsPaths.PackageBackups"/> and put back while the texture is still the package's;</item>
/// <item>asi: copied into <see cref="ModsFolder.RunnerAsiFolder"/>, deleted again while each file is as the package wrote it.</item>
/// </list>
/// Sounds and asset items are refused: they need a newer OpenSix.
/// </summary>
public static class Gta6PackageInstaller
{
    public const string OwnerPrefix = "package:";
    const string PedTextureFolder = "data/ttdb/peds/", GameRunning = "The game is running: close it, then try again.";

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
    static void Refuse(Gta6ModPackage package, Rpf9Keys? keys)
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
    }

    /// <summary>
    /// Installs a package (replacing an installed version of it) and gives what was done. Throws
    /// <see cref="Gta6PackageException"/> when an item fails, after taking out the items made before it (cancelling throws
    /// <see cref="OperationCanceledException"/> the same way).
    /// </summary>
    public static IReadOnlyList<string> Install(Gta6ModPackage package, string gameFolder, string modsFolder, Rpf9Keys? keys,
        IProgress<string>? progress = null, CancellationToken cancellation = default)
    {
        Refuse(package, keys);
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
            installed.Complete = true;
            state.Save(modsFolder);
            Say($"{manifest.Name} {manifest.Version} installed ({installed.Records.Count} change(s)).");
            return log;
        }
        catch (Exception error)
        {
            Say(error is OperationCanceledException ? "Cancelled: taking out what was installed." : $"Failed: {error.Message} Taking out what was installed.");
            bool clean = Remove(id, gameFolder, modsFolder, keys, Say, keepFile: fromStored);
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

        public void Record(Gta6PackageRecord record)
        {
            Installed.Records.Add(record);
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
                foreach (var item in items.Cast<Gta6PackageAnimationItem>())
                    InstallAnimation(context, item);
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

    static void InstallAnimation(Context context, Gta6PackageAnimationItem item)
    {
        context.Say($"Animation dictionary {item.Dictionary}.");
        var copying = new List<string>();
        Gta6VehicleInstaller.ModsCopy(context.Game, context.Mods, "anim.rpf", copying);
        context.SayAll(copying);
        string? scene = SceneOf(context.Package, item);
        var log = Gta6AnimationImporter.Install(context.Mods, context.RequiredKeys, item.Dictionary, context.Package.Read(item.File), item.Flags,
            [.. (item.Clips ?? []).Select(clip => (clip.Clip, clip.Label))], item.Archive, scene);
        context.Record(new Gta6PackageRecord("animation", item.Dictionary));
        context.SayAll(log);
        if (scene != null)
            context.Say($"In the game's console, animscene {item.Dictionary} plays its clips together.");
    }

    static string? SceneOf(Gta6ModPackage package, Gta6PackageAnimationItem item) => item.Scene == null ? null : Gta6SceneFile.Read(package.Read(item.Scene), item.Dictionary);

    static void InstallParticles(Context context, Gta6PackageParticlesItem item)
    {
        context.Say($"Particle dictionary {item.Dictionary}.");
        var built = Gta6ParticleAddon.Read(context.Package.Read(item.File), item.Flags);
        if (built.Dictionary != item.Dictionary)
            throw new InvalidDataException($"{item.File} is the dictionary {built.Dictionary}, not {item.Dictionary}.");
        var copying = new List<string>();
        Gta6VehicleInstaller.ModsCopy(context.Game, context.Mods, "data.rpf", copying);
        context.SayAll(copying);
        var log = Gta6ParticleInstaller.Install(context.Mods, context.RequiredKeys, built, item.Label ?? item.Dictionary);
        context.Record(new Gta6PackageRecord("particles", item.Dictionary));
        context.SayAll(log);
    }

    static void InstallReplacement(Context context, Gta6PackageReplaceItem item, Rpf9Names? names)
    {
        var copying = new List<string>();
        string archive = Gta6VehicleInstaller.ModsCopy(context.Game, context.Mods, item.Archive, copying);
        context.SayAll(copying);
        byte[] data = context.Package.Read(item.File);
        IReadOnlyList<int> location;
        ulong? flags = null;
        using (var found = Gta6ArchivePath.Open(Path.Combine(archive, item.Path.Replace('/', Path.DirectorySeparatorChar)), context.RequiredKeys, names))
        {
            location = found.Location;
            if (found.Entry.ResourceFlags is ulong old)
                flags = item.Flags ?? (data.LongLength == (long)(old & 0xFFFFFFF0) + (long)(old >> 32 & 0xFFFFFFF0) ? old : Gta6ModsWriter.GrownFlags(old, data.LongLength));
        }
        var (_, note) = Gta6ModsEdits.Replace(context.Mods, archive, location, data, context.RequiredKeys, flags, kind: null, Owner(context.Id), Rpf9ManifestLayer.Packages);
        context.Record(new Gta6PackageRecord("replace", item.Path, item.Archive));
        context.Say($"Replaced {item.Archive}/{item.Path} ({data.Length:N0} bytes{(flags is ulong f ? $", page flags {f:X16}" : "")}).");
        if (note != null)
            context.Say("Note: " + note);
    }

    static void InstallTexture(Context context, Gta6PackageTextureItem item)
    {
        string relative = Gta6ImportManifest.Normalize(item.Pack);
        ulong hash = item.Hash();
        string name = $"0x{hash:X16}";
        if (relative.StartsWith(PedTextureFolder, StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException($"{relative}: the ped texture databases are rebuilt by the ped installer, so a package can't replace their textures.");
        if (TextureOwner(context.State, relative, name, context.Id) is { } other)
            throw new InvalidOperationException($"{item.Texture} of {relative} is replaced by {other.Name} already: uninstall it first.");
        string copy = Gta6ImportManifest.EnsureCopy(context.Game, context.Mods, relative);
        var pack = Gta6TexturePack.Open(copy);
        var entry = pack.Find(hash) ?? throw new InvalidOperationException($"{relative} has no texture {item.Texture}.");
        byte[] pixels = ImageFile.ReadAs(context.Package.Extract(item.File), entry.Width, entry.Height, resize: false);
        var (offset, length) = pack.StoredRange(hash);
        string backup = Path.Combine(Gta6ModsPaths.PackageBackups, context.Id, $"{context.Installed.Records.Count}.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(context.Mods, backup))!);
        File.WriteAllBytes(Path.Combine(context.Mods, backup), ReadRange(copy, offset, length));
        try
        {
            Gta6TexturePack.ReplaceTexture(copy, hash, pixels, entry.Width, entry.Height);
        }
        catch
        {
            File.Delete(Path.Combine(context.Mods, backup));
            throw;
        }
        context.Record(new Gta6PackageRecord("texture", name, relative.Replace('/', '\\'), offset, backup, Hash(ReadRange(copy, offset, length))));
        context.Say($"Texture {item.Texture} of {relative} replaced.");
    }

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
    /// Takes an installed package's changes out in reverse; then, when every one came out, its row, its saved blocks and
    /// (unless <paramref name="keepFile"/>) its copy. What couldn't be taken out stays listed. Gives whether all came out.
    /// </summary>
    static bool Remove(string id, string gameFolder, string modsFolder, Rpf9Keys? keys, Action<string> say, bool keepFile)
    {
        var state = Gta6PackageState.Load(modsFolder);
        var package = state.Packages.First(p => p.Id == id);
        bool Undone(Gta6PackageRecord record)
        {
            try
            {
                Undo(record, id, gameFolder, modsFolder, keys, say);
                return true;
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                say($"Couldn't take out {record.Type} {record.Name}: {error.Message}");
                return false;
            }
        }
        var left = Enumerable.Reverse(package.Records).Where(record => !Undone(record)).Reverse().ToList();
        // Replacements of an item that failed before it was recorded.
        var replacements = new Gta6PackageRecord("replace", Owner(id));
        if (Gta6ModsEdits.Owners(modsFolder).Contains(Owner(id)) && !left.Any(r => r.Type == "replace") && !Undone(replacements))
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
        state.Packages.Remove(package);
        state.Save(modsFolder);
        string backups = Path.Combine(modsFolder, Gta6ModsPaths.PackageBackups, id);
        if (Directory.Exists(backups))
            Directory.Delete(backups, recursive: true);
        if (!keepFile && File.Exists(Path.Combine(modsFolder, package.File)))
            File.Delete(Path.Combine(modsFolder, package.File));
        say($"{package.Name} {package.Version} uninstalled.");
        return true;
    }

    static void Undo(Gta6PackageRecord record, string id, string gameFolder, string modsFolder, Rpf9Keys? keys, Action<string> say)
    {
        Rpf9Keys Keys() => keys ?? throw new InvalidOperationException("OpenSix's GTA VI keys are missing.");
        switch (record.Type)
        {
            case "ped" when Gta6AddonInstaller.Load(modsFolder).Packs.Any(p => p.Name == record.Name):
                foreach (string line in Gta6AddonInstaller.Uninstall(record.Name, gameFolder, modsFolder, Keys()))
                    say(line);
                break;
            case "vehicle" when Gta6VehicleInstaller.Load(modsFolder).Vehicles.Any(v => v.Name == record.Name):
                foreach (string line in Gta6VehicleInstaller.Uninstall(record.Name, gameFolder, modsFolder, Keys()))
                    say(line);
                break;
            // All of the package's at once: each time rebuilds the rest.
            case "prop" when StillThere("prop", Gta6ObjectPort.Load(modsFolder).Objects.Select(o => o.Name)) is { Count: > 0 } props:
                foreach (string line in Gta6ObjectPort.Uninstall(props, gameFolder, modsFolder, Keys()))
                    say(line);
                break;
            case "weapon" when StillThere("weapon", Gta6WeaponPort.Load(modsFolder).Weapons.Select(w => w.Name)) is { Count: > 0 } weapons:
                foreach (string line in Gta6WeaponPort.Uninstall(weapons, gameFolder, modsFolder, Keys()))
                    say(line);
                break;
            case "animation":
                foreach (string line in Gta6AnimationImporter.Uninstall(modsFolder, Keys(), record.Name))
                    say(line);
                break;
            case "particles" when Rpf9Manifest.Find(modsFolder, Gta6ParticleInstaller.GroupPrefix + record.Name) != null:
                foreach (string line in Gta6ParticleInstaller.Uninstall(modsFolder, Keys(), record.Name))
                    say(line);
                break;
            case "replace" when Gta6ModsEdits.Owners(modsFolder).Contains(Owner(id)):
                Gta6ModsEdits.RemoveOwner(modsFolder, Owner(id), Keys());
                say("The package's replacements were taken back.");
                break;
            case "texture":
                UndoTexture(record, gameFolder, modsFolder, say);
                break;
            case "asi":
                UndoAsi(record, gameFolder, say);
                break;
        }

        List<string> StillThere(string type, IEnumerable<string> installed)
        {
            var made = Gta6PackageState.Load(modsFolder).Packages.First(p => p.Id == id).Records.Where(r => r.Type == type).Select(r => r.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            return [.. installed.Where(made.Contains)];
        }
    }

    static void UndoTexture(Gta6PackageRecord record, string gameFolder, string modsFolder, Action<string> say)
    {
        string copy = Path.Combine(modsFolder, record.File!), backup = Path.Combine(modsFolder, record.Backup!);
        if (!File.Exists(copy))
        {
            say($"Texture {record.Name} of {record.File}: its copy is gone; nothing to put back.");
            return;
        }
        byte[] saved = File.Exists(backup) ? File.ReadAllBytes(backup) : GameBlocks(record, gameFolder);
        if (Hash(ReadRange(copy, record.Offset, saved.Length)) != record.Sha256)
            say($"Texture {record.Name} of {record.File} was changed since the package replaced it: left as it is.");
        else
        {
            using var file = new FileStream(copy, FileMode.Open, FileAccess.Write, FileShare.Read);
            file.Position = record.Offset;
            file.Write(saved);
            say($"Texture {record.Name} of {record.File} put back.");
        }
        if (File.Exists(backup))
            File.Delete(backup);
    }

    // The game's own blocks of a replaced texture, for when the saved ones are gone (users delete the backups folder).
    static byte[] GameBlocks(Gta6PackageRecord record, string gameFolder)
    {
        string source = Path.Combine(gameFolder, record.File!);
        var (offset, length) = Gta6TexturePack.Open(source).StoredRange(Convert.ToUInt64(record.Name, 16));
        if (offset != record.Offset)
            throw new InvalidOperationException($"its saved blocks are gone, and the game's {record.File} has it in another place (after a game update?).");
        return ReadRange(source, offset, length);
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
    /// no keys, mods support missing, items this OpenSix can't install, targets that aren't there) and warnings (what it
    /// takes the place of, a different game version, ASI plugins, the archive copies it makes).
    /// </summary>
    public static Gta6PackageCheck Check(Gta6ModPackage package, string gameFolder, string modsFolder, Rpf9Keys? keys, string? runnerFolder = null)
    {
        var manifest = package.Manifest;
        var problems = new List<string>(manifest.Validate(package.Has));
        var warnings = new List<string>();
        if (manifest.Items.Any(Unsupported))
            problems.Add(UnsupportedProblem(manifest));
        if (RunningRunner() != null)
            problems.Add(GameRunning);
        if (keys == null && NeedsKeys(manifest))
            problems.Add("OpenSix's GTA VI keys are missing: import them first.");
        bool supportMissing = false;
        string? runner = runnerFolder ?? RunningRunner() ?? ModsFolder.RecordedRunner(modsFolder);
        if (runner == null)
            warnings.Add("OpenSix couldn't find the game's runner to check its mods support (the game reads the mods folder through it).");
        else if (!new ModsFolder(gameFolder) { LoadedByRunner = true, RunnerFolder = runner }.IsRunnerPluginInstalled)
        {
            supportMissing = true;
            problems.Add("OpenSix's mods support isn't installed beside the game's runner: install it first.");
        }
        if (manifest.GameBuild is { Length: > 0 } build && GameBuild(gameFolder) is { } current && build != current)
            warnings.Add($"It was made for game version {build}; yours is {current}. It may not work.");

        var state = Gta6PackageState.Load(modsFolder);
        var old = Guid.TryParse(manifest.Id, out var guid) ? state.Packages.FirstOrDefault(p => p.Id == guid.ToString("D")) : null;
        var targets = new CheckTargets(package, gameFolder, modsFolder, keys, old, state, problems, warnings);
        if (problems.Count == 0)
            targets.Run();
        return new Gta6PackageCheck(problems, warnings, supportMissing, old) { ModsSupportTooOld = targets.ModsSupportTooOld };
    }

    // The item-by-item part of Check: what each item's target is now.
    sealed class CheckTargets(Gta6ModPackage package, string game, string mods, Rpf9Keys? keys, Gta6InstalledPackage? old, Gta6PackageState state,
        List<string> problems, List<string> warnings)
    {
        readonly string id = IdOf(package.Manifest);
        readonly HashSet<string> copies = new(StringComparer.OrdinalIgnoreCase);
        readonly List<string> pedFiles = [];

        public bool ModsSupportTooOld { get; private set; }

        bool OldMade(string type, string name) => old?.Records.Any(r => r.Type == type && string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase)) == true;

        public void Run()
        {
            var items = package.Manifest.Items;
            CheckPeds(items.OfType<Gta6PackagePedItem>());
            CheckVehicles(items.OfType<Gta6PackageVehicleItem>());
            CheckProps([.. items.OfType<Gta6PackagePropItem>().Select(item => package.Extract(item.File))]);
            CheckWeapons([.. items.OfType<Gta6PackageWeaponItem>().Select(item => package.Extract(item.File))]);
            foreach (var item in items.OfType<Gta6PackageAnimationItem>())
            {
                if (Rpf9Manifest.Find(mods, Gta6AnimationImporter.GroupPrefix + item.Dictionary) != null && !OldMade("animation", item.Dictionary))
                    warnings.Add($"An animation dictionary named {item.Dictionary} is installed already: the package's takes its place.");
                try
                {
                    SceneOf(package, item);
                }
                catch (Exception error) when (error is InvalidDataException or NotSupportedException)
                {
                    problems.Add(error.Message);
                }
                Copy("anim.rpf");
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
            CheckSpace();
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
            if (pedFiles.Count > 0 && Gta6AddonInstaller.Refusal(mods, pedFiles) is { } refusal)
                problems.Add(refusal);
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
            Copy("levels.rpf");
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
            foreach (string archive in Gta6WeaponPort.Archives(weapons.Any(w => w.OwnShot)))
                Copy(archive);
        }

        void CheckParticles(List<string> dictionaries)
        {
            if (dictionaries.Count == 0 || keys == null)
                return;
            foreach (string dictionary in dictionaries.Where(name => Rpf9Manifest.Find(mods, Gta6ParticleInstaller.GroupPrefix + name) != null && !OldMade("particles", name)))
                warnings.Add($"A particle dictionary named {dictionary} is installed already: the package's takes its place, and uninstalling the package takes it out.");
            if (Gta6ParticleInstaller.Refusal(game, mods, keys, dictionaries, OldNames("particles")) is { } refusal)
            {
                problems.Add(refusal.Message);
                ModsSupportTooOld = refusal.OldPlugin;
            }
            Copy("data.rpf");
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
                Copy("levels.rpf");
                Copy("packs.rpf");
                Copy("data.rpf");
            }
        }

        void CheckReplacement(Gta6PackageReplaceItem item, Rpf9Names? names)
        {
            if (keys == null)
                return;
            string copy = Path.Combine(mods, item.Archive), source = Path.Combine(game, item.Archive);
            string? archive = File.Exists(copy) ? copy : File.Exists(source) ? source : null;
            if (archive == null)
            {
                problems.Add($"The game has no {item.Archive}.");
                return;
            }
            Copy(item.Archive);
            try
            {
                using var found = Gta6ArchivePath.Open(Path.Combine(archive, item.Path.Replace('/', Path.DirectorySeparatorChar)), keys, names);
                if (found.Location.Count > 2)
                {
                    problems.Add($"{item.Archive}/{item.Path} is in an archive nested two deep; only files of an archive or of an archive in it can be replaced.");
                    return;
                }
                string entry = $"redirect {found.Archive.Header.ArchiveId:X16} {found.Archive.TablePlace(found.Entry).RecordAt:X} ";
                var others = Rpf9Manifest.Read(mods).Where(file => file.Owner != Owner(id) && file.Lines.Any(line => line.StartsWith(entry, StringComparison.Ordinal)))
                    .Select(file => file.Owner).ToList();
                if (others.Count > 0)
                    warnings.Add($"{item.Archive}/{item.Path} is changed by {string.Join(" and ", others)} too: the one loaded later wins in the game (your own edits always do).");
            }
            catch (Exception error) when (error is FileNotFoundException or InvalidOperationException or InvalidDataException)
            {
                problems.Add($"{item.Archive}/{item.Path}: {error.Message}");
            }
        }

        void CheckTexture(Gta6PackageTextureItem item)
        {
            string relative = Gta6ImportManifest.Normalize(item.Pack);
            ulong hash = item.Hash();
            if (relative.StartsWith(PedTextureFolder, StringComparison.OrdinalIgnoreCase))
            {
                problems.Add($"{relative}: the ped texture databases are rebuilt by the ped installer, so a package can't replace their textures.");
                return;
            }
            string copy = Path.Combine(mods, relative), source = Path.Combine(game, relative);
            if (!File.Exists(source))
            {
                problems.Add($"The game has no {relative}.");
                return;
            }
            if (Gta6TexturePack.Open(File.Exists(copy) ? copy : source).Find(hash) == null)
                problems.Add($"{relative} has no texture {item.Texture}.");
            if (TextureOwner(state, relative, $"0x{hash:X16}", id) is { } other)
                problems.Add($"{item.Texture} of {relative} is replaced by {other.Name} already: uninstall it first.");
            Copy(relative);
        }

        void Copy(string relative)
        {
            if (!File.Exists(Path.Combine(mods, relative)) && File.Exists(Path.Combine(game, relative)))
                copies.Add(relative);
        }

        // The archive copies the install makes (levels.rpf alone is about 75 GB).
        void CheckSpace()
        {
            var peds = pedFiles.Count > 0 ? Gta6AddonInstaller.Need(game, mods, pedFiles) : new Gta6SpaceNeed([]);
            var all = peds.Copies.UnionBy(Gta6ModsWriter.Missing(game, mods, copies), copy => copy.Name, StringComparer.OrdinalIgnoreCase).ToList();
            // With copies to make, 1 GB to spare in all.
            var need = new Gta6SpaceNeed(all, all.Count > 0 ? Math.Max(peds.Working, 768L << 20) : peds.Working);
            if (need.Copies.Count > 0)
                warnings.Add($"It copies {string.Join(", ", need.Copies.Select(copy => copy.Name))} into the mods folder first " +
                    $"({Gta6ModsWriter.Size(need.Copies.Sum(copy => copy.Length))}; the game's own stay as they are).");
            if (Gta6ModsWriter.NoRoom(mods, need) is { } problem)
                problems.Add(problem);
        }
    }

    // The installed package (other than this one) whose texture item replaced this texture.
    static Gta6InstalledPackage? TextureOwner(Gta6PackageState state, string relative, string name, string id) =>
        state.Packages.FirstOrDefault(p => p.Id != id && p.Records.Any(r => r.Type == "texture" && r.Name == name
            && string.Equals(Gta6ImportManifest.Normalize(r.File ?? ""), relative, StringComparison.OrdinalIgnoreCase)));

    static Gta6VehiclePackManifest VehicleManifest(string file)
    {
        using var zip = ZipFile.OpenRead(file);
        using var stream = (zip.GetEntry("manifest.json") ?? throw new InvalidDataException($"{Path.GetFileName(file)} is not a vehicle pack (no manifest.json).")).Open();
        return JsonSerializer.Deserialize<Gta6VehiclePackManifest>(stream, Gta6PortOptions.Json)
            ?? throw new InvalidDataException($"{Path.GetFileName(file)} has an empty manifest.");
    }

    static byte[] ReadRange(string path, long offset, long length)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var data = new byte[length];
        file.Position = offset;
        file.ReadExactly(data);
        return data;
    }

    static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

    // The ped installer's progress as lines (not kept in the log: it reports every part).
    sealed class ForwardProgress(IProgress<string>? to) : IProgress<Gta6ImportProgress>
    {
        public void Report(Gta6ImportProgress value) => to?.Report(value.Message);
    }
}
