using OpenSix.Core.Archives.Rpf9;

namespace OpenSix.Core.Formats.Gta6.Port;

public static partial class Gta6ObjectPort
{
    /// <summary>
    /// Installs the props of packs (<see cref="Gta6ObjectPack"/>), each in place of an installed one of its name or that replaces
    /// the same prop, and rebuilds once. When it fails, everything is as it was.
    /// </summary>
    public static IReadOnlyList<string> InstallPacks(IReadOnlyList<string> packs, string gameFolder, string modsFolder, Rpf9Keys keys)
    {
        var names = Rpf9Names.Shared();
        Gta6ModsLayout.Prepare(modsFolder);
        Gta6ModsWriter.NeedRoom(gameFolder, modsFolder, Levels);
        var arriving = packs.SelectMany(Gta6ObjectPack.Read).ToList();
        var log = new List<string>();
        var (state, places) = Arrange([.. arriving.Select(o => o.Addon)], gameFolder, modsFolder, keys, [], log);
        Directory.CreateDirectory(Path.Combine(modsFolder, Gta6ModsPaths.ObjectModels));
        var before = arriving.Select(o => ModelFile(modsFolder, o.Addon.Name)).ToDictionary(file => file, file => File.Exists(file) ? File.ReadAllBytes(file) : null);
        try
        {
            foreach (var (addon, data) in arriving)
                File.WriteAllBytes(ModelFile(modsFolder, addon.Name), data);
            log.AddRange(Rebuild(gameFolder, modsFolder, keys, state, places));
        }
        catch
        {
            foreach (var (file, data) in before)
                if (data == null)
                    File.Delete(file);
                else
                    File.WriteAllBytes(file, data);
            throw;
        }
        GC.KeepAlive(names);
        return log;
    }

    /// <summary>
    /// Why these packs can't be installed, or null when they can. <paramref name="leaving"/> are installed props that go first.
    /// </summary>
    public static string? Refusal(IReadOnlyList<string> packs, string gameFolder, string modsFolder, Rpf9Keys keys, IReadOnlyCollection<string> leaving)
    {
        var names = Rpf9Names.Shared();
        try
        {
            Arrange([.. packs.SelectMany(Gta6ObjectPack.List)], gameFolder, modsFolder, keys, leaving, []);
            return null;
        }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException or NotSupportedException)
        {
            return error.Message;
        }
        finally
        {
            GC.KeepAlive(names);
        }
    }

    /// <summary>The installed props that ones of a pack would take the place of: those of their names, or that replace the same prop.</summary>
    public static IReadOnlyList<Gta6ObjectAddon> InTheWay(string modsFolder, IReadOnlyList<Gta6ObjectAddon> arriving) =>
        [.. Load(modsFolder).Objects.Where(o => arriving.Any(a => SamePlace(a, o)))];

    /// <summary>Takes out the props of these names, rebuilding once.</summary>
    public static IReadOnlyList<string> Uninstall(IReadOnlyCollection<string> names, string gameFolder, string modsFolder, Rpf9Keys keys)
    {
        Gta6ModsLayout.Prepare(modsFolder);
        var state = Load(modsFolder);
        return Uninstall([.. state.Objects.Where(o => names.Contains(o.Name))], state, gameFolder, modsFolder, keys);
    }

    static bool SamePlace(Gta6ObjectAddon one, Gta6ObjectAddon other) => one.Name == other.Name || (one.Replaces != null && one.Replaces == other.Replaces);

    // The installed objects with the arriving ones, and the archive each goes to. Throws when they can't all be installed.
    static (Gta6ObjectAddonState State, List<(Gta6ObjectAddon Addon, string Archive)> Places) Arrange(IReadOnlyList<Gta6ObjectAddon> arriving, string gameFolder, string modsFolder,
        Rpf9Keys keys, IReadOnlyCollection<string> leaving, List<string> log)
    {
        for (int i = 0; i < arriving.Count; i++)
            if (arriving.Take(i).FirstOrDefault(other => SamePlace(other, arriving[i])) is { } twin)
                throw new InvalidDataException(twin.Name == arriving[i].Name ? $"Two props are named {twin.Name}." : $"{twin.Name} and {arriving[i].Name} both replace {twin.Replaces}.");
        if (GamesOwn(gameFolder, keys, arriving.Where(o => o.Replaces == null).Select(o => o.Name)) is { Count: > 0 } taken)
            throw new InvalidOperationException($"The game has a prop {taken.Order(StringComparer.Ordinal).First()} of its own, so the pack's can't have that name.");
        var state = Load(modsFolder);
        state.Objects.RemoveAll(o => leaving.Contains(o.Name) || arriving.Any(a => SamePlace(a, o)));
        state.Objects.AddRange(arriving);
        return (state, Places(gameFolder, keys, state, log));
    }
}
