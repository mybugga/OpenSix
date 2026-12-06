using OpenSix.Core.Archives;
using OpenSix.Core.Archives.Rpf9;

namespace OpenSix.Core.Tests;

public class Gta6SearchTests
{
    static string Gta6Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    const string StoryScripts = @"pack\story000\story000_script.rpf";

    sealed class Gta6DataFactAttribute : FactAttribute
    {
        public Gta6DataFactAttribute()
        {
            if (!File.Exists(Path.Combine(Gta6Folder, StoryScripts)) || !File.Exists(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName)))
                Skip = "The GTA VI Xbox Series files are not available.";
        }
    }

    static readonly Lazy<Rpf9Keys> Keys = new(() => Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!);

    [Gta6DataFact]
    public void SearchFindsFilesInsideNestedArchivesAndReadsThemByPath()
    {
        string archive = Path.Combine(Gta6Folder, StoryScripts);
        var hits = new List<SearchHit>();
        var errors = new List<string>();
        ArchiveSearch.RunRpf9(archive, SearchArea.Everywhere, ArchiveSearch.CreateMatcher("*.zscript"),
            path => Rpf9Archive.Open(path, Keys.Value), hits.Add, null, CancellationToken.None, (path, error) => errors.Add(path));

        Assert.Empty(errors);
        // All 745 story scripts sit in an archive nested in this one.
        Assert.Equal(745, hits.Count);
        Assert.All(hits, hit => Assert.True(hit is { InArchive: true, IsFolder: false } && hit.FullPath.StartsWith(archive + "\\")));

        var first = hits[0];
        byte[] data = Rpf9Path.Extract(first.FullPath, path => Rpf9Archive.Open(path, Keys.Value), out bool isResource);
        Assert.True(isResource);
        Assert.Equal(first.Size, data.Length);
    }
}
