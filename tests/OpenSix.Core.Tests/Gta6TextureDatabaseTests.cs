using System.Diagnostics;
using System.Security.Cryptography;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Imaging;

namespace OpenSix.Core.Tests;

public class Gta6TextureDatabaseTests
{
    static string Gta6Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    static string VehiclesFile => Path.Combine(Gta6Folder, "data", "ttdb", "vehicles", "ttdb_vehicles.ttpf");

    sealed class Gta6TextureDatabaseFactAttribute : FactAttribute
    {
        public Gta6TextureDatabaseFactAttribute()
        {
            if (!File.Exists(VehiclesFile) || !File.Exists(Path.Combine(Gta6Folder, "levels.rpf")) ||
                !File.Exists(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName)))
                Skip = "The GTA VI Xbox Series files are not available.";
        }
    }

    static Rpf9Keys? keys;
    static Rpf9Keys Keys => keys ??= Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;

    static readonly Lazy<Gta6TextureDatabase> database = new(() => new Gta6TextureDatabase(Gta6Folder));

    static Gta6DrawableFile LoadDrawable(string nestedArchive, string entryName)
    {
        using var top = Rpf9Archive.Open(Path.Combine(Gta6Folder, "levels.rpf"), Keys);
        using var nested = top.OpenNested(top.Entries.Where(entry => entry.NameHash == Rpf9Names.Hash(nestedArchive)).First(entry => entry.IsArchive));
        var entry = nested.Entries.First(entry => entry.NameHash == Rpf9Names.Hash(entryName) && entry.IsResource &&
            Gta6DrawableFile.IsDrawableKind(entry.Flags));
        return Gta6DrawableFile.Load(nested.Extract(entry), entry.ResourceFlags!.Value, entry.Flags);
    }

    static int Colours(Texture texture) =>
        BcDecoder.DecodeToBgra(texture).Chunk(4).Select(pixel => BitConverter.ToUInt32(pixel)).Distinct().Take(64).Count();

    static void AssertNotUniform(Texture texture)
    {
        int distinct = Colours(texture);
        Assert.True(distinct > 8, $"{texture.Name} decodes to only {distinct} colours");
    }

    [Gta6TextureDatabaseFact]
    public void ReadsTheIndexOfAVehicleDatabaseFile()
    {
        var pack = Gta6TexturePack.Open(VehiclesFile);
        Assert.Equal(776, pack.Textures.Count);
        Assert.True(pack.Hashes.Zip(pack.Hashes.Skip(1)).All(pair => pair.First < pair.Second), "hashes are not sorted");
        var first = pack.Textures[0];
        Assert.Equal((0x0043CCA57A39BD2BUL, 1024, 512, 8, (byte)78, false, 0xBL), (first.Hash, first.Width, first.Height, first.Levels,
            first.DxgiFormat, first.Tiles64K, first.Page));
        var badge = pack.Textures[7];
        Assert.Equal((1024, 1024, 9, (byte)83, true), (badge.Width, badge.Height, badge.Levels, badge.DxgiFormat, badge.Tiles64K));
        Assert.Equal(7, pack.Find(badge.Hash)!.Index);
        Assert.Null(pack.Find(1));
    }

    // Both block sizes decode to the same bytes as the reference decoder (gta6 ttpf6.py): a 4 KB-tiled BC3 decal sheet and
    // a 64 KB-tiled BC5 badge normal map.
    [Gta6TextureDatabaseFact]
    public void UndoesBothTilingsAsTheReferenceDecoderDoes()
    {
        var pack = Gta6TexturePack.Open(VehiclesFile);
        foreach (var (index, sha256) in new[]
        {
            (0, "EABF09B515CE7EC47CB9E24575AA8964421A2DEC230FA162AFBF7EFBD2D15A6A"),
            (7, "E720C49C3FC255B3646B56C1A6675871820170515D9A6C97158E15D82A3EF372"),
        })
        {
            var texture = pack.ReadTexture(pack.Textures[index], $"texture {index}", out int firstLevel);
            Assert.Equal(0, firstLevel);
            Assert.Equal(pack.Textures[index].Levels, texture.Levels);
            Assert.Equal(sha256, Convert.ToHexString(SHA256.HashData(texture.Data.AsSpan(0, texture.GetLevelSize(0)))));
            AssertNotUniform(texture);
        }
    }

    [Gta6TextureDatabaseFact]
    public void ReadsOnlyTheMipsAskedFor()
    {
        var pack = Gta6TexturePack.Open(VehiclesFile);
        var texture = pack.ReadTexture(pack.Textures[7], "badge", out int firstLevel, maxSize: 256);
        Assert.Equal((2, 256, 256, 7), (firstLevel, texture.Width, texture.Height, texture.Levels));
        AssertNotUniform(texture);
        // The decal sheet's mips 1 and 2 match the reference decoder.
        var sheet = pack.ReadTexture(pack.Textures[0], "sheet", out firstLevel, maxSize: 512);
        Assert.Equal((1, 512, 256), (firstLevel, sheet.Width, sheet.Height));
        Assert.Equal("3193004B1A270FAB3733C2B2F11BB9AB5312A4D2F3C441A8FBF4AB6CA761241D",
            Convert.ToHexString(SHA256.HashData(sheet.Data.AsSpan(0, sheet.GetLevelSize(0)))));
        Assert.Equal("7E611D251E7D5233C75E78809CF050113E6F20C4FE797F50C71F398E5CF94A2C",
            Convert.ToHexString(SHA256.HashData(sheet.Data.AsSpan(sheet.GetLevelOffset(1), sheet.GetLevelSize(1)))));
    }

    // Textures whose largest mips the game stores with the Xbox's BCPack codec are read from their largest other mip.
    [Gta6TextureDatabaseFact]
    public void FallsBackPastBcPackBlocks()
    {
        var pack = Gta6TexturePack.Open(VehiclesFile);
        int lower = 0, failed = 0, full = 0;
        foreach (var entry in pack.Textures)
        {
            try
            {
                var texture = pack.ReadTexture(entry, "t", out int firstLevel);
                Assert.Equal(Math.Max(1, entry.Width >> firstLevel), texture.Width);
                if (firstLevel > 0)
                    lower++;
                else
                    full++;
            }
            catch (InvalidDataException)
            {
                failed++;
            }
        }
        // ttpf6.py coverage: 728 whole, 35 from a lower mip, 13 entirely BCPack.
        Assert.Equal((728, 35, 13), (full, lower, failed));
    }

    // Drawables keep each texture's database hash (MurmurHash3 of the name) in its name record. Almost every texture of a
    // vehicle and of a prop is in the database, and their diffuse textures decode to real images.
    [Gta6TextureDatabaseFact]
    public void ResolvesTheDiffuseTexturesOfAVehicleAndAProp()
    {
        foreach (var (archive, name) in new[]
        {
            ("levels/americas/vehicles/vehicles_cars_luxury", "jubilee_hi"),
            ("levels/americas/props/building/am_aircon", "prop_am_aircon_cage_01a"),
        })
        {
            var drawable = LoadDrawable(archive, name).Drawables[0];
            Assert.NotEmpty(drawable.DatabaseTextures);
            int found = drawable.DatabaseTextures.Values.Count(hash => database.Value.Find(hash) != null);
            Assert.True(found * 10 >= drawable.DatabaseTextures.Count * 7, $"{name}: {found} of {drawable.DatabaseTextures.Count} textures found");

            var diffuse = drawable.Model.Shaders.Select(shader => shader.DiffuseTexture).OfType<string>()
                .Where(drawable.DatabaseTextures.ContainsKey).Distinct().ToList();
            Assert.NotEmpty(diffuse);
            // Some are legitimately plain (a 16x256 light strip has 6 colours, a 4x4 A8 placeholder one); most are images.
            var colours = diffuse.Select(texture => database.Value.TryRead(drawable.DatabaseTextures[texture], texture, maxSize: 512))
                .OfType<Texture>().Where(texture => texture.Width * texture.Height >= 256).Select(Colours).ToList();
            Assert.NotEmpty(colours);
            Assert.True(colours.Count(count => count > 8) * 2 >= colours.Count, $"{name}: colours {string.Join(", ", colours)}");
        }
    }

    // Several textures encoded at once give the file one at a time gives, and it reads back.
    [Gta6TextureDatabaseFact]
    public void AddedTexturesAreTheSameHoweverManyAreEncodedAtOnce()
    {
        string source = Path.Combine(Gta6Folder, "pack", "core_restofworld", "data", "ttdb", "vfx", "ttdb_vfx.ttpf"), folder = Directory.CreateTempSubdirectory("opensix-ttpf").FullName;
        try
        {
            var random = new Random(6);
            var added = Enumerable.Range(1, 7).Select(i =>
            {
                int size = 64 << (i % 3);
                var pixels = new byte[size * size * 4];
                random.NextBytes(pixels);
                return ((ulong)i, pixels, size, size);
            }).ToList();
            var files = new[] { 1, 4 }.Select(atOnce =>
            {
                string file = Path.Combine(folder, $"{atOnce}.ttpf");
                File.Copy(source, file);
                Gta6TexturePack.AddTextures(file, added, atOnce: atOnce);
                return file;
            }).ToList();
            Assert.Equal(File.ReadAllBytes(files[0]), File.ReadAllBytes(files[1]));
            var pack = Gta6TexturePack.Open(files[1]);
            Assert.All(added, texture => Assert.NotNull(pack.Find(texture.Item1)));

            // One that can't be encoded: the error names it, and the file stays as it was, with nothing beside it.
            var before = File.ReadAllBytes(files[1]);
            var error = Assert.Throws<InvalidDataException>(() => Gta6TexturePack.AddTextures(files[1], [.. added, (99, new byte[8], 64, 64)],
                nameOf: hash => hash == 99 ? "shirt__uppr_000_u_a" : "", atOnce: 4));
            Assert.Contains("shirt__uppr_000_u_a", error.Message);
            Assert.Equal(before, File.ReadAllBytes(files[1]));
            Assert.Equal(2, Directory.GetFiles(folder).Length);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    // Pictures read in turn give the file that pictures all in memory give.
    [Gta6TextureDatabaseFact]
    public void TexturesReadInTurnGiveTheSameFile()
    {
        string source = Path.Combine(Gta6Folder, "pack", "core_restofworld", "data", "ttdb", "vfx", "ttdb_vfx.ttpf"), folder = Directory.CreateTempSubdirectory("opensix-ttpf").FullName;
        try
        {
            byte[] Pixels(int i)
            {
                var pixels = new byte[(64 << (i % 3)) * (64 << (i % 3)) * 4];
                new Random(i).NextBytes(pixels);
                return pixels;
            }
            string whole = Path.Combine(folder, "whole.ttpf"), turns = Path.Combine(folder, "turns.ttpf");
            File.Copy(source, whole);
            File.Copy(source, turns);
            Gta6TexturePack.AddTextures(whole, [.. Enumerable.Range(1, 7).Select(i => ((ulong)i, Pixels(i), 64 << (i % 3), 64 << (i % 3)))]);
            int read = 0;
            var log = Gta6TexturePack.AddTextures(turns, Enumerable.Range(1, 7).Select(i => ((ulong)i, new Func<byte[]>(() =>
            {
                Interlocked.Increment(ref read);
                return Pixels(i);
            }), 64 << (i % 3), 64 << (i % 3))).ToList(), null, null, atOnce: 2);
            Assert.Equal(8, log.Count);
            Assert.Equal(7, read);
            Assert.True(File.ReadAllBytes(whole).AsSpan().SequenceEqual(File.ReadAllBytes(turns)));

            // A picture that can't be read: its own error, and the file stays as it was.
            Assert.Throws<FileNotFoundException>(() => Gta6TexturePack.AddTextures(turns, new List<(ulong, Func<byte[]>, int, int)>
                { (98, () => Pixels(1), 128, 128), (99, () => throw new FileNotFoundException(), 64, 64) }, null, null));
            Assert.True(File.ReadAllBytes(whole).AsSpan().SequenceEqual(File.ReadAllBytes(turns)));
            Assert.Equal(2, Directory.GetFiles(folder).Length);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    // The game's own UI pictures are BC7 too, only not marked as sRGB (98): one added in their shape is encoded as BC7.
    [Gta6TextureDatabaseFact]
    public void ATextureInTheShapeOfAnInterfacePictureIsBc7()
    {
        var shape = Gta6TextureDatabase.FindFiles(Gta6Folder).Select(Gta6TexturePack.Open)
            .SelectMany(pack => pack.Textures.Where(t => t is { DxgiFormat: 98, Dimension: 1, Depth: 1, IsArray: false, Width: <= 512, Height: <= 512 }).Select(t => pack.ShapeOf(t.Hash)))
            .First(found => found != null)!;
        string file = Path.Combine(Directory.CreateTempSubdirectory("opensix-ttpf").FullName, "vfx.ttpf");
        try
        {
            File.Copy(Path.Combine(Gta6Folder, "pack", "core_restofworld", "data", "ttdb", "vfx", "ttdb_vfx.ttpf"), file);
            int width = shape.Texture.Width, height = shape.Texture.Height;
            byte[] colour = [40, 90, 200, 255];
            Gta6TexturePack.AddTextures(file, [(1UL, [.. Enumerable.Repeat(colour, width * height).SelectMany(c => c)], width, height)],
                shapes: new Dictionary<ulong, Gta6TextureShape> { [1] = shape });

            var pack = Gta6TexturePack.Open(file);
            var added = pack.Find(1UL)!;
            Assert.Equal(98, added.DxgiFormat);
            var pixels = BcDecoder.DecodeToBgra(pack.ReadTexture(added, "added", out _));
            Assert.All(pixels.Chunk(4), pixel => Assert.All(pixel.Zip(colour), pair => Assert.InRange(Math.Abs(pair.First - pair.Second), 0, 4)));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(file)!, true);
        }
    }

    [Gta6TextureDatabaseFact]
    public void IndexesTheWholeInstallQuickly()
    {
        var watch = Stopwatch.StartNew();
        var all = new Gta6TextureDatabase(Gta6Folder);
        Assert.True(all.Count > 350_000, $"{all.Count} textures");
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"indexing took {watch.Elapsed}");
        // A known name: the hash is the RPF9 path hash of the texture's name.
        Assert.NotNull(all.Find(Gta6TextureDatabase.NameHash("prop_am_light_pendant_shade_17a")));
    }
}
