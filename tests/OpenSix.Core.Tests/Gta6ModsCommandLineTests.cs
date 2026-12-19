using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Imaging;

namespace OpenSix.Core.Tests;

/// <summary>The pieces the command-line tool edits GTA VI files with: PNG images, archive paths and mods-folder writes.</summary>
public class Gta6ModsCommandLineTests
{
    static string Gta6Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    sealed class Gta6DataFactAttribute : FactAttribute
    {
        public Gta6DataFactAttribute()
        {
            if (!File.Exists(Path.Combine(Gta6Folder, "data.rpf")) || !File.Exists(Rpf9Keys.DefaultFile))
                Skip = "The GTA VI Xbox Series files or OpenSix's GTA VI keys are not available.";
        }
    }

    [Fact]
    public void PngRoundTripKeepsEveryPixel()
    {
        var random = new Random(6);
        var bgra = new byte[37 * 23 * 4];
        random.NextBytes(bgra);
        var (read, width, height) = PngCodec.Read(PngCodec.Write(bgra, 37, 23));
        Assert.Equal((37, 23), (width, height));
        Assert.Equal(bgra, read);
    }

    [Fact]
    public void PngPaletteImagesKeepTheirTransparency()
    {
        // 3x2, palette red/green/blue with alpha 255/128/0; pixels 0 1 2 / 2 1 0.
        byte[] file = PaletteImage();
        var (bgra, width, height) = PngCodec.Read(file);
        Assert.Equal((3, 2), (width, height));
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, bgra[0..4]);
        Assert.Equal(new byte[] { 0, 255, 0, 128 }, bgra[4..8]);
        Assert.Equal(new byte[] { 255, 0, 0, 0 }, bgra[8..12]);
        Assert.Equal(new byte[] { 255, 0, 0, 0 }, bgra[12..16]);
    }

    [Fact]
    public void PngSixteenBitGreyKeepsTheHighByte()
    {
        var (bgra, width, height) = PngCodec.Read(Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAABEAAAAACB2fwVAAAADUlEQVR4nGMQMvn/HwAD5gJFLkKWdQAAAABJRU5ErkJggg=="));
        Assert.Equal((2, 1), (width, height));
        Assert.Equal(new byte[] { 0x12, 0x12, 0x12, 255, 0xFF, 0xFF, 0xFF, 255 }, bgra);
    }

    [Fact]
    public void ResizeKeepsAFlatColour()
    {
        var bgra = Enumerable.Repeat(new byte[] { 10, 20, 30, 40 }, 16).SelectMany(p => p).ToArray();
        var scaled = ImageFile.Resize(bgra, 4, 4, 7, 3);
        Assert.Equal(7 * 3 * 4, scaled.Length);
        Assert.All(scaled.Chunk(4), p => Assert.Equal(new byte[] { 10, 20, 30, 40 }, p));
    }

    [Fact]
    public void GrownResourceKeepsItsGraphicsSection()
    {
        // w_me_baton_01.zft: 8,736 + 6,464 bytes; a patched copy 960 bytes longer, as the lightsaber mod makes it.
        Assert.Equal(0x00001942000025E6UL, Gta6ModsWriter.GrownFlags(0x0000194200002226UL, 15_200 + 960));
        Assert.Equal(0x0000194200002226UL, Gta6ModsWriter.GrownFlags(0x0000194200002226UL, 15_200));
        Assert.Throws<InvalidDataException>(() => Gta6ModsWriter.GrownFlags(0x0000194200002226UL, 15_200 + 8));
        Assert.Throws<InvalidDataException>(() => Gta6ModsWriter.GrownFlags(0x0000194200002226UL, 0x1940));
    }

    [Fact]
    public void ArchivePathsSplitAtTheArchiveOnDisk()
    {
        string folder = Directory.CreateTempSubdirectory("opensix-path-").FullName;
        try
        {
            string archive = Path.Combine(folder, "data.rpf");
            File.WriteAllBytes(archive, BitConverter.GetBytes(Rpf9Archive.Magic).Concat(new byte[60]).ToArray());
            Assert.Equal((archive, "models/weapons.rpf/w_me_baton_01.zft"),
                Gta6ArchivePath.Split(Path.Combine(archive, "models", "weapons.rpf", "w_me_baton_01.zft")));
            Assert.Equal((archive, ""), Gta6ArchivePath.Split(archive));
            Assert.Null(Gta6ArchivePath.Split(Path.Combine(folder, "missing.rpf", "file.zft")));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void GameRootIsFoundFromTheGameAndItsModsFolder()
    {
        string game = Directory.CreateTempSubdirectory("opensix-game-").FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(game, "packs.rpf"), []);
            Directory.CreateDirectory(Path.Combine(game, "mods", "data", "ttdb"));
            Assert.Equal(game, Gta6ModsWriter.FindGameRoot(Path.Combine(game, "data.rpf")));
            Assert.Equal(game, Gta6ModsWriter.FindGameRoot(Path.Combine(game, "mods", "data", "ttdb", "x.ttpf")));
            Assert.Equal(Path.Combine(game, "mods", "a.bin"), Gta6ModsWriter.ModsCopy(Path.Combine(game, "mods", "a.bin"), game));
        }
        finally
        {
            Directory.Delete(game, true);
        }
    }

    [Gta6DataFact]
    public void NestedPathsFindTheEntry()
    {
        var keys = Rpf9Keys.Load(Rpf9Keys.DefaultFile);
        using var found = Gta6ArchivePath.Open(Path.Combine(Gta6Folder, "data.rpf", "models", "weapons.rpf", "w_me_baton_01.zft"), keys,
            Rpf9Names.TryLoad(Rpf9Names.DefaultFile));
        Assert.Equal(2, found.Location.Count);
        Assert.True(found.Entry.IsResource);
        Assert.Equal(15_200, found.Extract().Length);
    }

    // A 3x2 palette PNG (red, green, blue with alpha 255, 128, 0; pixels 0 1 2 / 2 1 0). The reader doesn't check CRCs.
    static byte[] PaletteImage()
    {
        static void Chunk(Stream output, string type, byte[] body)
        {
            var length = new byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(length, body.Length);
            output.Write(length);
            output.Write(System.Text.Encoding.ASCII.GetBytes(type));
            output.Write(body);
            output.Write(new byte[4]);
        }
        var pixels = new MemoryStream();
        using (var zlib = new System.IO.Compression.ZLibStream(pixels, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write([0, 0, 1, 2, 0, 2, 1, 0]);
        var file = new MemoryStream();
        file.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        Chunk(file, "IHDR", [0, 0, 0, 3, 0, 0, 0, 2, 8, 3, 0, 0, 0]);
        Chunk(file, "PLTE", [255, 0, 0, 0, 255, 0, 0, 0, 255]);
        Chunk(file, "tRNS", [255, 128, 0]);
        Chunk(file, "IDAT", pixels.ToArray());
        Chunk(file, "IEND", []);
        return file.ToArray();
    }
}
