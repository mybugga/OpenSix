using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Imaging;

namespace OpenSix.Core.Tests;

/// <summary>GTA VI ped parts coloured by their character kits and garment presets.</summary>
public class Gta6PedMaterialsTests
{
    static string Gta6Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    sealed class Gta6PedFactAttribute : FactAttribute
    {
        public Gta6PedFactAttribute()
        {
            if (!File.Exists(Path.Combine(Gta6Folder, "packs.rpf")) || !File.Exists(Path.Combine(Gta6Folder, "data.rpf")) ||
                !Directory.Exists(Path.Combine(Gta6Folder, "data", "ttdb")) || !File.Exists(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName)))
                Skip = "The GTA VI Xbox Series files are not available.";
        }
    }

    static Rpf9Keys? keys;
    static Rpf9Keys Keys => keys ??= Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
    static readonly Lazy<Gta6PedMaterials> materials = new(() => Gta6PedMaterials.Load(Gta6Folder, Keys));
    static readonly Lazy<Gta6TextureDatabase> database = new(() => new Gta6TextureDatabase(Gta6Folder));

    const string JasonHead = "player_story000_01_head_mr1_cau_000_m";
    const string JasonSweatshirt = "player_story000_01_sweatshirtcrewneck_mr1_000_regular_cc_un_long_full";
    const string JasonBoots = "player_story000_01_bootschelsea_mr1_000_mid_fh_full";
    const string MaleHands = "hand_mr1_000_nude_cull";
    const string JasonEyes = "player_story000_01_head_mr1_cau_000_m_eyes";

    static readonly Lazy<Gta6Ped> jason = new(() => Gta6PedAssembly.Load(Gta6Folder, Keys, Gta6ClipMatch.DefaultMaleBody,
        [JasonHead, JasonEyes, MaleHands, JasonSweatshirt, JasonBoots]));

    static Gta6Drawable Part(string name) => jason.Value.Sources.Single(part => part.Name == name);

    static (double R, double G, double B) MeanColour(Texture texture)
    {
        var pixels = BcDecoder.DecodeToBgra(texture);
        double r = 0, g = 0, b = 0;
        for (int i = 0; i < pixels.Length; i += 4)
            (b, g, r) = (b + pixels[i], g + pixels[i + 1], r + pixels[i + 2]);
        int count = pixels.Length / 4;
        return (r / count, g / count, b / count);
    }

    static int Colours(Texture texture) =>
        BcDecoder.DecodeToBgra(texture).Chunk(4).Select(pixel => BitConverter.ToUInt32(pixel)).Distinct().Take(256).Count();

    [Gta6PedFact]
    public void ReadsTheCharacterKitsAndGarmentPresets()
    {
        Assert.True(materials.Value.KitCount > 20_000, $"{materials.Value.KitCount} kits");
        Assert.True(materials.Value.GarmentPresetCount > 13_000, $"{materials.Value.GarmentPresetCount} garment presets");
        // A kit state names its drawable by path hash; the boots' state gives the placeholder albedo, their normal map and
        // material set.
        Assert.Contains((0x2E67967223889F9DUL, 0x0860DCDD43428322UL, 0x6DCCFC457A09C043UL), materials.Value.KitTextures(JasonBoots));
        // Jason's head is the base head shaped by his facial rig: the kit naming it in its properties gives his face.
        Assert.Contains(materials.Value.KitTextures(JasonHead), textures => textures.Albedo == 0xC85EE3B916769181UL);
        // A kit varying the boots carries the garment preset: brown leather on the upper (id 0), dark grey on the sole.
        var tints = materials.Value.GarmentTints(JasonBoots);
        Assert.NotNull(tints);
        Assert.Equal(8, tints.Length);
        Assert.Equal([0xFF070F25u, 0xFF142143u, 0xFF40669Eu, 0xFF597AAAu], tints[0]);
    }

    [Gta6PedFact]
    public void GivesJasonsHeadHisFaceAndHisEyesTheirOwnTexture()
    {
        var head = materials.Value.BaseColour(Part(JasonHead), 0, database.Value);
        Assert.NotNull(head);
        Assert.Equal(Gta6BaseColourSource.KitAlbedo, head.Source);
        Assert.Equal((512, 512), (head.Texture.Width, head.Texture.Height));
        Assert.True(Colours(head.Texture) > 200, "the face decodes to a flat colour");
        var (r, g, b) = MeanColour(head.Texture);
        Assert.True(r > g && g > b && r > 120, $"the face is not skin coloured ({r:F0}, {g:F0}, {b:F0})");

        var eyes = materials.Value.BaseColour(Part(JasonEyes), 0, database.Value);
        Assert.Equal(Gta6BaseColourSource.Diffuse, eyes?.Source);
    }

    [Gta6PedFact]
    public void ComposesJasonsClothesFromTheirGarmentPresets()
    {
        var sweatshirt = materials.Value.BaseColour(Part(JasonSweatshirt), 0, database.Value);
        Assert.NotNull(sweatshirt);
        Assert.Equal(Gta6BaseColourSource.Garment, sweatshirt.Source);
        // A dark grey sweatshirt: its tints are greys, worn lighter where the specular map's red channel says.
        Assert.True(Colours(sweatshirt.Texture) > 16, "the sweatshirt has no shading");

        var boots = materials.Value.BaseColour(Part(JasonBoots), 0, database.Value);
        Assert.NotNull(boots);
        Assert.Equal(Gta6BaseColourSource.Garment, boots.Source);
        var (r, g, b) = MeanColour(boots.Texture);
        Assert.True(r > b + 10, $"the boots are not brown ({r:F0}, {g:F0}, {b:F0})");

        // The bare hands' albedo is composed at run time (and the decodable one is BCPack): their average skin colour stands in.
        var hands = materials.Value.BaseColour(Part(MaleHands), 0, database.Value);
        Assert.Equal(Gta6BaseColourSource.AverageColour, hands?.Source);
    }

    [Gta6PedFact]
    public void DressesJasonInTheColoursOfHisDefaultOutfit()
    {
        var ped = Gta6PedAssembly.LoadDefault(Gta6Folder, Keys, female: false);
        var outfit = Gta6PedAssembly.OutfitParts(Gta6Folder, Keys, Gta6PedAssembly.JasonModel);
        var textures = materials.Value.Apply(ped, database.Value, outfit: outfit);
        Texture Colour(string part) => textures.Textures.Single(texture => texture.Name == ped.Drawables[ped.Parts.ToList().IndexOf(part)].Shaders[0].DiffuseTexture);

        // The outfit's kit gives the T-shirt a preset of white tints and the cargo shorts a khaki one.
        var (r, g, b) = MeanColour(Colour("tshirtcrewneck_mr1_012_regular_cc_un_short_full"));
        Assert.True(r > 200 && g > 200 && b > 180, $"the T-shirt is not white ({r:F0}, {g:F0}, {b:F0})");
        (r, g, b) = MeanColour(Colour("shortscargo_mr1_001_regular_mw_long_full"));
        Assert.True(r > b + 15 && g > b, $"the shorts are not khaki ({r:F0}, {g:F0}, {b:F0})");
        Assert.NotNull(Colour(JasonHead));
    }

    // Groom parts take their strand colours from the hair colour databases: the presets the outfit's groom colour kits give
    // their category (Jason's hair Color_S01_Brown_Dark_000, his stubble PLAYER_STORY000_01_Beard_001, Lucia's ponytail
    // Color_S01_Brown_Dark_001, her brows Brown_Dark_000 and lashes Eyelashes_Brown_Dark_000). Their strand textures are
    // brown, not white or grey.
    [Gta6PedFact]
    public void ColoursJasonsAndLuciasHairFromTheHairColourDatabases()
    {
        var hairColours = materials.Value.HairColours;
        Assert.NotNull(hairColours);
        Assert.Equal(484, hairColours.ColourCount);
        Assert.True(hairColours.PresetCount > 400, $"{hairColours.PresetCount} presets");
        var brown = hairColours.Colour(Hashing.GtaHash.Joaat("Brown_Dark_000"))!;
        Assert.Equal(new System.Numerics.Vector3(38, 31, 26), System.Numerics.Vector3.Round(brown.Colours[0] * 255));

        foreach (var (female, expected) in (ReadOnlySpan<(bool, (string Part, string Colour)[])>)[
            (false, [("cs_jason_haircaesar_mr1_000_straight_l02_non_sf_n_full", "Color_S01_Brown_Dark_000"),
                ("player_story000_01_beardstubble_mr1_000_straight_l02_m_full", "PLAYER_STORY000_01_Beard_Brown_Dark_000"),
                ("player_story000_01_browsflat_mr1_000_medium_m_full", "Brown_Dark_000"),
                ("player_story000_01_lashesnatural_mr1_000_full", "Eyelashes_Brown_Light_000")]),
            (true, [("player_story000_00_hairponytail_fr1_000_wavy_l08_non_sb_n_full", "Color_S01_Brown_Dark_003"),
                ("player_story000_00_browsangle_fr1_000_medium_n_full", "Brown_Dark_000"),
                ("player_story000_00_lashesnatural_fr1_000_full", "Eyelashes_Brown_Dark_000")]),
        ])
        {
            var ped = Gta6PedAssembly.LoadDefault(Gta6Folder, Keys, female);
            var (parts, kits) = Gta6PedAssembly.OutfitPartsAndKits(Gta6Folder, Keys, female ? Gta6PedAssembly.LuciaModel : Gta6PedAssembly.JasonModel);
            var textures = materials.Value.Apply(ped, database.Value, outfit: parts, outfitKits: kits);
            foreach (var (part, colour) in expected)
            {
                int index = ped.Parts.ToList().IndexOf(part);
                Assert.True(index >= 0, $"{part} is not worn");
                Assert.True(materials.Value.IsGroom(part));
                uint kit = parts.First(worn => worn.Drawable == Rpf9Names.Hash(part)).Kit;
                Assert.Equal(colour, materials.Value.HairColour(part, kit, kits)![0].Name);
                Assert.Equal(Gta6BaseColourSource.HairColour, materials.Value.BaseColour(ped.Sources[index], 0, database.Value, outfitKit: kit, outfitKits: kits)?.Source);
                var texture = textures.Textures.Single(texture => texture.Name == ped.Drawables[index].Shaders[0].DiffuseTexture);
                var (r, g, b) = MeanColour(texture);
                Assert.True(r < 150 && r >= b + 5 && g >= b, $"{part} is not brown ({r:F0}, {g:F0}, {b:F0})");
            }
        }
    }

    [Gta6PedFact]
    public void AppliesTheColoursToTheDrawnPartsOnly()
    {
        var ped = Gta6PedAssembly.Load(Gta6Folder, Keys, Gta6ClipMatch.DefaultMaleBody, [JasonHead, JasonSweatshirt]);
        var originals = ped.Sources.Select(part => part.Model.Shaders[0].DiffuseTexture).ToArray();
        var textures = materials.Value.Apply(ped, database.Value);
        Assert.Equal(2, textures.Textures.Count);
        for (int i = 0; i < ped.Drawables.Count; i++)
        {
            string? name = ped.Drawables[i].Shaders[0].DiffuseTexture;
            Assert.Contains(textures.Textures, texture => texture.Name == name);
            Assert.Equal(originals[i], ped.Sources[i].Model.Shaders[0].DiffuseTexture);
        }
    }
}
