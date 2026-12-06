using System.IO.Compression;
using System.Text;
using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Packages;

namespace OpenSix.Core.Tests;

public class OivInstallerTests
{
    static string Package(string version, string content, params (string Name, string Text)[] files)
    {
        var assembly = $$"""
            <?xml version="1.0" encoding="UTF-8"?>
            <package version="{{version}}" id="{11111111-2222-3333-4444-555555555555}" target="Five">
              <metadata>
                <name>Test</name>
                <version><major>1</major><minor>0</minor></version>
                <author><displayName>Tester</displayName></author>
                <description><![CDATA[Test package.]]></description>
              </metadata>
              <colors><headerBackground useBlackTextColor="False">$FF000000</headerBackground><iconBackground>$FF000000</iconBackground></colors>
              <content>
            {{content}}
              </content>
            </package>
            """;
        var path = Path.Combine(Directory.CreateTempSubdirectory("opensix-oiv-").FullName, "test.oiv");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var w = new StreamWriter(zip.CreateEntry("assembly.xml").Open(), new UTF8Encoding(false)))
            w.Write(assembly);
        zip.CreateEntry("content/");
        foreach (var (name, text) in files)
            using (var w = new StreamWriter(zip.CreateEntry("content/" + name).Open(), new UTF8Encoding(false)))
                w.Write(text);
        return path;
    }

    static string Game()
    {
        var root = Directory.CreateTempSubdirectory("opensix-game-").FullName;
        Directory.CreateDirectory(Path.Combine(root, "update"));
        using (var update = Rpf7Editor.Create(Path.Combine(root, "update", "update.rpf")))
        {
            update.AddFile("common\\data\\dlclist.xml",
                Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\r\n<SMandatoryPacksData>\r\n  <Paths>\r\n    <Item>dlcpacks:/mpbeach/</Item>\r\n  </Paths>\r\n</SMandatoryPacksData>\r\n"));
            update.AddFile("common\\data\\settings.txt", Encoding.ASCII.GetBytes("first=1\r\nsecond=2\r\nthird=3\r\n"));
        }
        File.WriteAllText(Path.Combine(root, "commandline.txt"), "-windowed\r\n");
        return root;
    }

    static (OivInstallResult Result, string Log) Install(string package, string game, bool mods = false)
    {
        var log = new StringBuilder();
        using var p = OivPackage.Load(package);
        var installer = new OivInstaller(p, game, mods, new OivArchiveOptions(null, Rpf7TocMode.Open), line => log.AppendLine(line),
            Path.Combine(Path.GetTempPath(), "opensix-oiv-temp-" + Guid.NewGuid().ToString("N")));
        return (installer.Install(), log.ToString());
    }

    static string ReadArchived(string game, string archive, string inner)
    {
        using var location = Rpf7Path.Open(Path.Combine(game, archive, inner), keys: null);
        return Encoding.UTF8.GetString(location.Archive.Extract((Rpf7File)location.Entry));
    }

    [Fact]
    public void AddsFilesIntoTheGameFolderAndArchives()
    {
        var game = Game();
        var package = Package("2.0", """
            <add source="readme.txt">docs/readme.txt</add>
            <archive path="update\update.rpf" createIfNotExist="False" type="RPF7">
              <add source="new.meta">\x64\data\new.meta</add>
              <add source="settings.txt">common\data\settings.txt</add>
              <archive path="x64\inner.rpf" createIfNotExist="True" type="RPF7">
                <add source="deep.txt">deep\file.txt</add>
              </archive>
            </archive>
            """, ("readme.txt", "hello"), ("new.meta", "<new/>"), ("settings.txt", "replaced=1\r\n"), ("deep.txt", "deep"));
        var (result, log) = Install(package, game);
        Assert.True(result.Success, log);
        Assert.Equal("hello", File.ReadAllText(Path.Combine(game, "docs", "readme.txt")));
        Assert.Equal("<new/>", ReadArchived(game, "update\\update.rpf", "x64\\data\\new.meta"));
        Assert.Equal("replaced=1\r\n", ReadArchived(game, "update\\update.rpf", "common\\data\\settings.txt"));
        Assert.Equal("deep", ReadArchived(game, "update\\update.rpf", "x64\\inner.rpf\\deep\\file.txt"));
    }

    [Fact]
    public void EditsTextFilesLikeOpenIv()
    {
        var game = Game();
        var package = Package("2.0", """
            <archive path="update\update.rpf" createIfNotExist="False" type="RPF7">
              <text path="common\data\settings.txt" createIfNotExist="False">
                <add>fourth=4</add>
                <insert condition="StartWith" line="SECOND=" where="Before">one.five=1.5</insert>
                <replace condition="Equal" line="THIRD=3">third=33</replace>
                <delete condition="Mask">fi[r]st=*</delete>
                <delete condition="Equal">not there</delete>
              </text>
            </archive>
            <text path="new\notes.txt" createIfNotExist="True">
              <add>line</add>
            </text>
            """);
        var (result, log) = Install(package, game);
        Assert.True(result.Success, log);
        Assert.Equal("one.five=1.5\r\nsecond=2\r\nthird=33\r\nfourth=4\r\n", ReadArchived(game, "update\\update.rpf", "common\\data\\settings.txt"));
        Assert.Equal("line\r\n", File.ReadAllText(Path.Combine(game, "new", "notes.txt")));
    }

    [Fact]
    public void EditsXmlWithXPath()
    {
        var game = Game();
        var package = Package("2.2", """
            <archive path="update\update.rpf" createIfNotExist="False" type="RPF7">
              <xml path="common\data\dlclist.xml">
                <add xpath="/SMandatoryPacksData/Paths" append="Last"><Item>dlcpacks:/mymod/</Item></add>
                <add xpath="/SMandatoryPacksData/Paths/Item[1]" append="Before"><Item>dlcpacks:/first/</Item></add>
                <replace xpath="//Item[text()='dlcpacks:/mpbeach/']"><Item>dlcpacks:/beach2/</Item></replace>
                <remove xpath="//Nothing"/>
              </xml>
            </archive>
            """);
        var (result, log) = Install(package, game);
        Assert.True(result.Success, log);
        var xml = ReadArchived(game, "update\\update.rpf", "common\\data\\dlclist.xml");
        Assert.Contains("<?xml version=\"1.0\" encoding=\"UTF-8\"?>", xml);
        var items = System.Text.RegularExpressions.Regex.Matches(xml, "<Item>(.*?)</Item>").Select(m => m.Groups[1].Value);
        Assert.Equal(["dlcpacks:/first/", "dlcpacks:/beach2/", "dlcpacks:/mymod/"], items);
        Assert.Contains("\r\n\t<Paths>", xml); // re-indented with tabs and CR LF
    }

    [Fact]
    public void StopsAtTheFirstFailureWithoutRollingBack()
    {
        var game = Game();
        var package = Package("2.0", """
            <add source="a.txt">first.txt</add>
            <text path="missing.txt" createIfNotExist="False"><add>x</add></text>
            <add source="a.txt">second.txt</add>
            """, ("a.txt", "a"));
        var (result, _) = Install(package, game);
        Assert.False(result.Success);
        Assert.Equal(OivInstaller.ErrorInstallation, result.ErrorCode);
        Assert.True(File.Exists(Path.Combine(game, "first.txt")));
        Assert.False(File.Exists(Path.Combine(game, "second.txt")));
    }

    [Fact]
    public void ChecksTheContentBeforeChangingAnything()
    {
        var game = Game();
        Assert.Equal(OivInstaller.ErrorMissingFiles,
            Install(Package("2.0", """<add source="a.txt">a.txt</add><add source="missing.bin">b.bin</add>""", ("a.txt", "a")), game).Result.ErrorCode);
        Assert.False(File.Exists(Path.Combine(game, "a.txt")));
        Assert.Equal(OivInstaller.ErrorIncorrectPath,
            Install(Package("2.0", """<archive path="mods\x64a.rpf" createIfNotExist="False" type="RPF7"/>"""), game).Result.ErrorCode);
    }

    [Fact]
    public void EditsPsoFilesThroughXml()
    {
        var game = Game();
        var (file, root, names) = MetaTests.Sample();
        using (var update = Rpf7Editor.Open(Path.Combine(game, "update", "update.rpf"), keys: null))
            update.AddFile("common\\data\\test.ymt", new Formats.Meta.MetaWriter(file).Write(root, []));
        var package = Package("2.2", """
            <archive path="update\update.rpf" createIfNotExist="False" type="RPF7">
              <pso path="common\data\test.ymt">
                <add xpath="/CTestRoot/items" append="Last"><Item>added</Item></add>
                <replace xpath="/CTestRoot/count"><count value="7"/></replace>
              </pso>
            </archive>
            """);
        var log = new StringBuilder();
        using var p = OivPackage.Load(package);
        var installer = new OivInstaller(p, game, false, new OivArchiveOptions(null, Rpf7TocMode.Open), line => log.AppendLine(line), Path.GetTempPath())
        {
            MetaNames = names,
        };
        Assert.True(installer.Install().Success, log.ToString());

        using var location = Rpf7Path.Open(Path.Combine(game, "update", "update.rpf", "common", "data", "test.ymt"), keys: null);
        var saved = Formats.Meta.MetaFile.Load(location.Archive.Extract((Rpf7File)location.Entry));
        var xml = new Formats.Meta.MetaXmlWriter(saved, names).Write(new Formats.Meta.MetaReader(saved).ReadRoot());
        Assert.Contains("<count value=\"7\"/>", xml);
        // "added" is not a known name, but the typed text is stored with the file, which names its hash.
        Assert.Contains("added", saved.Strings);
        Assert.Contains("<Item>first</Item>\r\n    <Item>0x12345678</Item>\r\n    <Item>added</Item>", xml);
    }

    [Fact]
    public void ModsModeCopiesArchivesFirstAndLeavesTheGameUntouched()
    {
        var game = Game();
        long originalLength = new FileInfo(Path.Combine(game, "update", "update.rpf")).Length;
        var package = Package("2.1", """
            <archive path="update\update.rpf" createIfNotExist="False" type="RPF7">
              <add source="mod.meta">x64\mod.meta</add>
            </archive>
            <add source="dlc.rpf">update\x64\dlcpacks\mymod\dlc.rpf</add>
            <text path="commandline.txt" createIfNotExist="False"><add>-mods</add></text>
            """, ("mod.meta", "<mod/>"), ("dlc.rpf", "not really an archive"));
        var (result, log) = Install(package, game, mods: true);
        Assert.True(result.Success, log);
        Assert.Equal(originalLength, new FileInfo(Path.Combine(game, "update", "update.rpf")).Length);
        Assert.Equal("<mod/>", ReadArchived(game, "mods\\update\\update.rpf", "x64\\mod.meta"));
        Assert.True(File.Exists(Path.Combine(game, "mods", "update", "x64", "dlcpacks", "mymod", "dlc.rpf")));
        Assert.False(File.Exists(Path.Combine(game, "update", "x64", "dlcpacks", "mymod", "dlc.rpf")));
        // Text and XML edits are never redirected.
        Assert.Equal("-windowed\r\n-mods\r\n", File.ReadAllText(Path.Combine(game, "commandline.txt")));
    }

    [Fact]
    public void NewerCommandsThanTheFormatAreIgnored()
    {
        var game = Game();
        var package = Package("2.0", """<xml path="does-not-exist.xml"><remove xpath="//x"/></xml>""");
        Assert.True(Install(package, game).Result.Success); // <xml> is 2.1+, so a 2.0 package just skips it
    }

    [Theory]
    [InlineData("first=1", "fi[r]st=*", true)]
    [InlineData("FIRST=1", "fi?st=?", true)]
    [InlineData("fast=1", "f[!a]st=*", false)]
    [InlineData("b=1", "[a-c]=1", true)]
    [InlineData("a.b", "a.b", true)]
    [InlineData("axb", "a.b", false)]
    public void MasksMatchWholeLines(string line, string mask, bool expected) => Assert.Equal(expected, OivInstaller.MatchesMask(line, mask));
}
