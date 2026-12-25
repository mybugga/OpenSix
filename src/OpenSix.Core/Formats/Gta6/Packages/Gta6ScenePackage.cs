using System.Security.Cryptography;
using System.Text;

namespace OpenSix.Core.Formats.Gta6.Packages;

/// <summary>
/// A scene of the builder as one file to share (<c>.o6mod</c>): its clips, the scene file with which the in-game console plays them
/// together (<see cref="Gta6SceneFile"/>), and the effects made for it.
/// </summary>
public static class Gta6ScenePackage
{
    const string FirstVersion = "1.0", NoAuthor = "Unknown";

    /// <summary>
    /// Writes the package. One of the same scene and author has the same id wherever it is written, so that it takes the older one's
    /// place where that is installed. Over an older one it keeps that one's id, and its version when none is given. Another mod's
    /// package is never written over.
    /// </summary>
    /// <param name="built">The scene's clips, as <see cref="Gta6AnimationImporter"/> builds them.</param>
    /// <param name="scene">How they are played together, as <see cref="Gta6SceneFile.Write"/> says it.</param>
    /// <param name="effects">The effects made for the scene, with what the in-game menu calls each.</param>
    /// <param name="ported">The ported vehicles and props of the scene (<see cref="Gta6SceneModels.PortedIn"/>): the package doesn't bring them, but says that they are needed.</param>
    public static Gta6ModPackageManifest Write(string path, Gta6AnimationProject project, (byte[] Data, ulong Flags, IReadOnlyList<Gta6ImportedClip> Clips) built,
        string scene, IReadOnlyList<(Gta6BuiltParticles Built, string Label)> effects, IReadOnlyList<string> ported, string? version = null)
    {
        string dictionary = project.DictionaryName, author = project.Author ?? NoAuthor;
        string id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"OpenSix scene {dictionary} by {author}"))[..16]).ToString("D");
        if (File.Exists(path))
        {
            using var old = Gta6ModPackage.Open(path);
            if (!IsOf(old.Manifest, dictionary))
                throw new InvalidOperationException($"{path} is another mod package: choose another file.");
            (id, version) = (old.Manifest.Id, version ?? old.Manifest.Version);
        }
        string folder = Directory.CreateTempSubdirectory("opensix-scene-").FullName;
        var files = new Dictionary<string, string>();
        string Put(string name, byte[] data)
        {
            string file = Path.Combine(folder, name), placed = Gta6ModPackage.ContentFolder + name;
            File.WriteAllBytes(file, data);
            files[placed] = file;
            return placed;
        }
        try
        {
            var manifest = new Gta6ModPackageManifest
            {
                Id = id, Name = project.Name, Version = version ?? FirstVersion, Author = author,
                Description = $"An animation for GTA VI. Type animscene {dictionary} in the in-game console to play it."
                    + (ported.Count == 0 ? "" : $" It needs these mods too: {string.Join(", ", ported)}."),
                Items =
                [
                    new Gta6PackageAnimationItem(dictionary, Put(dictionary + ".zcd", built.Data), built.Flags,
                        [.. Gta6AnimationImporter.Catalog(built.Clips, "", "").Select(clip => new Gta6PackageClip(clip.Clip, clip.Label))],
                        Scene: Put(dictionary + ".txt", Encoding.UTF8.GetBytes(scene))),
                    .. effects.Select(effect => new Gta6PackageParticlesItem(effect.Built.Dictionary, Put(effect.Built.Dictionary + ".zpt", effect.Built.Data),
                        effect.Built.Flags, effect.Label)),
                ],
            };
            Gta6ModPackageWriter.Write(path, manifest, files);
            return manifest;
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // Whether a package has this scene in it and nothing that a scene doesn't bring.
    static bool IsOf(Gta6ModPackageManifest manifest, string dictionary) =>
        manifest.Items.OfType<Gta6PackageAnimationItem>().Select(item => item.Dictionary).SequenceEqual([dictionary]) &&
        manifest.Items.All(item => item is Gta6PackageAnimationItem or Gta6PackageParticlesItem);
}
