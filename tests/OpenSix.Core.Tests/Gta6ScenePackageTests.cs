using System.Text;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Packages;
using static OpenSix.Core.Tests.Gta6AnimationSceneTests;

namespace OpenSix.Core.Tests;

/// <summary>Scenes of the builder as mod packages (what installing one does is in <see cref="Gta6PackageInstallerTests"/>).</summary>
public class Gta6ScenePackageTests : IDisposable
{
    static readonly Gta6BuiltParticles Smoke = new("my_smoke", [1, 2, 3], 0x00001F1A0000BDF6, ["my_smoke"], []);

    readonly string folder = Directory.CreateTempSubdirectory("opensix-scene-package-").FullName;

    public void Dispose() => Directory.Delete(folder, recursive: true);

    static Gta6AnimationProject HighFive(string? author = "Someone") => Edited(new Gta6AnimationProject { Name = "High Five", Author = author, LastFrame = 20 }, """
        [{"op":"add","what":"ped","ped":"lucia","at":[0,-1,0],"heading":180},
         {"op":"key","who":"ped1","bone":"R_UpperArm","frame":0,"aim":"up"},
         {"op":"key","who":"ped2","bone":"R_UpperArm","frame":0,"aim":"up"}]
        """);

    Gta6ModPackageManifest Write(string name, Gta6AnimationProject project, string? version = null, params string[] ported) => Gta6ScenePackage.Write(Path.Combine(folder, name), project,
        Gta6AnimationImporter.Build(project.DictionaryName, project, Assets), Gta6SceneFile.Write(project, Assets), [(Smoke, "Smoke")], ported, version);

    [Fact]
    public void ASceneIsOneFileWithItsEffects()
    {
        var project = HighFive();
        Write("high_five.o6mod", project);

        using var package = Gta6ModPackage.Open(Path.Combine(folder, "high_five.o6mod"));
        Assert.Equal(("High Five", "1.0", "Someone"), (package.Manifest.Name, package.Manifest.Version, package.Manifest.Author));
        Assert.Contains("animscene builder_high_five", package.Manifest.Description);
        Assert.Empty(package.Manifest.Validate(package.Has));
        Assert.Equal(["animation", "particles"], package.Manifest.Items.Select(item => item.Type));
        var clips = (Gta6PackageAnimationItem)package.Manifest.Items[0];
        Assert.Equal("builder_high_five", clips.Dictionary);
        Assert.Equal([new("high_five_ped1", "High Five Ped1"), new("high_five_ped2", "High Five Ped2")], clips.Clips!);
        Assert.Equal(2, Gta6ClipDictionary.Load(package.Read(clips.File), clips.Flags).Clips.Count);
        Assert.Equal(Gta6SceneFile.Write(project, Assets), Encoding.UTF8.GetString(package.Read(clips.Scene!)));
        var smoke = (Gta6PackageParticlesItem)package.Manifest.Items[1];
        Assert.Equal((Smoke.Dictionary, Smoke.Flags, "Smoke"), (smoke.Dictionary, smoke.Flags, smoke.Label));
        Assert.Equal(Smoke.Data, package.Read(smoke.File));
        Assert.DoesNotContain("needs", package.Manifest.Description);
    }

    [Fact]
    public void ItSaysWhichModsItNeeds() =>
        Assert.EndsWith(" It needs these mods too: my_plane, statue.", Write("high_five.o6mod", HighFive(), ported: ["my_plane", "statue"]).Description);

    [Fact]
    public void ABetterVersionOfASceneIsTheSamePackage()
    {
        string id = Write("one.o6mod", HighFive()).Id;
        Assert.Equal((id, "1.1"), Write("elsewhere.o6mod", HighFive(), "1.1") is var better ? (better.Id, better.Version) : default);
        Assert.NotEqual(id, Write("others.o6mod", HighFive("Someone else")).Id);
        // Over an older one it stays that one, whoever is named now.
        Assert.Equal((id, "1.1"), Write("elsewhere.o6mod", HighFive(null)) is var again ? (again.Id, again.Version) : default);
    }

    [Fact]
    public void AnotherPackageIsNotWrittenOver()
    {
        string path = Path.Combine(folder, "smoke.o6mod");
        Gta6ParticleAddon.WritePackage(path, Smoke, "Smoke", "Someone");
        byte[] before = File.ReadAllBytes(path);
        Assert.Contains("another mod package", Assert.Throws<InvalidOperationException>(() => Write("smoke.o6mod", HighFive())).Message);
        Assert.Equal(before, File.ReadAllBytes(path));

        var wave = HighFive();
        wave.Name = "wave";
        Write("wave.o6mod", wave);
        Assert.Throws<InvalidOperationException>(() => Write("wave.o6mod", HighFive()));
    }

    [Fact]
    public void AnAnimationKnowsWhoMadeIt()
    {
        Assert.Equal("Someone", Gta6AnimationProject.Load(HighFive().Save()).Author);
        var project = Edited(new Gta6AnimationProject(), """[{"op":"set","author":" Someone "}]""");
        Assert.Equal("Someone", project.Author);
        Assert.Equal("Someone", Edited(project, """[{"op":"set","fps":25}]""").Author);
        Assert.Null(Edited(project, """[{"op":"set","author":""}]""").Author);
    }
}
