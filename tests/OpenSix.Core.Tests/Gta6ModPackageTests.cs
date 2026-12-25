using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using OpenSix.Core.Formats.Gta6.Packages;
using OpenSix.Core.Packages;

namespace OpenSix.Core.Tests;

public class Gta6ModPackageTests : IDisposable
{
    readonly string folder = Directory.CreateTempSubdirectory("opensix-o6mod-test-").FullName;

    public void Dispose() => Directory.Delete(folder, recursive: true);

    internal static Gta6ModPackageManifest Manifest(params Gta6ModPackageItem[] items) => new()
    {
        Id = "0f8fad5b-d9cb-469f-a165-70867728950e",
        Name = "Test package",
        Version = "1.2",
        Author = "Someone",
        AuthorLink = "https://example.com",
        Description = "A package for the tests.",
        Items = [.. items],
    };

    string File(string name, byte[] data)
    {
        string path = Path.Combine(folder, "src", name.Replace('/', '_'));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllBytes(path, data);
        return path;
    }

    // A zip of these entries (name -> bytes), written as given, and its path.
    string Zip(params (string Name, byte[] Data)[] entries)
    {
        string path = Path.Combine(folder, $"raw{Directory.GetFiles(folder).Length}.o6mod");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            foreach (var (name, data) in entries)
                using (var stream = zip.CreateEntry(name).Open())
                    stream.Write(data);
        return path;
    }

    static byte[] Json(string text) => Encoding.UTF8.GetBytes(text);

    static byte[] ManifestJson(string items = """[{ "type": "asi", "file": "content/a.asi" }]""", int format = 1) => Json($$"""
        { "format": {{format}}, "id": "0f8fad5b-d9cb-469f-a165-70867728950e", "name": "x", "version": "1", "author": "y", "items": {{items}} }
        """);

