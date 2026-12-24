using System.Diagnostics;
using System.Text;
using OpenSix.Core.Formats.Gta6.Port;

namespace OpenSix.Core.Tests;

/// <summary>Mods given to the porters as they are shared, in archives (<see cref="Gta6ModArchive"/>).</summary>
public sealed class Gta6ModArchiveTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("opensix-modarc-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    // The files of a mod, packed by Windows' tar.
    string Pack(string name, string[] options, params (string Path, string Text)[] files)
    {
        string folder = Path.Combine(root, "files");
        foreach (var (path, text) in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, path))!);
            File.WriteAllText(Path.Combine(folder, path), text);
        }
        string packed = Path.Combine(root, "packed.tmp");
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "tar.exe"), [.. options, "-cf", packed, "-C", folder, "."]) { CreateNoWindow = true };
        using (var tar = Process.Start(start)!)
        {
            tar.WaitForExit();
            Assert.Equal(0, tar.ExitCode);
        }
        string archive = Path.Combine(root, name);
        File.Move(packed, archive);
        return archive;
    }

    static readonly string[] SevenZip = ["--format", "7zip"], Zip = ["--format", "zip"];

    static IReadOnlyList<string> Files(string folder) =>
        [.. Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/')).Order(StringComparer.Ordinal)];

    [Theory]
    [InlineData("statue.7z")]
    [InlineData("статуя 1.7z")]   // outside most code pages
    [InlineData("statue.oiv")]
    public void AnArchiveIsUnpackedOnlyWhileItIsRead(string name)
    {
        string archive = Pack(name, name.EndsWith(".oiv") ? Zip : SevenZip, ("statue/statue.ydr", "model"), ("read me.txt", "text"));
        string? unpacked = null;

        Gta6ModArchive.Unpacked(archive, folder =>
        {
            unpacked = folder;
            Assert.Equal(["read me.txt", "statue/statue.ydr"], Files(folder));
            Assert.Equal("model", File.ReadAllText(Path.Combine(folder, "statue", "statue.ydr")));
        });

        Assert.False(Directory.Exists(unpacked));
        Assert.True(File.Exists(archive));
        Assert.Contains("statue.ydr", Gta6ModArchive.Names(archive).Select(Path.GetFileName));
    }

    [Fact]
    public void AnArchiveWithAPasswordIsRefused()
    {
        // tar tells the kind by the content, not by the name.
        string archive = Pack("locked.7z", [.. Zip, "--options", "zip:encryption=aes256", "--passphrase", "secret"], ("statue.ydr", "model"));

        var error = Assert.Throws<InvalidDataException>(() => Gta6ModArchive.Unpacked(archive, _ => Assert.Fail("read")));

        Assert.StartsWith("locked.7z could not be unpacked", error.Message);
    }

    [Fact]
    public void ObjectAndWeaponModsAreReadFromArchivesInArchives()
    {
        File.Move(Pack("inner.7z", SevenZip, ("deep/chair.ydr", "chair")), Path.Combine(root, "inner.tmp"));
        Directory.Delete(Path.Combine(root, "files"), recursive: true);
        Directory.CreateDirectory(Path.Combine(root, "files"));
        File.Move(Path.Combine(root, "inner.tmp"), Path.Combine(root, "files", "inner.7z"));
        string archive = Pack("outer.zip", Zip, ("table.ydr", "table"));
        var taken = new Dictionary<string, string>();

        Gta6WeaponSource.VisitSource(archive, null, models: null, (name, data) => taken.Add(name, Encoding.ASCII.GetString(data())));

        Assert.Equal(new Dictionary<string, string> { ["chair.ydr"] = "chair", ["table.ydr"] = "table" }, taken);
    }

    [Fact]
    public void AVehicleIsReadLikeFromItsFolder()
    {
        string archive = Pack("kim4.7z", SevenZip, ("kim4/kim4.yft", "body"), ("kim4/kim4_hi.yft", "detailed body"), ("kim4/kim4.ytd", "textures"),
            ("kim4/vehicles.meta", "<modelName>kim4</modelName>"), ("x64/vehiclemods/kim4_wing_hi.yft", "spoiler"), ("readme.txt", "text"));

        string folder = Gta6VehicleSource.Prepare(archive, Path.Combine(root, "work"));

        Assert.Equal(["kim4.yft", "kim4.ytd", "kim4_hi.yft", "vehicles.meta"], Files(folder));
        Assert.Equal(File.GetLastWriteTimeUtc(archive), File.GetLastWriteTimeUtc(Path.Combine(folder, "kim4.yft")));
        Assert.Equal("kim4", Gta6VehicleSource.ModelName(archive));
    }

    [Fact]
    public void APedIsFoundInAnArchive()
    {
        string archive = Pack("ped.7z", SevenZip, ("stream/hero.yft", "skeleton"), ("stream/hero/head_000_u.ydd", "head"), ("stream/hero/head_diff_000_a_uni.ytd", "skin"));

        var prepared = Gta6PortSource.Prepare([archive], Path.Combine(root, "work"));

        Assert.Equal(["hero"], prepared.Peds.Select(p => p.Name));
        Assert.Equal(["head_000_u.ydd", "head_diff_000_a_uni.ytd", "hero.yft"], Files(prepared.Peds[0].Folder));
    }
}
