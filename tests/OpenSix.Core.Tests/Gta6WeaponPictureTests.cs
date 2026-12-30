using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;
using OpenSix.Core.Imaging;

namespace OpenSix.Core.Tests;

/// <summary>The ported weapons' own pictures: drawn from a model, added to a texture database and named by the catalog.</summary>
public class Gta6WeaponPictureTests
{
    static string Gta6Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    sealed class Gta6DataFactAttribute : FactAttribute
    {
        public Gta6DataFactAttribute()
        {
            if (new[] { Gta6ItemCatalog.Archive, Gta6WeaponPictures.GameDatabase, Gta6WeaponPictures.Database }.Any(file => !File.Exists(Path.Combine(Gta6Folder, file)))
                || !File.Exists(Rpf9Keys.DefaultFile))
                Skip = "The GTA VI Xbox Series files are not available.";
        }
    }

    [Fact]
    public void APictureShowsTheWeaponFromItsRight()
    {
        // A dark body and, at its muzzle's end, a red block hanging down.
        var source = new Drawable { Name = "test", BoundsMin = new(-0.5f), BoundsMax = new(0.5f), Skeleton = null };
        source.Lods[0].Add(Side(-0.4f, 0.4f, 0, 0.1f, 0));
        source.Lods[0].Add(Side(0.3f, 0.4f, -0.1f, 0, 1));
        var frame = new Gta6WeaponPictureFrame(256, 128, 28, 30, 227, 97);

        var (colour, grey) = Gta6WeaponPicture.Draw(source, [Surface(40, 40, 44), Surface(200, 30, 30)], frame, inHand: false);
        var held = Gta6WeaponPicture.Draw(source, [Surface(40, 40, 44), Surface(200, 30, 30)], frame, inHand: true).Colour;

        // It fills the frame's width, its outline included, and is centred in its height.
        var drawn = Gta6WeaponPictureFrame.Of(colour, 256, 128);
        Assert.InRange(drawn.Left, 27, 29);
        Assert.InRange(drawn.Right, 226, 228);
        Assert.InRange(drawn.Top + drawn.Bottom, 126, 128);
        var (r, g, b, a) = At(colour, 215, 78);
        Assert.True(r > 2 * g && r > 2 * b && a == 255, $"the muzzle's block is {r}, {g}, {b}, {a}");
        (r, g, b, a) = At(colour, 100, 52);
        Assert.True(a == 255 && b >= r && Math.Abs(r - g) < 12 && r is > 40 and < 110, $"the body is {r}, {g}, {b}, {a}");
        Assert.Equal((0, 0, 0, 255), At(colour, 29, 52));
        Assert.Equal(0, At(colour, 5, 5).A);
        // A shadow under it, none in hand, where it faces left.
        Assert.InRange(At(colour, 100, 71).A, 20, 200);
        Assert.Equal(0, At(held, 155, 71).A);
        (r, g, b, _) = At(held, 40, 78);
        Assert.True(r > 2 * g && r > 2 * b);
        (r, g, b, a) = At(grey, 215, 78);
        Assert.True(r == g && g == b && a == 255 && r is > 80 and < 125);

        // A bat stands upright in its model: it is laid down, its top to the right, here with a hook that points up then. A box as
        // low as a stock bat's doesn't make it small.
        var bat = new Drawable { Name = "bat", BoundsMin = new(-0.5f), BoundsMax = new(0.5f) };
        bat.Lods[0].Add(Side(0, 0.04f, -0.1f, 0.7f, 0));
        bat.Lods[0].Add(Side(-0.16f, 0, 0.62f, 0.7f, 1));
        colour = Gta6WeaponPicture.Draw(bat, [Surface(40, 40, 44), Surface(200, 30, 30)], frame with { Top = 54, Bottom = 73 }, inHand: false).Colour;
        drawn = Gta6WeaponPictureFrame.Of(colour, 256, 128);
        Assert.InRange(drawn.Left, 27, 29);
        Assert.InRange(drawn.Right, 226, 228);
        Assert.InRange(drawn.Bottom - drawn.Top, 48, 60);
        (r, g, b, a) = At(colour, 215, drawn.Top + 20);
        Assert.True(r > 2 * g && r > 2 * b && a == 255, $"the hook is {r}, {g}, {b}, {a}");
        Assert.True(At(colour, 100, drawn.Bottom - 8).A == 255 && At(colour, 100, drawn.Top + 10).A == 0);

        // A dark colour is drawn as bright as the wood of the game's guns, a dark grey as their metal.
        colour = Gta6WeaponPicture.Draw(source, [Surface(70, 50, 6), Surface(30, 30, 32)], frame, inHand: false).Colour;
        (r, g, b, _) = At(colour, 100, 52);
        Assert.True(r > 110 && r > g && g > 2 * b, $"the gold is {r}, {g}, {b}");
        Assert.InRange(At(colour, 215, 78).R, 40, 110);

        static (int R, int G, int B, int A) At(byte[] bgra, int x, int y) => (bgra[(y * 256 + x) * 4 + 2], bgra[(y * 256 + x) * 4 + 1], bgra[(y * 256 + x) * 4], bgra[(y * 256 + x) * 4 + 3]);
        static Gta6WeaponModels.Surface Surface(byte r, byte g, byte b) => new(new DrawableShader(), new Texture
        {
            Name = "t", Width = 1, Height = 1, Levels = 1, Stride = 4, Format = TextureFormat.A8R8G8B8, Data = [b, g, r, 255],
        }, null);
        // A rectangle of the weapon's right side: positions, normals and texture coordinates as floats.
        static DrawableGeometry Side(float left, float right, float bottom, float top, int shader)
        {
            var vertices = new byte[4 * 32];
            foreach (var (at, i) in new[] { new Vector3(left, 0, bottom), new(right, 0, bottom), new(right, 0, top), new(left, 0, top) }.Select((at, i) => (at, i)))
                foreach (var (value, n) in new[] { at.X, at.Y, at.Z, 0, -1, 0, 0.5f, 0.5f }.Select((value, n) => (value, n)))
                    BinaryPrimitives.WriteSingleLittleEndian(vertices.AsSpan(i * 32 + n * 4), value);
            return new()
            {
                ShaderIndex = shader, VertexCount = 4, Stride = 32, ComponentFlags = 1 | 1 << 3 | 1 << 6, ComponentTypes = 6 | 6UL << 12 | 5UL << 24,
                Vertices = vertices, Indices = [0, 1, 2, 0, 2, 3],
            };
        }
    }