    // Changes a field of every central directory record (offset in the record, 2 or 4 bytes).
    static void PatchDirectory(string path, int field, uint value, int size = 4)
    {
        byte[] bytes = System.IO.File.ReadAllBytes(path);
        for (int i = 0; i + 46 <= bytes.Length; i++)
            if (BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(i)) == 0x02014B50)
            {
                if (size == 4)
                    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i + field), value);
                else
                    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i + field), (ushort)value);
            }
        System.IO.File.WriteAllBytes(path, bytes);
    }

    [Fact]
    public void APackageReadsBackAsItWasWritten()
    {
        var manifest = Manifest(
            new Gta6PackagePedItem("content/cj.o6ped"),
            new Gta6PackageVehicleItem("content/kim4.o6veh", DonorRedirect: false),
            new Gta6PackageAnimationItem("my_dances", "content/my_dances.zcd", 0x9000000090UL, [new Gta6PackageClip("spin", "Spin")], Scene: "content/my_dances.txt"),
            new Gta6PackageParticlesItem("my_smash", "content/my_smash.zpt", 0x00001F1A0000BDF6UL, "Smash"),
            new Gta6PackageReplaceItem("data.rpf", "models/weapons.rpf/w_me_baton_01.zft", "content/baton.zft", 0x00001942000025E6UL),
            new Gta6PackageTextureItem("data/ttdb/props.ttpf", "0x00000000DEADBEEF", "content/sign.png"),
            new Gta6PackageAsiItem("content/saber.asi", ["content/saber.ini"]));
        var files = new Dictionary<string, string>
        {
            ["content/cj.o6ped"] = File("cj.o6ped", [1, 2, 3]),
            ["content/kim4.o6veh"] = File("kim4.o6veh", [4, 5]),
            ["content/my_dances.zcd"] = File("my_dances.zcd", new byte[300]),
            ["content/my_dances.txt"] = File("my_dances.txt", [12]),
            ["content/my_smash.zpt"] = File("my_smash.zpt", [10, 11]),
            ["content/baton.zft"] = File("baton.zft", [6]),
            ["content/sign.png"] = File("sign.png", [7, 8]),
            ["content/saber.asi"] = File("saber.asi", [9]),
            ["content/saber.ini"] = File("saber.ini", Encoding.ASCII.GetBytes("[saber]")),
            [Gta6ModPackage.IconEntry] = File("icon.png", [0x89, 0x50]),
            [Gta6ModPackage.LicenceEntry] = File("licence.txt", Encoding.UTF8.GetBytes("Use it well.")),
        };
        string path = Path.Combine(folder, "test.o6mod");
        Gta6ModPackageWriter.Write(path, manifest, files);

        using var package = Gta6ModPackage.Open(path);
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(manifest, OpenSix.Core.Formats.Gta6.Port.Gta6PortOptions.Json),
            System.Text.Json.JsonSerializer.Serialize(package.Manifest, OpenSix.Core.Formats.Gta6.Port.Gta6PortOptions.Json));
        Assert.Equal(["ped", "vehicle", "animation", "particles", "replace", "texture", "asi"], package.Manifest.Items.Select(item => item.Type));
        Assert.Equal(new Gta6PackageVehicleItem("content/kim4.o6veh", false), package.Manifest.Items[1]);
        Assert.Equal(new byte[] { 0x89, 0x50 }, package.Icon);
        Assert.Equal("Use it well.", package.Licence);
        Assert.Equal(new byte[] { 4, 5 }, package.Read("content/kim4.o6veh"));
        Assert.Equal(new byte[] { 9 }, System.IO.File.ReadAllBytes(package.Extract("content/saber.asi")));
        Assert.Equal("saber.asi", Path.GetFileName(package.Extract("content/saber.asi")));
        Assert.Empty(package.Manifest.Validate(package.Has));
        Assert.Equal(0xDEADBEEFUL, ((Gta6PackageTextureItem)package.Manifest.Items[5]).Hash());
    }

    [Fact]
    public void AProjectFolderBuildsIntoAPackage()
    {
        string project = Path.Combine(folder, "project");
        Directory.CreateDirectory(Path.Combine(project, "content"));
        System.IO.File.WriteAllBytes(Path.Combine(project, "content", "a.asi"), [1, 2]);
        System.IO.File.WriteAllBytes(Path.Combine(project, "icon.png"), [3]);
        System.IO.File.WriteAllBytes(Path.Combine(project, Gta6ModPackage.ManifestEntry), ManifestJson());
        string output = Path.Combine(folder, "built.o6mod");

        Gta6ModPackageWriter.Build(Path.Combine(project, Gta6ModPackage.ManifestEntry), output);

        using var package = Gta6ModPackage.Open(output);
        Assert.Equal(new byte[] { 1, 2 }, package.Read("content/a.asi"));
        Assert.Equal(new byte[] { 3 }, package.Icon);
        Assert.Null(package.Licence);
        Assert.Equal(3, package.Files.Count);
    }

    [Fact]
    public void AManifestWithProblemsIsNotWritten()
    {
        var manifest = Manifest(new Gta6PackageAsiItem("content/a.dll"), new Gta6PackageAsiItem("content/a.asi"), new Gta6PackageAsiItem("other/a.asi"));
        manifest.Id = "not a guid";
        manifest.Version = "";
        var problems = manifest.Validate(name => name == "content/a.asi");
        Assert.Contains(problems, p => p.Contains("GUID", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("version is missing", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("is not a .asi file", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("the package has no other/a.asi", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("Two ASI files are named a.asi", StringComparison.Ordinal));
        Assert.Throws<InvalidDataException>(() => Gta6ModPackageWriter.Write(Path.Combine(folder, "bad.o6mod"), manifest, new Dictionary<string, string>()));
        Assert.False(System.IO.File.Exists(Path.Combine(folder, "bad.o6mod")));
        Assert.Contains(Manifest(new Gta6PackageReplaceItem("data.rpf", @"models\x.zft", "content/x.zft")).Validate(),
            p => p.Contains("forward slashes", StringComparison.Ordinal));
        Assert.Contains(Manifest(new Gta6PackageAsiItem("../a.asi")).Validate(), p => p.Contains("plain path", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("../evil.asi")]
    [InlineData("content/../../evil.asi")]
    [InlineData("/evil.asi")]
    [InlineData("C:/evil.asi")]
    [InlineData("content/./evil.asi")]
    public void UnsafeEntryNamesAreRefused(string name)
    {
        string path = Zip((Gta6ModPackage.ManifestEntry, ManifestJson()), (name, [1]));
        var error = Assert.Throws<InvalidDataException>(() => Gta6ModPackage.Open(path));
        Assert.Contains("unsafe entry name", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TwoEntriesOfOneNameAreRefused()
    {
        string path = Zip((Gta6ModPackage.ManifestEntry, ManifestJson()), ("content/a.asi", [1]), (@"Content\A.asi", [2]));
        Assert.Contains("two entries named", Assert.Throws<InvalidDataException>(() => Gta6ModPackage.Open(path)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AZipBombIsRefused()
    {
        string path = Zip((Gta6ModPackage.ManifestEntry, ManifestJson()), ("content/a.asi", new byte[4 << 20]));
        Assert.Contains("grows more than 200 times", Assert.Throws<InvalidDataException>(() => Gta6ModPackage.Open(path)).Message, StringComparison.Ordinal);
        // A small file that compresses as well is fine.
        string small = Zip((Gta6ModPackage.ManifestEntry, ManifestJson()), ("content/a.asi", new byte[64 << 10]));
        using (Gta6ModPackage.Open(small))
        {
        }
    }

    [Fact]
    public void EntriesPastTheSizeLimitsAreRefused()
    {
        // Sizes as the central directory states them (compressed as large, so the ratio is 1).
        string big = Zip(("content/a.asi", [1]));
        PatchDirectory(big, 20, 3_000_000_000);
        PatchDirectory(big, 24, 3_000_000_000);
        Assert.Contains("more than 2 GB", Assert.Throws<InvalidDataException>(() => Gta6ModPackage.Open(big)).Message, StringComparison.Ordinal);

        string many = Zip(("content/a.bin", [1]), ("content/b.bin", [2]), ("content/c.bin", [3]));
        PatchDirectory(many, 20, 2_000_000_000);
        PatchDirectory(many, 24, 2_000_000_000);
        Assert.Contains("more than 4 GB", Assert.Throws<InvalidDataException>(() => Gta6ModPackage.Open(many)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EncryptedAndBrokenZipsAreRefused()
    {
        string encrypted = Zip((Gta6ModPackage.ManifestEntry, ManifestJson()));
        PatchDirectory(encrypted, 8, 1, size: 2);
        Assert.Contains("encrypted", Assert.Throws<InvalidDataException>(() => Gta6ModPackage.Open(encrypted)).Message, StringComparison.Ordinal);
        string text = Path.Combine(folder, "text.o6mod");
        System.IO.File.WriteAllText(text, "not a zip at all, just text that is long enough");
        Assert.Contains("end of central directory", Assert.Throws<InvalidDataException>(() => Gta6ModPackage.Open(text)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ANewerFormatNeedsANewerOpenSix()
    {
        string path = Zip((Gta6ModPackage.ManifestEntry, ManifestJson("""[{ "type": "hologram" }]""", format: 2)));
        var error = Assert.Throws<NotSupportedException>(() => Gta6ModPackage.Open(path));
        Assert.Contains("needs a newer OpenSix (package format 2", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnUnknownItemTypeIsNamed()
    {
        string path = Zip((Gta6ModPackage.ManifestEntry, ManifestJson("""[{ "type": "hologram", "file": "content/h.bin" }]""")));
        var error = Assert.Throws<NotSupportedException>(() => Gta6ModPackage.Open(path));
        Assert.Contains("\"hologram\"", error.Message, StringComparison.Ordinal);
        Assert.Contains("newer OpenSix", error.Message, StringComparison.Ordinal);
        string untyped = Zip((Gta6ModPackage.ManifestEntry, ManifestJson("""[{ "file": "content/h.bin" }]""")));
        Assert.Contains("without a type", Assert.Throws<NotSupportedException>(() => Gta6ModPackage.Open(untyped)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void WhatANewerOpenSixAddsToAnItemIsLeftOut()
    {
        string path = Zip((Gta6ModPackage.ManifestEntry, ManifestJson("""[{ "type": "asi", "file": "content/a.asi", "hologram": "content/h.bin" }]""")), ("content/a.asi", [1]));
        using var package = Gta6ModPackage.Open(path);
        Assert.Equal(new Gta6PackageAsiItem("content/a.asi"), Assert.Single(package.Manifest.Items));
        Assert.Empty(package.Manifest.Validate(package.Has));
    }

    [Fact]
    public void AScenesFileHasToBeInThePackage()
    {
        var item = new Gta6PackageAnimationItem("my_dances", "content/my_dances.zcd", 1, Scene: "content/my_dances.txt");
        Assert.Contains(Manifest(item).Validate(file => file == item.File), problem => problem.Contains("the package has no content/my_dances.txt", StringComparison.Ordinal));
        Assert.Contains(Manifest(item with { Scene = "content/my_dances.zcd" }).Validate(), problem => problem.Contains("is not a .txt file", StringComparison.Ordinal));
    }

    [Fact]
    public void APackageWithoutAManifestIsNotOne()
    {
        string path = Zip(("content/a.asi", [1]));
        Assert.Contains("no package.json", Assert.Throws<InvalidDataException>(() => Gta6ModPackage.Open(path)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void OivPackagesStillFailWithOpenIvsKeys()
    {
        string path = Path.Combine(folder, "broken.oiv");
        System.IO.File.WriteAllText(path, "not a zip at all, just text that is long enough");
        var error = Assert.Throws<OivLoadException>(() => OivPackage.Load(path));
        Assert.Equal("LOADING_ERROR_NOT_VALID_ZIP_FILE", error.MessageKey);
        Assert.Contains("end of central directory not found", error.Message, StringComparison.Ordinal);
    }
}
