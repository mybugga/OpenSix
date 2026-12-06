using System.Security.Cryptography;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.Core.Tests;

public class Gta6TextureDictionaryTests
{
    static string Gta6Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    sealed class Gta6TexturesFactAttribute : FactAttribute
    {
        public Gta6TexturesFactAttribute()
        {
            if (!File.Exists(Path.Combine(Gta6Folder, "textures.rpf")) || !File.Exists(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName)))
                Skip = "The GTA VI Xbox Series files are not available.";
        }
    }

    [Gta6TexturesFact]
    public void UndoesTheXboxTilingOfEveryTextureInTexturesRpf()
    {
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
        using var archive = Rpf9Archive.Open(Path.Combine(Gta6Folder, "textures.rpf"), keys);
        int dictionaries = 0, textures = 0;
        var issues = new List<string>();
        foreach (var nestedEntry in archive.Entries.Where(entry => entry.IsArchive))
        {
            using var nested = archive.OpenNested(nestedEntry);
            foreach (var entry in nested.Entries.Where(entry => entry.IsResource && entry.Flags == Gta6TextureDictionary.ResourceKind))
            {
                var dictionary = Gta6TextureDictionary.Load(nested.Extract(entry), entry.ResourceFlags!.Value);
                dictionaries++;
                textures += dictionary.Dictionary.Textures.Count;
                issues.AddRange(dictionary.Issues);
                // Every texture's tiled layout accounts for exactly the bytes the record stores (checked while reading).
                Assert.All(dictionary.Dictionary.Textures, texture => Assert.Equal(texture.GetLevelOffset(texture.Levels) * texture.SurfaceCount, texture.Data.Length));
            }
        }
        Assert.Equal(1365, dictionaries);
        Assert.True(textures > 4000, $"only {textures} textures");
        // Formats the viewer does not decode yet (half floats and a few others) are the only issues.
        Assert.All(issues, issue => Assert.Contains("unsupported DXGI format", issue));
        Assert.True(issues.Count < textures / 10, $"{issues.Count} issues");

        // The first dictionary's decal matches the reference decoder (gta6 ztd6.py) byte for byte.
        using var first = archive.OpenNested(archive.Entries.First(entry => entry.IsArchive));
        var ztd = first.Entries.Single(entry => entry.IsResource && entry.Flags == Gta6TextureDictionary.ResourceKind);
        var decal = Gta6TextureDictionary.Load(first.Extract(ztd), ztd.ResourceFlags!.Value).Dictionary.Textures.Single(texture => texture.Name == "pistol_glass_crack_decals");
        Assert.Equal((512, 512, 8), (decal.Width, decal.Height, decal.Levels));
        Assert.Equal("5DE315D14D94BFF87C8A3FD45B730D78D68FB797952C458A571C3B80B8245B5A",
            Convert.ToHexString(SHA256.HashData(decal.Data.AsSpan(0, decal.GetLevelSize(0)))));
    }
}
