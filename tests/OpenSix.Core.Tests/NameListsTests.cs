using System.IO.Compression;
using System.Text;
using OpenSix.Core.Archives.Rpf9;

namespace OpenSix.Core.Tests;

/// <summary>
/// The order a name list is read in: the user's file in the Names folder, then the copy a local build embedded (the
/// opt-in OpenSixEmbedNames switch), then none. Only made-up lines are used here.
/// </summary>
public sealed class NameListsTests : IDisposable
{
    readonly string folder = Path.Combine(Path.GetTempPath(), "opensix-namelists-" + Guid.NewGuid().ToString("N"));

    public NameListsTests() => Directory.CreateDirectory(folder);

    public void Dispose() => Directory.Delete(folder, recursive: true);

    /// <summary>Manifest resources as a build with the switch on embeds them: gzipped, named OpenSix.Names.&lt;file&gt;.gz.</summary>
    static Func<string, Stream?> Embedded(params (string File, string[] Lines)[] lists)
    {
        var resources = new Dictionary<string, byte[]>();
        foreach (var (file, lines) in lists)
        {
            using var compressed = new MemoryStream();
            using (var gzip = new GZipStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
                gzip.Write(Encoding.UTF8.GetBytes(string.Join("\n", lines) + "\n"));
            resources[NameLists.ResourcePrefix + file + ".gz"] = compressed.ToArray();
        }
        return file => NameLists.OpenEmbedded(name => resources.TryGetValue(name, out var data) ? new MemoryStream(data) : null, file);
    }

    [Fact]
    public void TheUsersFileComesBeforeTheEmbeddedCopy()
    {
        string path = Path.Combine(folder, "gta6-bones.txt");
        File.WriteAllLines(path, ["# made up", "user_bone_a", "user_bone_b"]);
        var embedded = Embedded(("gta6-bones.txt", ["# made up", "embedded_bone"]));

        Assert.Equal(["# made up", "user_bone_a", "user_bone_b"], NameLists.ReadAllLines(path, embedded));
    }

    [Fact]
    public void TheEmbeddedCopyIsUsedWhenTheUserHasNoFile()
    {
        string path = Path.Combine(folder, "gta6-bones.txt");
        var embedded = Embedded(("gta6-bones.txt", ["# made up", "embedded_bone_a", "embedded_bone_b"]), ("gta6-paths.txt", ["other/list"]));

        Assert.Equal(["# made up", "embedded_bone_a", "embedded_bone_b"], NameLists.ReadAllLines(path, embedded));
        using var stream = NameLists.Open(path, embedded);
        Assert.NotNull(stream);
    }

    [Fact]
    public void NothingIsReadWhenThereIsNeitherFileNorEmbeddedCopy()
    {
        string path = Path.Combine(folder, "gta6-script-builtins-exe.tsv");
        var embedded = Embedded(("gta6-bones.txt", ["embedded_bone"]));

        Assert.Empty(NameLists.ReadAllLines(path, embedded));
        Assert.Null(NameLists.Open(path, embedded));
        // A build without the switch has no embedded copies at all.
        Assert.Empty(NameLists.ReadAllLines(path, null));
    }

    [Fact]
    public void ListsOutsideTheNamesFolderNeverFallBack()
    {
        // Whatever this build embedded, a list elsewhere is only ever the file itself.
        foreach (string name in (string[])["gta6-paths.txt", "gta6-bones.txt", "gta6-script-builtins-exe.tsv"])
        {
            string path = Path.Combine(folder, name);
            Assert.False(NameLists.Exists(path));
            Assert.Empty(NameLists.ReadAllLines(path));
            Assert.Null(NameLists.Open(path));
        }
    }

    [Fact]
    public void ArchivePathsLoadFromAnEmbeddedCopy()
    {
        string path = Path.Combine(folder, "gta6-paths.txt");
        var embedded = Embedded(("gta6-paths.txt", ["# OpenSix GTA VI archive paths v" + Rpf9Names.Version, "made/up/first.txt", "Made\\Up\\Second"]));

        var names = Rpf9Names.Load(NameLists.ReadAllLines(path, embedded));

        Assert.Equal(2, names.Count);
        Assert.Equal("made/up/second", names.Find(Rpf9Names.Hash("made/up/second")));
        Assert.False(names.IsPartial);

        // The user's own list, once there is one, replaces it.
        File.WriteAllLines(path, ["# OpenSix GTA VI archive paths v" + Rpf9Names.Version, "# partial", "user/only/path"]);
        names = Rpf9Names.Load(NameLists.ReadAllLines(path, embedded));
        Assert.Equal(["user/only/path"], names.Paths);
        Assert.True(names.IsPartial);
    }
}
