using System.Text.RegularExpressions;
using OpenSix.Core.Formats;

namespace OpenSix.Core.Tests;

public class EditorTextSearchTests
{
    [Fact]
    public void LiteralSearchFindsNonoverlappingMatchesBeforeApplyingScope()
    {
        Assert.Empty(EditorTextSearch.FindAll("aaa", "aa", TextSearchMode.Literal, true, false, new(1, 2)));
        var matches = EditorTextSearch.FindAll("cat CAT scattered _cat cat.", "cat", TextSearchMode.Literal, false, true, new(0, 27));
        Assert.Equal(new TextSearchRange[] { new(0, 3), new(4, 3), new(23, 3) }, matches);
    }

    [Fact]
    public void CapturedScopeFiltersTheMatchWithoutHidingLookarounds()
    {
        var matches = EditorTextSearch.FindAll("a-cat-a cat", "(?<=-)cat(?=-)", TextSearchMode.RegularExpression, true, true, new(2, 3));
        Assert.Equal(new TextSearchRange(2, 3), Assert.Single(matches));
        Assert.Empty(EditorTextSearch.FindAll("a-cat-a", "^cat", TextSearchMode.RegularExpression, true, false, new(2, 3)));
        Assert.Empty(EditorTextSearch.FindAll("a-cat-a", "cat-", TextSearchMode.RegularExpression, true, false, new(2, 3)));
    }

    [Fact]
    public void WildcardsRetainOptionalCharacterAndRegexSyntax()
    {
        string text = "tst test tost tint toast";
        var matches = EditorTextSearch.FindAll(text, "t?st", TextSearchMode.Wildcard, true, false, new(0, text.Length));
        Assert.Equal(new[] { "tst", "test", "tost" }, matches.Select(match => text.Substring(match.Start, match.Length)));
        Assert.Single(EditorTextSearch.FindAll("cat32\r\nbar", @"[a-z]*\d+", TextSearchMode.Wildcard, true, false, new(0, 10)));
    }

    [Fact]
    public void RegexUsesLogicalNewlinesAndOriginalOffsets()
    {
        string text = "foo\r\nbar\nfoo\rbaz\u2028foo";
        var matches = EditorTextSearch.FindAll(text, "^foo$", TextSearchMode.RegularExpression, true, false, new(0, text.Length));
        Assert.Equal(new TextSearchRange[] { new(0, 3), new(9, 3), new(17, 3) }, matches);
        Assert.Empty(EditorTextSearch.FindAll("foo\r\n", "foo.", TextSearchMode.RegularExpression, true, false, new(0, 5)));
        Assert.Equal(new TextSearchRange(0, 4), Assert.Single(
            EditorTextSearch.FindAll("foo\r\n", "(?s:foo.)", TextSearchMode.RegularExpression, true, false, new(0, 5))));
        Assert.Equal(new TextSearchRange(4, 6), Assert.Single(EditorTextSearch.FindAll("top\nmiddle\rlast", @"(?<=top\r\n)middle(?=\r\nlast)",
            TextSearchMode.RegularExpression, true, false, new(0, 15))));
        Assert.Empty(EditorTextSearch.FindAll("abc", "(?=a)", TextSearchMode.RegularExpression, true, false, new(0, 3)));
    }

    [Fact]
    public void InvalidPatternsAreReported()
    {
        Assert.ThrowsAny<ArgumentException>(() =>
            EditorTextSearch.FindAll("abc", "(", TextSearchMode.RegularExpression, true, false, new(0, 3)));
    }

    [Fact]
    public void PcreSupportsRecursiveSubpatternsAndNonemptyAlternatives()
    {
        const string text = "x ((a)) and b";
        Assert.Equal(new TextSearchRange(2, 5), Assert.Single(
            EditorTextSearch.FindAll(text, @"(\((?:[^()]++|(?1))*\))", TextSearchMode.RegularExpression, true, false, new(0, text.Length))));
        Assert.Equal(new TextSearchRange(0, 1), Assert.Single(
            EditorTextSearch.FindAll("a", "(?=a)|a", TextSearchMode.RegularExpression, true, false, new(0, 1))));
        Assert.Equal(new TextSearchRange(0, 2), Assert.Single(
            EditorTextSearch.FindAll("🌙", "^.$", TextSearchMode.RegularExpression, true, false, new(0, 2))));
    }

    [Fact]
    public void PathologicalPatternsStopAtTheSearchLimit()
    {
        string text = new string('a', 6000) + "!";
        Assert.Throws<RegexMatchTimeoutException>(() =>
            EditorTextSearch.FindAll(text, "(*NO_AUTO_POSSESS)(*NO_START_OPT)^(a+)+$", TextSearchMode.RegularExpression,
                true, false, new(0, text.Length)));
    }

    [Fact]
    public void RegexAdaptationKeepsClassesAndInlineOptionsDistinct()
    {
        string text = "a.\r\nend$\r\nb.";
        var regex = @"(?x)^a[.](?s:\r.)end\Q$\E$ # literal $ and .";
        var match = Assert.Single(EditorTextSearch.FindAll(text, regex, TextSearchMode.RegularExpression, true, false, new(0, text.Length)));
        Assert.Equal("a.\r\nend$", text.Substring(match.Start, match.Length));
        Assert.Empty(EditorTextSearch.FindAll("first\r\nsecond", "(?-m)^second$", TextSearchMode.RegularExpression, true, false, new(0, 13)));
    }

    [Theory]
    [InlineData(0, "2", 3)]
    [InlineData(4, "+1", 5)]
    [InlineData(4, "-1", 0)]
    [InlineData(0, "100", 7)]
    [InlineData(5, "-99", 0)]
    [InlineData(0, "0", 0)]
    public void GoToLineResolvesLogicalAndRelativeOffsets(int caret, string command, int expected)
    {
        Assert.True(TextLineNavigation.TryGetLineOffset("a\r\nb\nc\rd", caret, command, out int offset));
        Assert.Equal(expected, offset);
    }

    [Fact]
    public void CapturedPositionsRemainLogicalAfterAnEdit()
    {
        var position = TextLineNavigation.PositionAt("a\r\nbravo\ncat", 6);
        Assert.Equal(new TextLinePosition(2, 3), position);
        Assert.Equal(14, TextLineNavigation.OffsetAt("first line\nsecond", position));
        Assert.Equal(7, TextLineNavigation.OffsetAt("first\nb", position));
        Assert.Equal(1, TextLineNavigation.OffsetAt("x", position));
    }
}
