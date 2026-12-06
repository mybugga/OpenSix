using System.Buffers.Binary;
using System.IO.Compression;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Hashing;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

public sealed class GtaIvParticleEffectsTests
{
    [Fact]
    public void ReadsNamedAndUnknownDrawablesWithSharedTextures()
    {
        var file = GtaIvParticleEffectsFile.Load(CreateFixture(), hash => hash == FirstHash ? "particle_first" : null);
        Assert.Empty(file.Issues);
        Assert.Equal(new[] { FirstHash, SecondHash }.Order(), file.Models.Select(model => model.Hash));
        var first = Assert.Single(file.Models, model => model.Hash == FirstHash);
        var second = Assert.Single(file.Models, model => model.Hash == SecondHash);
        Assert.Equal("particle_first", first.Drawable.Name);
        Assert.Equal($"0x{SecondHash:X8}", second.Drawable.Name);
        Assert.Equal("tiles", Assert.Single(second.Drawable.Shaders).DiffuseTexture);
        Assert.Null(first.Drawable.EmbeddedTextures);
        Assert.Null(second.Drawable.EmbeddedTextures);
        Assert.Equal("tiles", Assert.Single(file.Textures!.Textures).Name);
        Assert.Equal(13, Assert.Single(second.Drawable.Lods[0]).Positions()[0].X);
    }

    [Fact]
    public void PreservesOtherModelsAndTexturesWhenOnePointerCannotBeRead()
    {
        var file = GtaIvParticleEffectsFile.Load(CreateFixture(invalidSecond: true));
        Assert.Equal(FirstHash, Assert.Single(file.Models).Hash);
        Assert.Contains($"0x{SecondHash:X8}", Assert.Single(file.Issues));
        Assert.Single(file.Textures!.Textures);
    }

    [Fact]
    public void ExportsOnlyTheSelectedDrawableToAnImportableOdr()
    {
        var directory = Directory.CreateTempSubdirectory("opensix-iv-particle-odr-");
        try
        {
            string descriptor = Path.Combine(directory.FullName, "selected.odr");
            GtaIvParticleEffectsFile.ExportModel(descriptor, CreateFixture(), SecondHash);
            Assert.StartsWith("Version 110 12", File.ReadAllText(descriptor));
            var wdr = GtaIvDrawableOpenFormats.Import(descriptor);
            var drawable = Assert.Single(WftFragment.LoadDrawables(wdr, "selected.wdr"));
            Assert.Equal(13, Assert.Single(drawable.Lods[0]).Positions()[0].X);
            Assert.Equal("tiles", Assert.Single(drawable.Shaders).DiffuseTexture);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    internal static uint FirstHash => GtaHash.JoaatUtf16("particle_first");
    internal static uint SecondHash => GtaHash.JoaatUtf16("particle_second");

    internal static byte[] CreateFixture(bool invalidSecond = false, bool texturesOnly = false)
    {
        var texture = WtdTextureDictionary.Load(WtdTestFixture.Create(compressed: true)).Dictionary.Textures.Single(item => item.Name == "tiles");
        var first = WadActorAnimationTests.CreateActorDefinition("tiles", 2) with
        {
            Hash = FirstHash,
            Shaders = [new GtaIvDrawableImportText.Shader("gta_default.sps", "tiles", texture, 0, 0)],
        };
        var second = WadActorAnimationTests.CreateActorDefinition("tiles", 13) with { Hash = SecondHash };
        byte[] dictionary = GtaIvDrawableResourceWriter.Write([first, second], dictionary: true);
        var (oldSystem, graphics) = Rsc5Resource.ReadSegments(dictionary);
        // Keep every original pointer valid by moving only the WDD header and replacing it with a WPFL header.
        var system = new byte[oldSystem.Length + 256];
        oldSystem.Span.CopyTo(system);
        system.AsSpan(0, 0x20).CopyTo(system.AsSpan(oldSystem.Length));
        int hashes = Offset(Word(system, 0x10));
        int pointers = Offset(Word(system, 0x18));
        int firstRow = Word(system, hashes) == FirstHash ? 0 : 1;
        int shaderGroup = Offset(Word(system, Offset(Word(system, pointers + firstRow * 4)) + 8));
        uint textures = Word(system, shaderGroup + 4);
        BinaryPrimitives.WriteUInt32LittleEndian(system.AsSpan(shaderGroup + 4), 0);
        if (invalidSecond)
            BinaryPrimitives.WriteUInt32LittleEndian(system.AsSpan(pointers + (1 - firstRow) * 4), 0x5FFFFFF0);
        system.AsSpan(0, 0x20).Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(system, textures);
        if (!texturesOnly)
            BinaryPrimitives.WriteUInt32LittleEndian(system.AsSpan(8), 0x50000000u + (uint)oldSystem.Length);

        using var stream = new MemoryStream();
        Span<byte> header = stackalloc byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(header, Rsc5Resource.Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], GtaIvParticleEffectsFile.ResourceType);
        BinaryPrimitives.WriteUInt32LittleEndian(header[8..], 0xC0000000u | (uint)(system.Length / 256) | ((uint)(graphics.Length / 256) << 15));
        stream.Write(header);
        using (var compression = new ZLibStream(stream, CompressionLevel.Optimal, leaveOpen: true))
        {
            compression.Write(system);
            compression.Write(graphics.Span);
        }
        return stream.ToArray();
    }

    static int Offset(uint address) => (int)(address & 0x0FFFFFFF);
    static uint Word(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
}
