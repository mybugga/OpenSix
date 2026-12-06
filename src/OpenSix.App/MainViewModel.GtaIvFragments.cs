using System.IO;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.App.Viewers;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    bool TryOpenIvFragment(BrowserNode node)
    {
        if (TryOpenIvParticleEffects(node))
            return true;
        if (Game is not { Kind: GameKind.GtaIv or GameKind.Eflc } game ||
            Path.GetExtension(node.Name).ToLowerInvariant() is not (".wft" or ".wdr" or ".wdd"))
            return false;

        try
        {
            var (models, textures, collisions) = LoadIvModels(node, game, readCollisions: true);
            var viewer = new ModelViewerWindow(node.Name, models, textures, settings) { Owner = Application.Current.MainWindow };
            viewer.ConfigureIvTextureLoading(game.Folder, LegacyArchives);
            if (collisions != null)
                viewer.ConfigureIvFragmentCollisions(collisions);
            if (models.Any(HasAnimatedGeometry))
                viewer.ConfigureAnimationLoading(owner => PickIvAnimation(owner, node));
            viewer.Show();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or OverflowException)
        {
            StatusMessage = $"Can't open {node.Name}: {error.Message}";
        }
        return true;
    }

    (IReadOnlyList<Drawable> Models, TextureLookup Textures, WftCollisionData? Collisions) LoadIvModels(
        BrowserNode node, GameInstallation game, bool readCollisions = false)
    {
        byte[] bytes = ReadBytes(node) ?? throw new InvalidDataException("Could not read the model.");
        bool fragment = node.Name.EndsWith(".wft", StringComparison.OrdinalIgnoreCase);
        WftCollisionData? collisions = null;
        var models = fragment
            ? [readCollisions ? WftFragment.Load(bytes, node.Name, out collisions) : WftFragment.Load(bytes, node.Name)]
            : WftFragment.LoadDrawables(bytes, node.Name, hash => LegacyArchives?.FindPlacementName(hash));
        var textures = new TextureLookup(IvModelTextureCandidates(node, game, fragment), data => WtdTextureDictionary.Load(data).Dictionary);
        return (models, textures, collisions);
    }

    IEnumerable<(string Name, Func<byte[]> Load)> IvModelTextureCandidates(BrowserNode node, GameInstallation game, bool fragment)
    {
        string dictionaryName = Path.ChangeExtension(node.Name, ".wtd");
        var siblings = (node.Parent?.Children ?? [])
            .Where(candidate => candidate.Name.EndsWith(".wtd", StringComparison.OrdinalIgnoreCase)).ToArray();
        var matching = siblings.FirstOrDefault(candidate => candidate.Name.Equals(dictionaryName, StringComparison.OrdinalIgnoreCase));
        if (matching != null)
            yield return (matching.Name, () => ReadBytes(matching) ?? []);

        string vehicles = Path.Combine(game.Folder, "pc", "models", "cdimages", "vehicles.img");
        if (fragment && LegacyArchives is { } archives && File.Exists(vehicles))
            foreach (var dictionary in IvSharedVehicleTextureCandidates(vehicles, archives))
                yield return dictionary;

        foreach (var sibling in siblings.Where(candidate => !ReferenceEquals(candidate, matching)))
            yield return (sibling.Name, () => ReadBytes(sibling) ?? []);
    }

    static IEnumerable<(string Name, Func<byte[]> Load)> IvSharedVehicleTextureCandidates(string archivePath, LegacyArchiveSession archives)
    {
        foreach (string name in WftFragment.SharedVehicleTextureNames)
            yield return (name, () => LegacyPath.Extract(Path.Combine(archivePath, name), archives.Open));
    }
}
