using System.Text.RegularExpressions;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// Ported props as one file to share (<c>.o6prop</c>): their list and their built models. It has nothing of GTA V's own.
/// <see cref="Gta6ObjectPort.InstallPacks"/> installs it.
/// </summary>
public sealed partial class Gta6ObjectPack
{
    public const string Extension = ".o6prop";
    const int CurrentFormat = 1;

    public int Format { get; set; } = CurrentFormat;
    public List<Gta6ObjectAddon> Objects { get; set; } = [];

    [GeneratedRegex(@"^[a-z0-9_]+\z")]
    private static partial Regex Name();

    static string FileOf(Gta6ObjectAddon addon) => $"models/{addon.Name}.zdr";

    public static void Write(string path, IReadOnlyList<(Gta6ObjectAddon Addon, byte[] Data)> objects) =>
        Gta6PackFile.Write(path, new Gta6ObjectPack { Objects = [.. objects.Select(o => o.Addon)] }, objects.ToDictionary(o => FileOf(o.Addon), o => o.Data));

    /// <summary>The props of a pack, without their models.</summary>
    public static IReadOnlyList<Gta6ObjectAddon> List(string path) => Checked(path, Gta6PackFile.Read<Gta6ObjectPack>(path, "prop", withFiles: false).Manifest);

    /// <summary>The props of a pack with their models, each checked to be one.</summary>
    internal static IReadOnlyList<(Gta6ObjectAddon Addon, byte[] Data)> Read(string path)
    {
        var (manifest, files) = Gta6PackFile.Read<Gta6ObjectPack>(path, "prop");
        return [.. Checked(path, manifest).Select(addon =>
        {
            byte[] data = Gta6PackFile.Take(files, path, FileOf(addon));
            return Gta6DrawableFile.Load(data, addon.Flags, Gta6DrawableFile.DrawableKind).Issues is [var issue, ..]
                ? throw new InvalidDataException($"{Path.GetFileName(path)}: the model of {addon.Name} can't be read: {issue}") : (addon, data);
        })];
    }

    // The names become file names, and the numbers go into the game's data.
    static List<Gta6ObjectAddon> Checked(string path, Gta6ObjectPack pack)
    {
        Gta6PackFile.RequireFormat(pack.Format, CurrentFormat, path);
        string file = Path.GetFileName(path);
        if (pack.Objects is not { Count: > 0 } objects)
            throw new InvalidDataException($"{file} has no props.");
        foreach (var addon in objects)
            if (!Name().IsMatch(addon.Name ?? "") || (addon.Replaces != null && !Name().IsMatch(addon.Replaces))
                || !Gta6PackFile.IsPoint(addon.Minimum) || !Gta6PackFile.IsPoint(addon.Maximum) || !float.IsFinite(addon.DrawDistance))
                throw new InvalidDataException($"{file} has a prop that can't be used (\"{addon.Name}\").");
        return objects;
    }
}