    [Gta6DataFact]
    public void AWeaponsPicturesGoIntoTheSmallDatabaseAndComeOutAgain()
    {
        string mods = Path.Combine(Path.GetTempPath(), $"opensix-picture-test-{Guid.NewGuid():N}"), kept = Path.Combine(mods, "kept");
        Directory.CreateDirectory(kept);
        try
        {
            var keys = Rpf9Keys.Load(Rpf9Keys.DefaultFile);
            uint spec = GtaHash.Joaat(Gta6WeaponAddon.SpecOf("WEAPON_SHOTGUN_AUTO"));
            var catalog = Gta6ItemCatalog.Extract(Path.Combine(Gta6Folder, Gta6ItemCatalog.Archive), keys);
            var donor = Gta6ItemCatalog.Pictures(catalog, new HashSet<uint> { spec })[spec];
            // The game names the one in colour after the spec.
            Assert.Equal(Rpf9Names.Hash("weaponspec_shotgun_auto_default"), donor.Single(p => p.Kind == Gta6ItemCatalog.ColourPicture).Texture);
            var game = Gta6TexturePack.Open(Path.Combine(Gta6Folder, Gta6WeaponPictures.GameDatabase));
            var names = Gta6WeaponPictures.NamesOf("WEAPONSPEC_TEST_A_DEFAULT");
            var sizes = new Dictionary<string, (string File, int Width, int Height)>
            {
                [names.Colour] = ("picture_colour.png", 512, 256), [names.Grey] = ("picture_grey.png", 512, 256), [names.InHand] = ("picture_inhand.png", 512, 128),
            };
            var pixels = sizes.ToDictionary(p => p.Key, p => Enumerable.Range(0, p.Value.Width * p.Value.Height)
                .SelectMany(i => new byte[] { (byte)(i % p.Value.Width / 4), (byte)(i / p.Value.Width), (byte)(p.Key.Length * 3), 255 }).ToArray());
            foreach (var (name, (file, width, height)) in sizes)
                File.WriteAllBytes(Path.Combine(kept, file), PngCodec.Write(pixels[name], width, height));

            Gta6WeaponPictures.Install(Gta6Folder, mods, [("WEAPONSPEC_TEST_A_DEFAULT", kept, donor)]);

            // They count as installed by what is in the database, also once the backups folder is deleted (found 2026-12-23).
            Assert.Contains(Rpf9Names.Hash(names.Colour), Gta6WeaponPictures.Installed(mods));
            string backups = Path.Combine(mods, "opensix", "backups"), aside = Path.Combine(mods, "aside");
            Directory.Move(backups, aside);
            Assert.Contains(Rpf9Names.Hash(names.Colour), Gta6WeaponPictures.Installed(mods));
            Directory.Move(aside, backups);

            string copy = Path.Combine(mods, Gta6WeaponPictures.Database);
            var original = Gta6TexturePack.Open(Path.Combine(Gta6Folder, Gta6WeaponPictures.Database));
            var edited = Gta6TexturePack.Open(copy);
            Assert.Equal(original.Hashes.Concat(sizes.Keys.Select(name => Rpf9Names.Hash(name))).Order(), edited.Hashes);
            foreach (var texture in original.Textures)
                Assert.Equal(original.ReadTexture(texture, "a", out _).Data, edited.ReadTexture(edited.Find(texture.Hash)!, "a", out _).Data);
            foreach (var (name, (_, width, height)) in sizes)
            {
                var added = edited.Find(Rpf9Names.Hash(name))!;
                var like = game.Find(donor.Single(p => name == names.InHand ? p.Kind is not (Gta6ItemCatalog.ColourPicture or Gta6ItemCatalog.GreyPicture)
                    : p.Kind == Gta6ItemCatalog.ColourPicture).Texture)!;
                Assert.Equal((width, height), (added.Width, added.Height));
                Assert.Equal((like.Width, like.Height, like.Levels, like.DxgiFormat, like.Tiles64K), (added.Width, added.Height, added.Levels, added.DxgiFormat, added.Tiles64K));
                var read = BcDecoder.DecodeToBgra(edited.ReadTexture(added, name, out int first));
                Assert.Equal(0, first);
                Assert.True(read.Zip(pixels[name]).Average(pair => Math.Abs(pair.First - pair.Second)) < 2, name);
            }

            // Out again: no copy where there was none, and another mod's as it was.
            Gta6WeaponPictures.Restore(mods);
            Assert.False(Gta6LooseFile.Exists(copy));
            Assert.Empty(Gta6WeaponPictures.Installed(mods));
            Gta6TexturePack.AddTextures(Gta6ModsArchive.ReadyTextures(Gta6Folder, mods, Gta6WeaponPictures.Database),
                [(42, pixels[names.Colour], 512, 256)], shapes: new Dictionary<ulong, Gta6TextureShape> { [42] = game.ShapeOf(donor.Single(p => p.Kind == Gta6ItemCatalog.ColourPicture).Texture)! });
            var others = Read();
            Gta6WeaponPictures.Install(Gta6Folder, mods, [("WEAPONSPEC_TEST_A_DEFAULT", kept, donor)]);
            Assert.NotEqual(others, Read());
            Gta6WeaponPictures.Restore(mods);
            Assert.Equal(others, Read());

            byte[] Read()
            {
                using var file = Gta6LooseFile.OpenRead(copy);
                var data = new byte[file.Length];
                file.ReadExactly(data);
                return data;
            }

            // The catalog's item of a weapon with pictures of its own names them, each of its donor's kind.
            var own = Gta6ItemCatalog.AddItems(catalog, [new Gta6CatalogItem(spec, 0x11111111, 1, 2, Pictures: names), new Gta6CatalogItem(spec, 0x22222222, 3, 4)]);
            var pictures = Gta6ItemCatalog.Pictures(own, new HashSet<uint> { spec, 0x11111111, 0x22222222 });
            Assert.Equal(donor, pictures[spec]);
            Assert.Equal(donor, pictures[0x22222222]);
            Assert.Equal(donor.Select(p => new Gta6CatalogPicture(Rpf9Names.Hash(p.Kind == Gta6ItemCatalog.ColourPicture ? names.Colour
                : p.Kind == Gta6ItemCatalog.GreyPicture ? names.Grey : names.InHand), p.Kind)), pictures[0x11111111]);
        }
        finally
        {
            Directory.Delete(mods, recursive: true);
        }
    }
}
