using System.IO;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.App.Viewers;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.MaxPayne3;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    static readonly string[] MaxPayneWeaponTextures =
        ["wepshare.wtd", "srshare.wtd", "sgshare.wtd", "sbshare.wtd", "pishare.wtd", "mgshare.wtd", "arshare.wtd", "ammoshare.wtd"];
    static readonly string[] MaxPayneVehicleTextures = ["vehshare.wtd", "monoshare.wtd"];
    static readonly string[] MaxPayneMultiplayerVehicleTextures = ["mpvehshare.wtd"];

    bool TryOpenMaxPayneDrawable(BrowserNode node)
    {
        if (TryOpenMaxPayneParticleEffects(node))
            return true;
        string extension = Path.GetExtension(node.Name).ToLowerInvariant();
        var session = LegacySessionFor(node);
        if (session?.Kind != GameKind.MaxPayne3 || extension is not (".wdr" or ".wdd" or ".wft"))
            return false;
        try
        {
            var bytes = ReadBytes(node) ?? throw new InvalidDataException("Could not read the drawable.");
            var models = MaxPayneDrawable.LoadAll(bytes, node.Name, session.FindPlacementName);
            bool vehicle = extension == ".wft" && models[0].Skeleton != null;
            string matchingName = Path.ChangeExtension(node.Name, ".wtd");
            var candidates = (node.Parent?.Children ?? [])
                .Where(sibling => Path.GetExtension(sibling.Name).Equals(".wtd", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(sibling => sibling.Name.Equals(matchingName, StringComparison.OrdinalIgnoreCase))
                .Select(sibling => (sibling.Name, (Func<byte[]>)(() => ReadBytes(sibling) ?? [])));
            var textures = new TextureLookup(candidates.Concat(MaxPayneSharedTextures(node, session, vehicle, extension)),
                MaxPayneDrawable.LoadTextures);
            new ModelViewerWindow(node.Name, models, textures, settings, separateFragmentMain: vehicle)
                { Owner = Application.Current.MainWindow }.Show();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or OverflowException)
        {
            StatusMessage = $"Can't open {node.Name}: {error.Message}";
        }
        return true;
    }

    static IEnumerable<(string Name, Func<byte[]> Load)> MaxPayneSharedTextures(BrowserNode node, LegacyArchiveSession session,
        bool vehicle, string extension)
    {
        var source = node.Ancestors().OfType<LegacyArchiveNode>().FirstOrDefault();
        string archive;
        IReadOnlyList<string> names;
        if (vehicle)
        {
            bool multiplayer = source?.DisplayPath.Contains("mpvehs", StringComparison.OrdinalIgnoreCase) == true;
            archive = multiplayer ? "mpvehshare.rpf" : "vehshare.rpf";
            names = multiplayer ? MaxPayneMultiplayerVehicleTextures : MaxPayneVehicleTextures;
        }
        else if (extension != ".wft" && source != null && source.Name.Contains("weapons", StringComparison.OrdinalIgnoreCase) &&
            source.Name.EndsWith(".rpf", StringComparison.OrdinalIgnoreCase))
        {
            archive = "weapons.rpf";
            names = MaxPayneWeaponTextures;
        }
        else
            yield break;

        string archivePath = Path.Combine(session.GameFolder, "pc", "models", "cdimages", archive);
        if (File.Exists(archivePath))
            foreach (string name in names)
                yield return (name, () => LegacyPath.Extract(Path.Combine(archivePath, name), session.Open));
    }
}
