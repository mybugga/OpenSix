using System.IO.Compression;
using System.Text;
using OpenSix.Core.Packages;

namespace OpenSix.Core.Tests;

public class OivPackageTests
{
    const string Assembly22 = """
        <?xml version="1.0" encoding="UTF-8"?>
        <package version="2.2" id="{79BA1E9B-BE88-46E5-953B-E7E6079E63C1}" target="Five">
          <metadata>
            <name>  Example Pack  </name>
            <version><major>1</major><minor>4</minor><tag>Beta</tag></version>
            <author>
              <displayName>Jane</displayName>
              <youtube linkKind="channel">JaneMods</youtube>
            </author>
            <description footerLink="https://example.org"><![CDATA[Adds things.]]></description>
            <licence><![CDATA[Free.]]></licence>
          </metadata>
          <colors>
            <headerBackground useBlackTextColor="False">$FF1E5A8C</headerBackground>
            <iconBackground>0xFFFFFFFF</iconBackground>
          </colors>
          <content>
            <add source="dlc.rpf">update/x64/dlcpacks/example/dlc.rpf</add>
          </content>
        </package>
        """;

    static string WritePackage(string assembly, bool withContent = true, string extension = ".oiv")
    {
        var path = Path.Combine(Path.GetTempPath(), $"opensix-oiv-{Guid.NewGuid():N}{extension}");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(zip.CreateEntry("assembly.xml").Open(), new UTF8Encoding(true)))
                w.Write(assembly);
            if (withContent)
                using (var s = zip.CreateEntry("content/dlc.rpf").Open())
                    s.Write([1, 2, 3]);
        }
        return path;
    }

    static string Error(Action action) => Assert.Throws<OivLoadException>(action).MessageKey;

    [Fact]
    public void ReadsVersion2Metadata()
    {
        using var p = OivPackage.Load(WritePackage(Assembly22));
        Assert.Equal("2.2", p.FormatVersion);
        Assert.Equal("Example Pack", p.Name);
        Assert.Equal("1.4 (Beta)", p.VersionText);
        Assert.Equal("Jane", p.Author);
        Assert.Equal("https://www.youtube.com/c/JaneMods", p.YouTube);
        Assert.Equal("Adds things.", p.Description.Text);
        Assert.Equal("https://example.org", p.Description.Footer?.Url);
        Assert.Equal("Free.", p.Licence?.Text);
        Assert.Equal(0xFF1E5A8Cu, p.HeaderBackground);
        Assert.Equal(0xFFFFFFFFu, p.IconBackground);
        Assert.True(p.TouchesRpf);
        Assert.True(p.SupportsGame("Five"));
        Assert.False(p.SupportsGame("five"));
        Assert.NotNull(p.FindSource("dlc.rpf"));
        Assert.NotNull(p.FindSource("DLC.RPF"));
    }

    [Fact]
    public void RejectsWrongExtension() => Assert.Equal("LOADING_ERROR_FILE_UNKNOWN_EXTENSION", Error(() => OivPackage.Load(WritePackage(Assembly22, extension: ".rar"))));

    [Fact]
    public void RequiresContentFolder() => Assert.Equal("READING_ERROR_PACKAGE_CONTENT_NOT_FOUND", Error(() => OivPackage.Load(WritePackage(Assembly22, withContent: false))));

    [Fact]
    public void RequiresBracedGuid() =>
        Assert.Equal("READING_ERROR_ASSEMBLY_BAD_PACKAGE_ID", Error(() => OivPackage.Load(WritePackage(Assembly22.Replace("{79BA1E9B-BE88-46E5-953B-E7E6079E63C1}", "79BA1E9B-BE88-46E5-953B-E7E6079E63C1")))));

    [Fact]
    public void RejectsUnknownVersion() =>
        Assert.Equal("READING_ERROR_UNSUPPORTED_VERSION", Error(() => OivPackage.Load(WritePackage(Assembly22.Replace("version=\"2.2\"", "version=\"3.0\"")))));

    [Fact]
    public void DescriptionMustBeCData() =>
        Assert.Equal("READING_ERROR_ASSEMBLY_METADATA_CORRUPTED", Error(() => OivPackage.Load(WritePackage(Assembly22.Replace("<![CDATA[Adds things.]]>", "Adds things.")))));

    [Fact]
    public void YouTubeNeedsLinkKindFrom21() =>
        Assert.Equal("READING_ERROR_ASSEMBLY_METADATA_CORRUPTED", Error(() => OivPackage.Load(WritePackage(Assembly22.Replace(" linkKind=\"channel\"", "")))));

    [Fact]
    public void ColorsRejectTrailingSpace() =>
        Assert.Equal("READING_ERROR_ASSEMBLY_COLORS_CORRUPTED", Error(() => OivPackage.Load(WritePackage(Assembly22.Replace("0xFFFFFFFF<", "0xFFFFFFFF <")))));

    [Fact]
    public void RepairsVersion1Manifests()
    {
        const string v1 = """
            <package version="1.1">
              <metadata>
                <name>Old Mod</name><author>Someone & Friends</author>
                <target><game>IV</game><game>Five</game></target>
                <description>Plain</description>
              </metadata>
              <content gameID="IV" name="Default" description="Standard">
                <archive:open path="pc\x.img" createIfNotExist="False" type="IMG3"><replace source="a.wdr">a.wdr</replace></archive:open>
              </content>
            </package>
            """;
        using var p = OivPackage.Load(WritePackage(v1, withContent: false));
        Assert.Equal("1.1", p.FormatVersion);
        Assert.Equal("Someone & Friends", p.Author);
        Assert.Equal(["IV"], p.Targets); // 1.x can never target GTA V
        Assert.Single(p.ContentSections);
    }

    [Theory]
    [InlineData("12", true, 12)]
    [InlineData("  7", true, 7)]
    [InlineData("$FF", true, 255)]
    [InlineData("0x10", true, 16)]
    [InlineData("7 ", false, 0)]
    [InlineData("", false, 0)]
    public void DelphiIntegers(string text, bool ok, long expected)
    {
        Assert.Equal(ok, OivPackage.TryDelphiInt(text, out long value));
        if (ok)
            Assert.Equal(expected, value);
    }
}
