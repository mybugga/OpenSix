using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Archives;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Hashing;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

public sealed class GtaIvPlacementSearchTests
{
    [Theory]
    [InlineData("  CueObject.WDR  ", false, true)]
    [InlineData("$FFFFFFFF", true, true)]
    [InlineData("0xFFFFFFFF", true, true)]
    [InlineData("4294967295", true, true)]
    [InlineData("-1", true, true)]
    [InlineData("0x100000000", true, false)]
    [InlineData("no hash", true, false)]
    public void ModelsUseExactIvHashesAndAcceptDecimalAndHexadecimal(string text, bool byHash, bool valid)
    {
        Assert.Equal(valid, ArchiveSearch.TryParseIvPlacementQuery(text, byHash, out uint hash));
        if (valid)
            Assert.Equal(byHash ? uint.MaxValue : GtaHash.JoaatUtf16("CueObject"), hash);
    }

    [Fact]
    public void ReadsTheDrawableHashesUsedByTheDictionaryLocationAction()
    {
        var file = new byte[12 + 256];
        BinaryPrimitives.WriteUInt32LittleEndian(file, Rsc5Resource.Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), 110);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(8), 1);
        var root = file.AsSpan(12);
        BinaryPrimitives.WriteUInt32LittleEndian(root[0x10..], 0x50000038);
        BinaryPrimitives.WriteUInt16LittleEndian(root[0x14..], 2);
        BinaryPrimitives.WriteUInt32LittleEndian(root[0x18..], 0x50000030);
        BinaryPrimitives.WriteUInt16LittleEndian(root[0x1C..], 2);
        BinaryPrimitives.WriteUInt32LittleEndian(root[0x38..], 0xABCD1234);
        BinaryPrimitives.WriteUInt32LittleEndian(root[0x3C..], 0xABCDEF12);
        Assert.Equal(new uint[] { 0xABCD1234, 0xABCDEF12 }, GtaIvDrawableDictionary.ReadModelHashes(file));
        BinaryPrimitives.WriteUInt32LittleEndian(root[0x10..], 0x500000FC);
        Assert.Throws<InvalidDataException>(() => GtaIvDrawableDictionary.ReadModelHashes(file));
    }

    [Fact]
    public void SearchesLooseAndNestedWplCoordinatesAndOnlyLooseIdeDefinitions()
    {
        var directory = Directory.CreateTempSubdirectory("opensix-iv-placements-");
        try
        {
            uint hash = GtaHash.JoaatUtf16("CueObject");
            string root = directory.FullName;
            string outer = Path.Combine(root, "outer.rpf");
            LegacyArchiveEditPath.Create(outer, LegacyArchiveFormat.Rpf2);
            LegacyArchiveEditPath.Update(outer, null, null, edit => edit.CreateArchive("inner.img", LegacyArchiveFormat.Img3));
            string nested = Path.Combine(outer, "inner.img");
            LegacyArchiveEditPath.Update(nested, null, null, edit =>
            {
                edit.AddFile("world.wpl", Placement(hash, new Vector3(12.5f, -3, 7.5f), car: false));
                edit.AddFile("archived.ide", "objs\nCueObject, texture, 99, 0\nend\n"u8.ToArray());
                return edit.AddFile("CueObject.wdr", [1, 2, 3]);
            });
            string loose = Path.Combine(root, "car.wpl");
            File.WriteAllBytes(loose, Placement(hash, new Vector3(-5, 98, 1024), car: true));
            File.WriteAllBytes(Path.Combine(root, "mismatch.wpl"), Placement(hash - 1, new Vector3(1, 2, 3), car: true));
            string invalid = Path.Combine(root, "invalid.wpl");
            File.WriteAllBytes(invalid, [1, 2, 3]);
            string ide = Path.Combine(root, "definitions.ide");
            File.WriteAllText(ide, "objs\nCueObject_extra, texture, 99, 0\nCueObject, texture, 99, 0 # match\nend\npeds\nCueObject, unrelated\nend\n");
            var skipped = new List<string>();

            var result = ArchiveSearch.SearchIvPlacements(root, hash, path => LegacyArchive.Open(path), default,
                (path, _) => skipped.Add(path));

            Assert.Equal(new[] { invalid }, skipped);
            Assert.Equal(2, result.Locations.Count);
            var instance = Assert.Single(result.Locations, hit => hit.Placement.Section == "inst");
            Assert.Equal(Path.Combine(nested, "world.wpl"), instance.SourcePath);
            Assert.Equal(new Vector3(12.5f, -3, 7.5f), instance.Placement.Position);
            Assert.Equal(1, instance.Placement.RecordNumber);
            Assert.Equal(hash, instance.Placement.ModelHash);
            Assert.True(Vector3.Distance(new Vector3(12.5f, -4, 7.5f), Vector3.Transform(Vector3.UnitX, instance.Placement.WorldTransform)) < 0.0001f);
            var car = Assert.Single(result.Locations, hit => hit.Placement.Section == "cars");
            Assert.Equal(loose, car.SourcePath);
            Assert.Equal(new Vector3(-5, 98, 1024), car.Placement.Position);
            Assert.True(Vector3.Distance(new Vector3(-5, 97, 1024), Vector3.Transform(Vector3.UnitX, car.Placement.WorldTransform)) < 0.0001f);
            var definition = Assert.Single(result.Definitions);
            Assert.Equal(ide, definition.SourcePath);
            Assert.Equal(3, definition.LineNumber);
            Assert.Equal(["texture"], definition.TextureDictionaries);
            Assert.Equal(Path.Combine(nested, "CueObject.wdr"), Assert.Single(result.Models));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void ResolvesTheExactDrawableMemberDeclaredByThePlacementIde()
    {
        var directory = Directory.CreateTempSubdirectory("opensix-iv-placement-preview-");
        try
        {
            string source = CreatePreviewGame(directory.FullName);
            uint hash = GtaHash.JoaatUtf16("CueObject");
            var result = ArchiveSearch.SearchIvPlacements(directory.FullName, hash, path => LegacyArchive.Open(path), default);
            var placement = Assert.Single(result.Locations);
            Assert.Equal(Path.Combine(source, "world.wpl"), placement.SourcePath);
            string model = Assert.Single(result.Models);
            Assert.Equal(Path.Combine(source, "catalog.wdd"), model);
            var selected = GtaIvDrawableDictionary.LoadModel(LegacyPath.Extract(model, path => LegacyArchive.Open(path)), hash, "CueObject");
            Assert.Equal("CueObject", selected.Name);
            Assert.Equal("tiles", Assert.Single(selected.Shaders).DiffuseTexture);
            Assert.Equal(new Vector3(12.5f, -3, 7.5f), placement.Placement.WorldTransform.Translation);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void ReadsDeclaredTextureAndParentNamesForTheMatchedModel()
    {
        var directory = Directory.CreateTempSubdirectory("opensix-iv-placement-textures-");
        try
        {
            string ide = Path.Combine(directory.FullName, "world.ide");
            File.WriteAllText(ide, "objs\nCueObject, \"paint\", 99, 0\nend\n" +
                "txdp\nPAINT, supplied\npaint, common\npaint, COMMON\nother, unrelated\npaint, null\npaint, wrong/path\nend\n");
            uint hash = GtaHash.JoaatUtf16("CueObject");
            var result = ArchiveSearch.SearchIvPlacements(directory.FullName, hash, path => LegacyArchive.Open(path), default);
            var definition = Assert.Single(result.Definitions);
            Assert.Equal(["paint", "supplied", "common"], definition.TextureDictionaries);
            Assert.Equal(2, definition.LineNumber);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    internal static string CreatePreviewGame(string root)
    {
        uint hash = GtaHash.JoaatUtf16("CueObject");
        string layout = Path.Combine(root, "world.ide");
        File.WriteAllText(layout, "objs\nCueObject, catalog, 99, " + string.Join(", ", Enumerable.Repeat("0", 11)) + ", catalog\nend\n");
        string archive = Path.ChangeExtension(layout, ".img");
        LegacyArchiveEditPath.Create(archive, LegacyArchiveFormat.Img3);
        byte[] wdd = GtaIvDrawableResourceWriter.Write(
        [
            WadActorAnimationTests.CreateActorDefinition("tiles", 0) with { Hash = hash },
            WadActorAnimationTests.CreateActorDefinition("palette", 10) with { Hash = GtaHash.JoaatUtf16("Other") },
        ], dictionary: true);
        LegacyArchiveEditPath.Update(archive, null, null, edit =>
        {
            edit.AddFile("world.wpl", Placement(hash, new Vector3(12.5f, -3, 7.5f), car: false));
            edit.AddFile("catalog.wdd", wdd);
            edit.AddFile("cars.wpl", Placement(GtaHash.JoaatUtf16("CarProof"), new Vector3(16, -4, 3), car: true));
            edit.AddFile("CarProof.wft", WftTestFixture.Create());
            return edit.AddFile("catalog.wtd", WtdTestFixture.Create(compressed: true));
        });
        string radar = Path.Combine(root, "pc", "models", "cdimages", "radar.img");
        Directory.CreateDirectory(Path.GetDirectoryName(radar)!);
        LegacyArchiveEditPath.Create(radar, LegacyArchiveFormat.Img3);
        LegacyArchiveEditPath.Update(radar, null, null, edit => edit.AddFile("radar078.wtd", WtdTestFixture.Create(compressed: true)));
        return archive;
    }

    static byte[] Placement(uint hash, Vector3 location, bool car)
    {
        const int header = 0x44;
        var bytes = new byte[header + (car ? 56 : 48)];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, 3);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(car ? 0x10 : 0x04), 1);
        var row = bytes.AsSpan(header);
        BinaryPrimitives.WriteSingleLittleEndian(row, location.X);
        BinaryPrimitives.WriteSingleLittleEndian(row[4..], location.Y);
        BinaryPrimitives.WriteSingleLittleEndian(row[8..], location.Z);
        if (car)
            BinaryPrimitives.WriteSingleLittleEndian(row[0x0C..], 1);
        else
        {
            BinaryPrimitives.WriteSingleLittleEndian(row[0x14..], 0.70710678f);
            BinaryPrimitives.WriteSingleLittleEndian(row[0x18..], 0.70710678f);
        }
        BinaryPrimitives.WriteUInt32LittleEndian(row[(car ? 0x18 : 0x1C)..], hash);
        return bytes;
    }
}
