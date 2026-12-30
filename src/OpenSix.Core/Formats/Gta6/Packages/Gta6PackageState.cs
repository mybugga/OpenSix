using System.Text.Json;
using OpenSix.Core.Formats.Gta6.Port;

namespace OpenSix.Core.Formats.Gta6.Packages;

/// <summary>Something an installed package's item made, as <see cref="Gta6PackageInstaller"/> takes it out again.</summary>
/// <param name="Type">The item's type.</param>
/// <param name="Name">What it made: the ped's, vehicle's, prop's, weapon's or dictionary's name, the replaced entry's path, the texture's name
/// hash, the ASI folder file's name.</param>
/// <param name="File">The game's file it changed, relative to the mods folder (a replacement's archive, a texture's database).</param>
/// <param name="Sha256">What an ASI file was when the item wrote it: it is only deleted while it still is.</param>
public sealed record Gta6PackageRecord(string Type, string Name, string? File = null, string? Sha256 = null);

/// <summary>A package installed in a mods folder.</summary>
public sealed class Gta6InstalledPackage
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string Author { get; set; } = "";
    public DateTime Installed { get; set; }
    /// <summary>The package's copy, relative to the mods folder (<see cref="Gta6ModsPaths.PackageFiles"/>).</summary>
    public string File { get; set; } = "";
    /// <summary>The items it has, in words (<see cref="Gta6ModPackageItem.Describe"/>).</summary>
    public List<string> Items { get; set; } = [];
    /// <summary>What its items made, in the order they made it (undone the other way round).</summary>
    public List<Gta6PackageRecord> Records { get; set; } = [];
    /// <summary>False while it installs, and after an install or uninstall that stopped part way (uninstall it to clean up).</summary>
    public bool Complete { get; set; }
}

/// <summary>The packages a mods folder holds (<see cref="Gta6ModsPaths.PackageState"/>).</summary>
public sealed class Gta6PackageState
{
    public int Version { get; set; } = 1;
    public List<Gta6InstalledPackage> Packages { get; set; } = [];

    public static Gta6PackageState Load(string modsFolder)
    {
        string path = Path.Combine(modsFolder, Gta6ModsPaths.PackageState);
        if (!System.IO.File.Exists(path))
            return new();
        try
        {
            return JsonSerializer.Deserialize<Gta6PackageState>(System.IO.File.ReadAllText(path), Gta6PortOptions.Json) ?? new();
        }
        catch (JsonException error)
        {
            throw new InvalidDataException($"{path} is damaged, so OpenSix can't tell which packages are installed ({error.Message}).", error);
        }
    }

    public void Save(string modsFolder) => WholeFile.Write(Path.Combine(modsFolder, Gta6ModsPaths.PackageState), JsonSerializer.Serialize(this, Gta6PortOptions.Json));

    /// <summary>The package with this id, or else this name (either in any case).</summary>
    public Gta6InstalledPackage? Find(string idOrName) =>
        Packages.FirstOrDefault(p => string.Equals(p.Id, idOrName, StringComparison.OrdinalIgnoreCase))
        ?? Packages.FirstOrDefault(p => string.Equals(p.Name, idOrName, StringComparison.OrdinalIgnoreCase));
}
