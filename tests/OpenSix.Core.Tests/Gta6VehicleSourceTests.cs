using System.IO.Compression;
using System.Text;
using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Formats.Gta6.Port;

namespace OpenSix.Core.Tests;

public sealed class Gta6VehicleSourceTests
{
    static byte[] Bytes(string text) => Encoding.ASCII.GetBytes(text);

    // A vehicle DLC as mods ship it: data\*.meta, the models in x64\vehicles.rpf, tuning parts in x64\vehiclemods.
    static string MakeDlc(string folder)
    {
        string path = Path.Combine(folder, "dlc.rpf");
        using var editor = Rpf7Editor.Create(path);
        editor.AddFile("content.xml", Bytes("<content/>"));
        editor.AddFile("data\\vehicles.meta", Bytes("<modelName>kim4</modelName><vehicleClass>VC_COUPE</vehicleClass>"));
        editor.AddFile("data\\handling.meta", Bytes("<handling/>"));
        using (var vehicles = editor.OpenNested(editor.CreateNestedArchive("x64\\vehicles.rpf")))
        {
            vehicles.AddFile("kim4.yft", Bytes("body"));
            vehicles.AddFile("kim4_hi.yft", Bytes("detailed body"));
            vehicles.AddFile("kim4.ytd", Bytes("textures"));
        }
        using (var tuning = editor.OpenNested(editor.CreateNestedArchive("x64\\vehiclemods\\kim4_mods.rpf")))
            tuning.AddFile("kim4_wing_hi.yft", Bytes("spoiler"));
        return path;
    }

    [Fact]
    public void ADlcIsExtractedIntoOneFolderWithoutItsTuningParts()
    {
        string root = Directory.CreateTempSubdirectory("opensix-vehsrc-").FullName;
        string dlc = MakeDlc(root);
        var log = new List<string>();

        string folder = Gta6VehicleSource.Prepare(dlc, Path.Combine(root, "work"), log: log.Add);

        var names = Directory.GetFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["handling.meta", "kim4.yft", "kim4.ytd", "kim4_hi.yft", "vehicles.meta"], names);
        Assert.Equal("detailed body", File.ReadAllText(Path.Combine(folder, "kim4_hi.yft")));
        Assert.Equal(File.GetLastWriteTimeUtc(dlc), File.GetLastWriteTimeUtc(Path.Combine(folder, "kim4.yft")));
        Assert.EndsWith("kim4_hi.yft", Gta6VehiclePort.FindModel(folder));
        Assert.Contains(log, line => line.Contains("kim4", StringComparison.Ordinal));
    }

    [Fact]
    public void TheVehicleIsNamedWithoutExtractingTheDlc()
    {
        string root = Directory.CreateTempSubdirectory("opensix-vehsrc-").FullName;
        Assert.Equal("kim4", Gta6VehicleSource.ModelName(MakeDlc(root)));
    }

    [Fact]
    public void AZipOfADlcIsExtractedLikeTheDlc()
    {
        string root = Directory.CreateTempSubdirectory("opensix-vehsrc-").FullName;
        string dlc = MakeDlc(root);
        string zip = Path.Combine(root, "m4.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            archive.CreateEntryFromFile(dlc, "M4/dlc.rpf");
            archive.CreateEntry("M4/readme.txt");
        }

        Assert.Equal("kim4", Gta6VehicleSource.ModelName(zip));
        string folder = Gta6VehicleSource.Prepare(zip, Path.Combine(root, "work"));

        var names = Directory.GetFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["handling.meta", "kim4.yft", "kim4.ytd", "kim4_hi.yft", "vehicles.meta"], names);
    }

    [Fact]
    public void AZipOfTheModelsIsNamedFromItsEntries()
    {
        string root = Directory.CreateTempSubdirectory("opensix-vehsrc-").FullName;
        string zip = Path.Combine(root, "m4-gta5.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            foreach (string name in new[] { "kim4.yft", "kim4_hi.yft", "kim4.ytd" })
                using (var stream = archive.CreateEntry(name).Open())
                    stream.Write(Bytes(name));

        Assert.Equal("kim4", Gta6VehicleSource.ModelName(zip));
        Assert.True(File.Exists(Path.Combine(Gta6VehicleSource.Prepare(zip, Path.Combine(root, "work")), "kim4_hi.yft")));
    }

    [Fact]
    public void BodiesPutVehiclesWithTheirPlainModelFirst()
    {
        Assert.Equal(["kim4", "wing"], Gta6VehicleSource.Bodies(["wing_hi.yft", "kim4.yft", "kim4_hi.yft", "kim4_wheel.yft"]));
    }

    [Fact]
    public void APreferredVehicleIsPickedFromAFolderOfSeveral()
    {
        string folder = Directory.CreateTempSubdirectory("opensix-vehsrc-").FullName;
        foreach (string name in new[] { "alpha.yft", "alpha_hi.yft", "beta.yft", "beta_hi.yft" })
            File.WriteAllBytes(Path.Combine(folder, name), Bytes(name));

        Assert.EndsWith("alpha_hi.yft", Gta6VehiclePort.FindModel(folder));
        Assert.EndsWith("beta_hi.yft", Gta6VehiclePort.FindModel(folder, "beta"));
        Assert.EndsWith("alpha_hi.yft", Gta6VehiclePort.FindModel(folder, "m4"));
    }

    [Fact]
    public void PlainFilesAndFoldersAreUsedAsTheyAre()
    {
        string folder = Directory.CreateTempSubdirectory("opensix-vehsrc-").FullName;
        Assert.Equal(folder, Gta6VehicleSource.Prepare(folder, Path.Combine(folder, "work")));
        Assert.False(Directory.Exists(Path.Combine(folder, "work")));
    }
}
