using System.IO.Compression;
using System.Text;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Packages;

namespace OpenSix.Core.Tests;

public sealed class OivLegacyInstallerTests : IDisposable
{
    readonly DirectoryInfo scratch = Directory.CreateTempSubdirectory("opensix-oiv1-");

    [Fact]
    public void InstallsOnlySelectedSectionAndCarriesRpf3NamesThroughArchiveCommands()
    {
        string path = GamePath("audio.rpf");
        LegacyArchiveEditPath.Create(path, LegacyArchiveFormat.Rpf3);
        LegacyArchiveEditPath.Update(path, null, null, edit => edit.AddFile("old.txt", "original"u8.ToArray()));
        using var package = Package("1.1", "IV", """
            <content gameID="IV" name="First" description="Other variant">
              <add source="files/missing.txt">unselected.txt</add>
            </content>
            <content gameID="IV" name="Second" description="Chosen variant">
              <replace source="FILES\first.txt">\plain.txt</replace>
              <archive:open path="audio.rpf">
                <replace source="files/first.txt">old.txt</replace>
                <add source="files/first.txt">config/data.txt</add>
                <text:open path="config\data.txt">
                  <insert line="Root" condition="StartWith" where="before">added</insert>
                  <delete condition="Mask">Second*</delete>
                  <delete>this command has no condition</delete>
                </text:open>
                <delete>missing.txt</delete>
                <archive:open path="not-a-nested-command.rpf">
                  <add source="files/first.txt">ignored.txt</add>
                </archive:open>
              </archive:open>
              <archive:rebuild path="audio.rpf" />
              <archive:rebuild path="missing.rpf" />
              <unknown:add xmlns:unknown="http://www.openiv.com/oiv/11/archive/" source="missing">ignored.txt</unknown:add>
            </content>
            """, ("files/first.txt", "Root=1\nSecond=2"));
        var installer = new OivLegacyInstaller(package, scratch.FullName, "IV", package.ContentSections[1], null, null, _ => { });
        Assert.True(installer.Install().Success);
        Assert.False(File.Exists(GamePath("unselected.txt")));
        Assert.False(File.Exists(GamePath("ignored.txt")));
        Assert.Equal("Root=1\nSecond=2", File.ReadAllText(GamePath("plain.txt")));
        Assert.Contains(installer.LearnedNames, alias => alias.Name == "old.txt");
        var names = LegacyArchiveNames.WithLearnedNames(null, installer.LearnedNames);
        using var archive = LegacyArchive.Open(path, names: names);
        var config = archive.Entries.Single(entry => entry.Path == "config/data.txt");
        Assert.Equal("added\r\nRoot=1\r\n", Encoding.ASCII.GetString(archive.Extract(config)));
        Assert.Equal("Root=1\nSecond=2", Encoding.ASCII.GetString(archive.Extract(archive.Entries.Single(entry => entry.Path == "old.txt"))));
    }

    [Fact]
    public void ChecksSourcesBeforeAnyMutationAndMatchesGameIdsExactly()
    {
        using var package = Package("1.0", "IV", """
            <content gameID="IV" name="Install" description="Test">
              <add source="present.txt">must-stay-absent.txt</add>
              <archive:open path="never-created.img" type="IMG3" createIfNotExist="true">
                <archive:open path="ignored-but-validated.img">
                  <replace source="missing.txt">entry.txt</replace>
                </archive:open>
              </archive:open>
            </content>
            """, ("present.txt", "present"));
        Assert.Equal(OivLegacyInstaller.ErrorWrongGame, Install(package, "iv").ErrorCode);
        Assert.Equal(OivInstaller.ErrorMissingFiles, Install(package, "IV").ErrorCode);
        Assert.False(File.Exists(GamePath("must-stay-absent.txt")));
        Assert.False(File.Exists(GamePath("never-created.img")));
    }

    [Theory]
    [InlineData("1.0", "Mask", "Root*", false)]
    [InlineData("1.1", "Mask", "Root*", true)]
    [InlineData("1.1", "Equal", "missing", false)]
    public void AppliesTextChangesOnlyAfterAllEditsToThatFileSucceed(string version, string condition, string line, bool success)
    {
        using var package = Package(version, "EFLC", $$"""
            <content gameID="EFLC" name="Install" description="Test">
              <archive:open path="resources.img" type="IMG3" createIfNotExist="true">
                <add source="seed.txt">folders/seed.txt</add>
                <text:open path="seed.txt">
                  <add>new line</add>
                  <delete condition="{{condition}}">{{line}}</delete>
                </text:open>
                <add source="seed.txt">after-failure.txt</add>
              </archive:open>
            </content>
            """, ("seed.txt", "Root=1"));
        var result = Install(package, "EFLC");
        Assert.Equal(success, result.Success);
        Assert.Equal(success ? "" : OivInstaller.ErrorInstallation, result.ErrorCode);
        using var archive = LegacyArchive.Open(GamePath("resources.img"));
        Assert.Equal(success, archive.Entries.Any(entry => entry.Path == "after-failure.txt"));
        var seed = archive.Entries.Single(entry => entry.Path == "seed.txt");
        Assert.Equal(success ? "new line\r\n" : "Root=1", Encoding.ASCII.GetString(archive.Extract(seed)));
    }

    [Fact]
    public void CreatesMaxPayneArchiveAndDiskTextAndLeavesAbsentDeletesAlone()
    {
        using var package = Package("1.1", "Payne", """
            <content gameID="Payne" name="Install" description="Test">
              <archive:open path="data/resources.rpf" type="RPF4" createIfNotExist="true">
                <replace source="root.txt">docs/run.txt</replace>
                <delete>missing.txt</delete>
              </archive:open>
              <text:open path="settings/new.txt" createIfNotExist="true">
                <add>first line</add>
              </text:open>
              <delete>missing.txt</delete>
            </content>
            """, ("root.txt", "Payne"));
        Assert.True(Install(package, "Payne").Success);
        using var archive = LegacyArchive.Open(GamePath("data", "resources.rpf"));
        Assert.Equal(LegacyArchiveFormat.Rpf4, archive.Format);
        Assert.Equal("Payne", Encoding.ASCII.GetString(archive.Extract(archive.Entries.Single(entry => entry.Path == "docs/run.txt"))));
        Assert.Equal("first line\r\n", File.ReadAllText(GamePath("settings", "new.txt")));
    }

    OivInstallResult Install(OivPackage package, string gameId) =>
        new OivLegacyInstaller(package, scratch.FullName, gameId, package.ContentSections[0], null, null, _ => { }).Install();

    OivPackage Package(string version, string gameId, string content, params (string Name, string Text)[] payloads)
    {
        string assembly = $$"""
            <package version="{{version}}">
              <metadata>
                <name>Legacy test</name><author>OpenSix tests</author>
                <target><game>{{gameId}}</game></target>
                <description>Package installation fixture</description>
              </metadata>
            {{content}}
            </package>
            """;
        string path = GamePath("test.oiv");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            foreach (var (name, text) in payloads.Prepend(("assembly.xml", assembly)))
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
                writer.Write(text);
            }
        }
        return OivPackage.Load(path);
    }

    string GamePath(params string[] parts) => Path.Combine([scratch.FullName, .. parts]);

    public void Dispose() => scratch.Delete(recursive: true);
}
