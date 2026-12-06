using OpenSix.Core.Archives;
using OpenSix.Core.Archives.Rpf7;

namespace OpenSix.Core.Tests;

public class ArchiveSearchMaskTests
{
    [Theory]
    [InlineData("*_lod[1-3].ydr", "Vehicle_LOD2.YDR", true)]
    [InlineData("*_lod[1-3].ydr", "Vehicle_LOD4.YDR", false)]
    [InlineData("*_lod[!1-3].ydr", "Vehicle_LOD4.YDR", true)]
    [InlineData("*_lod[!1-3].ydr", "Vehicle_LOD2.YDR", false)]
    [InlineData("*[ab].txt", "ITEMA.txt", true)]
    [InlineData("file?.txt", "file12.txt", false)]
    [InlineData("file?.txt", "archive-file1.txt", false)]
    [InlineData("file*?.txt", "file.txt", true)]
    [InlineData("file[12].txt", "notes file[12].txt backup", true)]
    [InlineData("file[12].txt", "file1.txt", false)]
    [InlineData("*item[].txt", "prefix *item[].txt suffix", true)]
    [InlineData("*item[].txt", "myitem[].txt", false)]
    [InlineData("Café*.txt", "CAFÉ-final.txt", true)]
    public void MatchesOpenIvSearchMasks(string pattern, string name, bool expected)
    {
        Assert.Equal(expected, ArchiveSearch.CreateMatcher(pattern)(name));
    }

    [Fact]
    public void SearchesDiskAndArchiveEntriesWithTheSameMask()
    {
        var folder = Directory.CreateTempSubdirectory("opensix-search-mask-");
        File.WriteAllText(Path.Combine(folder.FullName, "model1.ydr"), "loose");
        File.WriteAllText(Path.Combine(folder.FullName, "model3.ydr"), "unmatched");
        using (var editor = Rpf7Editor.Create(Path.Combine(folder.FullName, "models.rpf")))
        {
            editor.AddFile("props/model2.ydr", "nested"u8.ToArray());
            editor.AddFile("props/model4.ydr", "unmatched"u8.ToArray());
        }

        var hits = new List<SearchHit>();
        ArchiveSearch.Run(folder.FullName, SearchArea.Everywhere, ArchiveSearch.CreateMatcher("model*[1-2].ydr"),
            keys: null, hits.Add, onProgress: null, CancellationToken.None);

        Assert.Collection(hits.OrderBy(hit => hit.Name),
            hit =>
            {
                Assert.Equal("model1.ydr", hit.Name);
                Assert.False(hit.InArchive);
            },
            hit =>
            {
                Assert.Equal("model2.ydr", hit.Name);
                Assert.True(hit.InArchive);
            });
    }
}
