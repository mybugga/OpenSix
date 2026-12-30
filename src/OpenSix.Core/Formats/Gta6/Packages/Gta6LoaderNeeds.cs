using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Mods;

namespace OpenSix.Core.Formats.Gta6.Packages;

/// <summary>The oldest mod loader that a package's items work with, and the first of them that needs it.</summary>
/// <param name="Together">How many items of its kind need it only because they are so many; 1 for one that does by itself.</param>
public sealed record Gta6LoaderNeed(Version Version, Gta6ModPackageItem Item, int Together = 1);

/// <summary>
/// Which mod loader mod packages need. Every kind of item needs one, each from the release that first brought what it uses. A
/// package notes the oldest it works with (<see cref="Gta6ModPackageManifest.MinModLoader"/>), and one from before that note has it
/// worked out. Installing can need a newer one for itself (<see cref="Gta6ModsArchive.Need"/>).
/// </summary>
public static class Gta6LoaderNeeds
{
    static readonly Version
        // Files of the mods folder in place of the game's own, and *.asi plugins.
        Files = new(0, 3, 0),
        // A list of changes for each mod.
        Lists = new(0, 5, 0),
        // Archives with many added entries, lists of the game that grow past their place, the console's commands for clothes and
        // effects, and ScriptHookVI.
        Additions = new(0, 7, 0),
        Scenes = new(0, 8, 0);

    /// <summary>What items need, and because of which; null when there are none.</summary>
    /// <param name="file">Gives the place on the disk of a file that an item names; null when it has none.</param>
    public static Gta6LoaderNeed? Of(IEnumerable<Gta6ModPackageItem> items, Func<string, string?> file)
    {
        int particles = items.OfType<Gta6PackageParticlesItem>().Count();
        return items.Select(item => item is Gta6PackageParticlesItem && particles > Gta6ParticleInstaller.MostWithOldLoader
            ? new Gta6LoaderNeed(Gta6ParticleInstaller.LoaderForMore, item, particles) : new Gta6LoaderNeed(VersionFor(item, file), item)).MaxBy(need => need.Version);
    }

    /// <summary>The oldest mod loader a package works with: what its items need, or a newer one that its author asks for.</summary>
    public static Version? Of(Gta6ModPackageManifest manifest, Func<string, string?> file) =>
        new[] { Read(manifest.MinModLoader), Of(manifest.Items, file)?.Version }.Max();

    /// <summary>The same for a package that is there.</summary>
    public static Version? Of(Gta6ModPackage package) => Of(package.Manifest, package.ExtractIfThere);

    /// <summary>A version as people write it, "0.10" too; null when it is none.</summary>
    public static Version? Read(string? text) => Version.TryParse(text, out var version) ? new(version.Major, version.Minor, Math.Max(version.Build, 0)) : null;

    static Version VersionFor(Gta6ModPackageItem item, Func<string, string?> file)
    {
        // (An item that was written by hand can name none.)
        string? Place(string? name) => string.IsNullOrWhiteSpace(name) ? null : file(name);
        return item switch
        {
            Gta6PackageTextureItem => Files,
            Gta6PackageAsiItem asi => Place(asi.File) is { } plugin && ModsFolder.UsesScriptHook(plugin) ? Additions : Files,
            Gta6PackageReplaceItem => Lists,
            Gta6PackagePedItem ped => ped.Clothes ?? (Place(ped.File) is { } pack && Gta6ModelPack.IsClothes(pack)) ? Additions : Lists,
            Gta6PackageAnimationItem animation => animation.Scene == null ? Lists : Scenes,
            _ => Additions,
        };
    }
}
