using System.Text;
using System.Xml.Linq;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Rdr2;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

public class Gta6PsoTests
{
    static string Gta6Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    sealed class Gta6DataFactAttribute : FactAttribute
    {
        public Gta6DataFactAttribute()
        {
            if (!File.Exists(Path.Combine(Gta6Folder, "data.rpf")) || !File.Exists(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName)))
                Skip = "The GTA VI Xbox Series files are not available.";
        }
    }

    static readonly Lazy<Rpf9Keys> Keys = new(() => Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!);

    static Rpf9Archive Open(string name) => Rpf9Archive.Open(Path.Combine(Gta6Folder, name), Keys.Value);

    static bool IsPso(Rpf9Entry entry) => !entry.IsResource && entry.DetectedExtension == "psin";

    static XElement Parse(Gta6PsoDocument document) => XDocument.Parse(Encoding.UTF8.GetString(document.Xml).TrimStart('﻿')).Root!;

    static byte[] Extract(Rpf9Archive archive, string path) =>
        archive.Extract(archive.Entries.Single(entry => entry.NameHash == Rpf9Names.Hash(path)));

    [Gta6DataFact]
    public void DecodesScenariosAndGameConfig()
    {
        using var data = Open("data.rpf");

        // data/scenario/info/shared holds 16 scenario definitions.
        var scenarios = Gta6Pso.Load(Extract(data, "data/scenario/info/shared"));
        Assert.True(scenarios.ChecksumValid);
        Assert.Equal(0x1E50FDA9u, scenarios.Blocks[scenarios.RootIndex - 1].TypeHash);
        var document = Gta6PsoXml.Write(scenarios, new Gta6PsoNames());
        Assert.Empty(document.Issues);
        var root = Parse(document);
        Assert.Equal("UNK_TYPE_0x1E50FDA9", root.Name.LocalName);
        var items = root.Elements().Single().Elements("Item").ToList();
        Assert.Equal(16, items.Count);
        Assert.Equal(15, items.Count(item => (string?)item.Attribute("type") == $"UNK_TYPE_0x{GtaHash.JoaatCaseSensitive("CScenarioPlayAnimsInfo"):X8}"));

        var config = Gta6Pso.Load(Extract(data, "data/gameconfig"));
        Assert.True(config.ChecksumValid);
        Assert.Empty(Gta6PsoXml.Write(config, new Gta6PsoNames()).Issues);

        // A small unnamed file: one empty swiss-table map of hash to string.
        var small = Gta6Pso.Load(data.Extract(data.Entries.Single(entry => entry.NameHash == 0xF9DE3CC04FE4504F)));
        Assert.True(small.ChecksumValid);
        var map = small.Struct(0x531A8E25)!.Members.Single();
        Assert.Equal(Gta6PsoType.SwissMap, map.Type);
        Assert.Equal(Gta6PsoType.StringHash, map.Owner.Entries[(int)(map.Extra & 0xFFFF)].Type);
        Assert.Equal(Gta6PsoType.AtString, map.Owner.Entries[(int)(map.Extra >> 16)].Type);
        Assert.Empty(Parse(Gta6PsoXml.Write(small, new Gta6PsoNames())).Elements().Single().Elements());
    }

    [Gta6DataFact]
    public void NamesValuesFromArchivePaths()
    {
        using var data = Open("data.rpf");
        var pso = Gta6Pso.Load(Extract(data, "data/ui/loose/animatedloadingscreensdata"));
        var names = new Gta6PsoNames(paths: ["ui/loading_screen_01.ztd", "x/y/loading_screen_spinner"]);
        var xml = Encoding.UTF8.GetString(Gta6PsoXml.Write(pso, names).Xml);
        Assert.Contains(">loading_screen_spinner<", xml);
        Assert.Contains(">loading_screen_01<", xml);
        Assert.Contains($">0x{GtaHash.Joaat("loading_screen_02"):X8}<", xml);
    }

    [Gta6DataFact]
    public void DecodesEveryPsoInDataRpf()
    {
        using var data = Open("data.rpf");
        int gta6 = 0, rdr2Layout = 0, checksums = 0;
        void Walk(Rpf9Archive archive)
        {
            foreach (var entry in archive.Entries)
            {
                if (entry.IsArchive)
                {
                    using var nested = archive.OpenNested(entry);
                    Walk(nested);
                    continue;
                }
                if (!IsPso(entry))
                    continue;
                var bytes = archive.Extract(entry);
                if (!Gta6Pso.IsGta6Pso(bytes))
                {
                    Rdr2MetadataDocument.Read(bytes, new Formats.Meta.MetaNames());
                    rdr2Layout++;
                    continue;
                }
                var pso = Gta6Pso.Load(bytes);
                if (pso.ChecksumValid == true)
                    checksums++;
                var document = Gta6PsoXml.Write(pso, new Gta6PsoNames());
                Assert.True(document.Issues.Count == 0, $"{entry.Path}: {string.Join("; ", document.Issues.Take(3))}");
                gta6++;
            }
        }
        Walk(data);
        Assert.True(gta6 > 2400, $"{gta6} GTA VI PSO files");
        Assert.Equal(gta6, checksums);
        Assert.True(rdr2Layout > 0);
    }

    [Gta6DataFact]
    public void DecodesPsoFilesAcrossLevelsAndScripts()
    {
        int files = 0;
        foreach (var name in new[] { "levels.rpf", "script.rpf", "anim.rpf", "packs.rpf" })
        {
            if (!File.Exists(Path.Combine(Gta6Folder, name)))
                continue;
            using var archive = Open(name);
            // Every fourth nested archive, and up to 40 files in each, to keep the test quick.
            var sources = new List<Rpf9Archive> { archive };
            sources.AddRange(archive.Entries.Where(entry => entry.IsArchive).Where((_, index) => index % 4 == 0).Select(archive.OpenNested));
            try
            {
                foreach (var source in sources)
                    foreach (var entry in source.Entries.Where(IsPso).Take(40))
                    {
                        var bytes = source.Extract(entry);
                        if (!Gta6Pso.IsGta6Pso(bytes))
                            continue;
                        var document = Gta6PsoXml.Read(bytes, new Gta6PsoNames());
                        Assert.True(document.Issues.Count == 0, $"{name} {entry.Path}: {string.Join("; ", document.Issues.Take(3))}");
                        Parse(document);
                        files++;
                    }
            }
            finally
            {
                foreach (var source in sources.Skip(1))
                    source.Dispose();
            }
        }
        Assert.True(files > 500, $"{files} files");
    }

    [Fact]
    public void RejectsTheRdr2LayoutAndTruncatedFiles()
    {
        byte[] rdr2 = [.. "PSIN"u8, 0, 0, 0, 16, .. new byte[8], .. "PMAP"u8, 0, 0, 0, 8];
        Assert.False(Gta6Pso.IsGta6Pso(rdr2));
        byte[] gta6 = [.. "PSIN"u8, 0, 0, 0, 16, .. new byte[8], .. "LSCH"u8, 0, 0, 0, 8];
        Assert.True(Gta6Pso.IsGta6Pso(gta6));
        Assert.Throws<InvalidDataException>(() => Gta6Pso.Load(gta6));
    }
}
