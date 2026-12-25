using System.Text.RegularExpressions;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// Ported weapons as one file to share (<c>.o6weapon</c>): their list, and each one's built models and pictures. It has nothing
/// of GTA V's own: no parts a mod leaves to GTA V, and no gunshot but one given for it (<see cref="Gta6WeaponAddon.OwnShot"/>). <see cref="Gta6WeaponPort.InstallPacks"/> installs it.
/// </summary>
public sealed partial class Gta6WeaponPack
{
    public const string Extension = ".o6weapon";
    const int CurrentFormat = 1;

    public int Format { get; set; } = CurrentFormat;
    public List<Gta6WeaponAddon> Weapons { get; set; } = [];

    [GeneratedRegex(@"^WEAPON_\w+\z", RegexOptions.IgnoreCase | RegexOptions.ECMAScript)]
    private static partial Regex WeaponName();

    [GeneratedRegex(@"^[a-z0-9_+-]+\z")]
    private static partial Regex ModelName();

    /// <summary>The files a weapon's folder has for it, by name.</summary>
    static IEnumerable<string> FilesOf(Gta6WeaponAddon weapon)
    {
        IEnumerable<string> Levels(string model) => Gta6WeaponModels.Levels.Select(level => model + level + ".zdr");
        return [.. weapon.Model is { } model ? Levels(model) : [], .. weapon.MagazineFlags.Count > 0 ? Levels(weapon.Magazine!.Model!) : [],
            .. weapon.Pictures ? Gta6WeaponPictures.Files : [], .. weapon.OwnShot ? [Gta6WeaponSounds.ShotFile] : Array.Empty<string>()];
    }

    /// <summary>Writes a pack of weapons whose files are in <paramref name="folder"/>, a folder each.</summary>
    internal static void Write(string path, IReadOnlyList<Gta6WeaponAddon> weapons, string folder)
    {
        var pack = new Gta6WeaponPack { Weapons = [.. weapons] };
        Checked(path, pack);
        Gta6PackFile.Write(path, pack, weapons.SelectMany(weapon => FilesOf(weapon).Select(file => (Name: $"{weapon.Name}/{file}", File: Path.Combine(folder, weapon.Name, file))))
            .ToDictionary(file => file.Name, file => File.ReadAllBytes(file.File)));
    }

    /// <summary>The weapons of a pack, without their files.</summary>
    public static IReadOnlyList<Gta6WeaponAddon> List(string path) => Checked(path, Gta6PackFile.Read<Gta6WeaponPack>(path, "weapon", withFiles: false).Manifest);

    /// <summary>The weapons of a pack with their files, each model checked to be one.</summary>
    internal static IReadOnlyList<(Gta6WeaponAddon Addon, IReadOnlyDictionary<string, byte[]> Files)> Read(string path)
    {
        var (manifest, files) = Gta6PackFile.Read<Gta6WeaponPack>(path, "weapon");
        return [.. Checked(path, manifest).Select(weapon =>
        {
            var own = FilesOf(weapon).ToDictionary(file => file, file => Gta6PackFile.Take(files, path, $"{weapon.Name}/{file}"));
            CheckModel(weapon.Model, weapon.ModelFlags);
            if (weapon.MagazineFlags.Count > 0)
                CheckModel(weapon.Magazine!.Model, weapon.MagazineFlags);
            return (weapon, (IReadOnlyDictionary<string, byte[]>)own);

            void CheckModel(string? model, List<ulong> flags)
            {
                for (int i = 0; model != null && i < Gta6WeaponModels.Levels.Length; i++)
                    if (Gta6DrawableFile.Load(own[model + Gta6WeaponModels.Levels[i] + ".zdr"], flags[i], Gta6DrawableFile.DrawableKind).Issues is [var issue, ..])
                        throw new InvalidDataException($"{Path.GetFileName(path)}: the model {model}{Gta6WeaponModels.Levels[i]} can't be read: {issue}");
            }
        })];
    }

    // The names become file and folder names, and the numbers go into the game's data.
    static List<Gta6WeaponAddon> Checked(string path, Gta6WeaponPack pack)
    {
        Gta6PackFile.RequireFormat(pack.Format, CurrentFormat, path);
        string file = Path.GetFileName(path);
        if (pack.Weapons is not { Count: > 0 } weapons)
            throw new InvalidDataException($"{file} has no weapons.");
        foreach (var weapon in weapons)
        {
            bool model = weapon.Model == null || (ModelName().IsMatch(weapon.Model) && Whole(weapon.ModelFlags, weapon.ModelMinimum, weapon.ModelMaximum));
            bool magazine = weapon.MagazineFlags is { Count: 0 } || (weapon.Magazine?.Model is { } own && ModelName().IsMatch(own)
                && Whole(weapon.MagazineFlags, weapon.MagazineMinimum, weapon.MagazineMaximum));
            if (!WeaponName().IsMatch(weapon.Name ?? "") || !WeaponName().IsMatch(weapon.Donor ?? "") || !model || !magazine)
                throw new InvalidDataException($"{file} has a weapon that can't be used (\"{weapon.Name}\").");
        }
        return weapons;

        static bool Whole(List<ulong>? flags, float[]? minimum, float[]? maximum) =>
            flags?.Count == Gta6WeaponModels.Levels.Length && Gta6PackFile.IsPoint(minimum) && Gta6PackFile.IsPoint(maximum);
    }
}
