using OpenSix.Core.Archives.Rpf9;

namespace OpenSix.Core.Formats.Gta6.Port;

public static partial class Gta6WeaponPort
{
    static readonly string[] Owners = [MetadataOwner, TextOwner, ModelsOwner, SoundsOwner];

    // Ports into a folder that is thrown away, and packs what came out.
    static IReadOnlyList<string> MakePack(string pack, Func<string, (IReadOnlyList<string> Log, IReadOnlyList<Gta6WeaponAddon> Added)> port)
    {
        string folder = Directory.CreateTempSubdirectory("opensix-weapon-pack-").FullName;
        try
        {
            var (log, added) = port(folder);
            // A weapon two of the mods define is the last one's.
            Gta6WeaponPack.Write(pack, [.. added.Reverse().DistinctBy(w => w.Name, StringComparer.OrdinalIgnoreCase).Reverse()], Path.Combine(folder, Gta6ModsPaths.WeaponModels));
            return log;
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// Installs the weapons of packs (<see cref="Gta6WeaponPack"/>), each in place of an installed one of its name, and rebuilds
    /// all addon weapons once. A pack's model is built for the weapon it was made from, so it goes on that one or is refused.
    /// </summary>
    public static IReadOnlyList<string> InstallPacks(IReadOnlyList<string> packs, string gameFolder, string modsFolder, Rpf9Keys keys)
    {
        var log = Gta6ModsLayout.Prepare(modsFolder).ToList();
        var template = new Lazy<byte[]>(() => Gta6WeaponSounds.Template(gameFolder, keys));
        var arriving = packs.SelectMany(Gta6WeaponPack.Read).Select(w => (w.Addon, Files: w.Addon.OwnShot ? WithBank(w.Addon.Name, w.Files, template.Value) : w.Files)).ToList();
        var stock = new Gta6StockWeapons(gameFolder, keys);
        var state = Arrange([.. arriving.Select(w => w.Addon)], stock, modsFolder, []);
        Gta6ModsArchive.Need(modsFolder, Archives(state.Weapons.Any(w => w.Sound != null)));
        var kept = arriving.ToDictionary(w => w.Addon.Name, w => FilesIn(KeptFolder(modsFolder, w.Addon.Name)), StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var (addon, files) in arriving)
                Keep(modsFolder, addon.Name, files);
            log.AddRange(Rebuild(stock, gameFolder, modsFolder, keys, state));
            Save(modsFolder, state);
            log.AddRange(arriving.Select(w => $"{w.Addon.Name} \"{w.Addon.DisplayName}\" installed, on {w.Addon.Donor}."));
            return log;
        }
        catch (Exception error)
        {
            foreach (var (name, files) in kept)
                Keep(modsFolder, name, files);
            // Nothing was changed yet when no weapon has anything in the mods folder.
            if (Owners.Any(owner => Rpf9Manifest.Find(modsFolder, owner) != null))
                PutBack(error);
            throw;
        }

        void PutBack(Exception error)
        {
            try
            {
                Rebuild(stock, gameFolder, modsFolder, keys, Load(modsFolder));
            }
            catch (Exception second) when (second is InvalidDataException or InvalidOperationException or IOException or UnauthorizedAccessException or NotSupportedException or KeyNotFoundException)
            {
                throw new InvalidOperationException($"{error.Message} The weapons installed before could not be put back ({second.Message}); installing or removing any weapon tries again.", error);
            }
        }
    }

    /// <summary>
    /// Why these packs can't be installed, or null when they can. <paramref name="leaving"/> are installed weapons that go first.
    /// </summary>
    public static string? Refusal(IReadOnlyList<string> packs, string gameFolder, string modsFolder, Rpf9Keys keys, IReadOnlyCollection<string> leaving)
    {
        try
        {
            Arrange([.. packs.SelectMany(Gta6WeaponPack.List)], new Gta6StockWeapons(gameFolder, keys), modsFolder, leaving);
            return null;
        }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException or NotSupportedException or KeyNotFoundException)
        {
            return error.Message;
        }
    }

    // The installed weapons with the arriving ones, each on its donor. Throws when they can't all be installed.
    static Gta6WeaponAddonState Arrange(IReadOnlyList<Gta6WeaponAddon> arriving, Gta6StockWeapons stock, string modsFolder, IReadOnlyCollection<string> leaving)
    {
        var state = Load(modsFolder);
        state.Weapons.RemoveAll(w => leaving.Contains(w.Name, StringComparer.OrdinalIgnoreCase));
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var addon in arriving)
        {
            if (!names.Add(addon.Name))
                throw new InvalidDataException($"Two weapons are named {addon.Name}.");
            var existing = state.Weapons.FirstOrDefault(w => string.Equals(w.Name, addon.Name, StringComparison.OrdinalIgnoreCase));
            addon.Order = existing?.Order ?? state.Weapons.Select(w => w.Order).DefaultIfEmpty(FirstOrder - 1).Max() + 1;
            addon.ChosenDonor = addon.Donor;
            addon.Sound = addon.OwnShot ? Gta6WeaponSounds.BankName(addon.Name) : null;
            if (existing != null)
                state.Weapons.Remove(existing);
            // The game finds a model by its name alone.
            if (state.Weapons.FirstOrDefault(other => ModelsOf(other).Intersect(ModelsOf(addon), StringComparer.OrdinalIgnoreCase).Any()) is { } same)
                throw new InvalidOperationException($"{addon.Name} has a model of the same name as {same.Name}'s, so one would look like the other: uninstall {same.Name} first.");
            state.Weapons.Add(addon);
        }
        Place(stock, state);
        return state;
    }

    // A pack's files with the bank of the gunshot it brings in place of that.
    static Dictionary<string, byte[]> WithBank(string weapon, IReadOnlyDictionary<string, byte[]> files, byte[] template) =>
        new(files.Where(file => file.Key != Gta6WeaponSounds.ShotFile))
        {
            [Gta6WeaponSounds.BankName(weapon) + ".awc"] = Gta6WeaponSounds.Bank(template, Gta6WeaponSounds.OwnShot(files[Gta6WeaponSounds.ShotFile])),
        };

    static IEnumerable<string> ModelsOf(Gta6WeaponAddon weapon) => new[] { weapon.Model, weapon.Magazine?.Model }.OfType<string>();

    static Dictionary<string, byte[]> FilesIn(string folder) =>
        Directory.Exists(folder) ? Directory.GetFiles(folder).ToDictionary(file => Path.GetFileName(file), File.ReadAllBytes) : [];

    // Makes these files the ones kept for a weapon; none leaves it no folder.
    static void Keep(string modsFolder, string weapon, IReadOnlyDictionary<string, byte[]> files)
    {
        DeleteKept(modsFolder, weapon);
        if (files.Count == 0)
            return;
        Directory.CreateDirectory(KeptFolder(modsFolder, weapon));
        foreach (var (name, data) in files)
            File.WriteAllBytes(Path.Combine(KeptFolder(modsFolder, weapon), name), data);
    }
}
