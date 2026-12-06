using System.Text;
using System.Xml.Linq;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

public sealed class Gta6FaceEngineTests : IDisposable
{
    readonly List<Rpf9Archive> opened = [];

    public void Dispose()
    {
        foreach (var archive in opened)
            archive.Dispose();
    }

    static string Gta6Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    sealed class Gta6DataFactAttribute : FactAttribute
    {
        public Gta6DataFactAttribute()
        {
            if (!File.Exists(Path.Combine(Gta6Folder, "packs.rpf")) || !File.Exists(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName)))
                Skip = "The GTA VI Xbox Series files are not available.";
        }
    }

    static readonly Lazy<Rpf9Keys> Keys = new(() => Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!);

    // The top-level archive stays open with the nested one; both are closed when the test ends.
    Rpf9Archive OpenNested(string top, string path)
    {
        var archive = Rpf9Archive.Open(Path.Combine(Gta6Folder, top), Keys.Value);
        opened.Add(archive);
        return archive.OpenNested(archive.Entries.First(entry => entry.IsArchive && entry.NameHash == Rpf9Names.Hash(path)));
    }

    // A head's facial identity and its mesh share a path hash; the identity's type tells them apart.
    static Rpf9Entry Find(Rpf9Archive archive, string path, uint kind) =>
        archive.Entries.First(entry => entry.NameHash == Rpf9Names.Hash(path) && entry.Flags == kind);

    static XElement Describe(Rpf9Archive archive, Rpf9Entry entry, string name = "", Func<uint, string?>? names = null) =>
        XDocument.Parse(Encoding.UTF8.GetString(Gta6FaceEngine.Describe(entry.Flags, archive.Extract(entry), entry.ResourceFlags!.Value, name, names))).Root!;

    // A facial identity holds one packed vector per vertex of its head mesh: the full identity the +hi mesh, _lod the
    // head's LOD 0, _lod2 its LOD 1 and _lod3 the +lo mesh. The vectors are offsets of a few centimetres at most.
    [Gta6DataFact]
    public void ReadsAFacialIdentityPerHeadVertex()
    {
        using var heads = OpenNested("packs.rpf", "packs/base/models/metapeds_head_mr");
        const string head = "head_mr1_afr_000_m_full";
        int VertexCount(string drawable, int lod)
        {
            var entry = Find(heads, drawable, Gta6DrawableFile.DictionaryKind);
            var file = Gta6DrawableFile.Load(heads.Extract(entry), entry.ResourceFlags!.Value, entry.Flags);
            return file.Drawables.Single().Model.Lods[lod].Sum(geometry => geometry.VertexCount);
        }
        foreach (var (identity, drawable, lod) in new[] { (head, head + "+hi", 0), (head + "_lod", head, 0), (head + "_lod2", head, 1), (head + "_lod3", head + "+lo", 0) })
        {
            var xml = Describe(heads, Find(heads, identity, Gta6FaceEngine.FacialIdentityKind), identity + ".zfid");
            Assert.Equal("FacialIdentity", xml.Name.LocalName);
            Assert.Equal(VertexCount(drawable, lod), (int)xml.Attribute("vertices")!);
            Assert.Equal((int)xml.Attribute("vertices")!, xml.Element("Offsets")!.Elements().Count());
            Assert.True((double)xml.Element("MeanOffsetLength")! is > 0.0005 and < 0.05);
        }
    }

    // Each row of a tangent-space table lists four other vertices of the face mesh, never the vertex itself.
    [Gta6DataFact]
    public void ReadsTheFacialTangentSpaceTables()
    {
        using var tables = OpenNested("packs.rpf", "packs/base/face_engine/tangent_space_lut");
        var entries = tables.Entries.Where(entry => entry.IsResource && entry.Flags == Gta6FaceEngine.TangentSpaceLutKind).ToList();
        Assert.Equal(5, entries.Count);
        foreach (var entry in entries)
        {
            var rows = Describe(tables, entry).Element("Vertices")!.Elements().ToList();
            Assert.True(rows.Count > 1000);
            for (int i = 0; i < rows.Count; i++)
            {
                var indices = rows[i].Value.Split(' ').Select(int.Parse).ToArray();
                Assert.Equal(4, indices.Length);
                Assert.DoesNotContain(i, indices);
                Assert.All(indices, index => Assert.InRange(index, 0, rows.Count - 1));
            }
        }
    }

    // Every compute graph has its constants beside it, linked by a 64-bit hash, and its program ends with 0x0000FF00.
    [Gta6DataFact]
    public void PairsComputeGraphsWithTheirConstants()
    {
        using var graphs = OpenNested("packs.rpf", "packs/base/compute_graphs/compute_graphs");
        var constants = graphs.Entries.Where(entry => entry.IsResource && entry.Flags == Gta6FaceEngine.ComputeGraphConstantsKind)
            .Select(entry => (string)Describe(graphs, entry).Attribute("hash")!).ToHashSet();
        var programs = graphs.Entries.Where(entry => entry.IsResource && entry.Flags == Gta6FaceEngine.ComputeGraphKind).Select(entry => Describe(graphs, entry)).ToList();
        Assert.Equal(97, programs.Count);
        Assert.All(programs, graph =>
        {
            Assert.Contains((string)graph.Attribute("hash")!, constants);
            Assert.Equal("0x0000FF00", (string)graph.Element("Program")!.Elements("Word").Last().Attribute("value")!);
        });
    }

    // A compute scheme lists face controls by the joaat of their names; each takes one or two value slots.
    [Gta6DataFact]
    public void ListsTheFaceControlsOfComputeSchemes()
    {
        using var schemes = OpenNested("packs.rpf", "packs/base/compute_graphs/compute_schemes");
        string tongue = "ctrl_analog_c_tongue1";
        var names = new Dictionary<uint, string> { [GtaHash.Joaat(tongue)] = tongue };
        int found = 0;
        foreach (var entry in schemes.Entries.Where(entry => entry.IsResource && entry.Flags == Gta6FaceEngine.ComputeSchemeKind))
        {
            var scheme = Describe(schemes, entry, names: names.GetValueOrDefault);
            var parameters = scheme.Element("Parameters")!.Elements().ToList();
            Assert.Equal((int)scheme.Attribute("parameters")!, parameters.Count);
            Assert.Equal((int)scheme.Attribute("slots")!, parameters.Sum(parameter => (int)parameter.Attribute("slots")!));
            found += parameters.Count(parameter => (string?)parameter.Attribute("name") == tongue);
        }
        Assert.True(found > 0);
    }
}
