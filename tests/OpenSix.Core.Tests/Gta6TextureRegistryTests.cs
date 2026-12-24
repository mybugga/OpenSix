using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.Core.Tests;

/// <summary>New textures in the lists the game's parts take theirs from (<see cref="Gta6TextureRegistry"/>).</summary>
public class Gta6TextureRegistryTests
{
    const uint Materials = 0x3F87D01A, AverageColour = 0x8E9261BB, MaskFlag = 0xB03B6E39;

    static string Gta6Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    sealed class Gta6GameTheoryAttribute : TheoryAttribute
    {
        public Gta6GameTheoryAttribute()
        {
            if (!File.Exists(Path.Combine(Gta6Folder, "packs.rpf")) || !File.Exists(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName)))
                Skip = "The GTA VI Xbox Series files are not available.";
        }
    }

    static Dictionary<ulong, (uint Colour, bool Mask)> Entries(byte[] file, uint map) =>
        Gta6PsoNode.Root(Gta6Pso.Load(file)).Field(map).Items().ToDictionary(item => item.Key.UInt64,
            item => (item.Value.Field(AverageColour).UInt32, item.Value.Field(MaskFlag).UInt32 != 0));

    // Colour maps go into the colour maps' list and are no masks, whatever the entry they are modelled on is (the first of
    // the tops' list is a mask); normal maps go into their own. A shirt whose normal map was listed as a colour map was
    // dark all over in the game. The smallest lists have to grow for the new ones.
    [Gta6GameTheory]
    [InlineData("t", true)]
    [InlineData("s", false)]
    [InlineData("e", false)]
    public void ColourAndNormalMapsGoIntoTheirOwnLists(string archive, bool firstIsMask)
    {
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
        using var packs = Rpf9Archive.Open(Path.Combine(Gta6Folder, "packs.rpf"), keys);
        ulong path = Rpf9Names.Hash(Gta6TextureRegistry.FileOf("metapeds_" + archive));
        var file = packs.Extract(packs.Entries.First(e => !e.IsArchive && !e.IsResource && e.NameHash == path));
        var (colours, normals) = (Entries(file, Gta6TextureRegistry.TextureMap), Entries(file, Gta6TextureRegistry.NormalMap));
        var materials = Gta6TextureRegistry.Slots(file, Materials);
        Assert.Equal(firstIsMask, colours.First().Value.Mask);
        Assert.Contains(colours.Values, value => value.Mask);

        var added = Enumerable.Range(0, 80).Select(i => new Gta6TextureRegistry.ListedTexture(Rpf9Names.Hash($"test_{i}"), 0xFF000000u + (uint)i, i % 2 == 1)).ToList();
        var output = Gta6TextureRegistry.AddTextures(file, added);

        var (coloursAfter, normalsAfter) = (Entries(output, Gta6TextureRegistry.TextureMap), Entries(output, Gta6TextureRegistry.NormalMap));
        Assert.Equal((colours.Count + 40, normals.Count + 40), (coloursAfter.Count, normalsAfter.Count));
        Assert.All(added.Where(t => !t.Normal), t => Assert.Equal((t.Colour, false), coloursAfter[t.Hash]));
        Assert.All(added.Where(t => t.Normal), t => Assert.Equal((0u, false), normalsAfter[t.Hash]));
        Assert.All(colours, entry => Assert.Equal(entry.Value, coloursAfter[entry.Key]));
        Assert.All(normals, entry => Assert.Equal(entry.Value, normalsAfter[entry.Key]));
        Assert.Equal(materials, Gta6TextureRegistry.Slots(output, Materials));
        Assert.True(Gta6Pso.Load(output).ChecksumValid);
        Assert.Same(file, Gta6TextureRegistry.AddTextures(file, []));
    }
}
