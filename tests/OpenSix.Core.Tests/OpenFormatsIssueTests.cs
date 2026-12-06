using OpenSix.Core.Formats;

namespace OpenSix.Core.Tests;

public class OpenFormatsIssueTests
{
    const string Source = @"C:\mods\props\crate.odr";

    [Theory]
    [InlineData("Line 12. Expected a number.", 12, "Expected a number.")]
    [InlineData("ONV line 4: A block has no field name.", 4, "A block has no field name.")]
    [InlineData("OXT line 7. The label is too long.", 7, "The label is too long.")]
    [InlineData("Line 3 must declare OPL version 3 or 5.", 3, "Must declare OPL version 3 or 5.")]
    [InlineData("Missing opening brace on OXT line 5.", 5, "Missing opening brace.")]
    [InlineData("Duplicate OXT label 0x00001234 on line 9.", 9, "Duplicate OXT label 0x00001234.")]
    [InlineData("Cutscene variation at line 8 requires four or five integers.", 8, "Cutscene variation requires four or five integers.")]
    [InlineData("Unterminated cutscene section near line 2.", 2, "Unterminated cutscene section.")]
    [InlineData("Data at the root level is invalid. Line 1, position 1.", 1, "Data at the root level is invalid.")]
    public void FindsTheLineInEachImporterWording(string message, int line, string text)
    {
        var issue = OpenFormatsIssue.Parse($"{Source}\n{message}");

        Assert.Equal(OpenFormatsIssueKind.Message, issue.Kind);
        Assert.Equal(Source, issue.File);
        Assert.Equal(line, issue.Line);
        Assert.Equal(text, issue.Message);
    }

    [Fact]
    public void KeepsMessagesWithoutALine()
    {
        var issue = OpenFormatsIssue.Parse($"{Source}\r\nThe IV openFormats block is missing 'shadinggroup'.");

        Assert.Equal(OpenFormatsIssueKind.Message, issue.Kind);
        Assert.Equal(Source, issue.File);
        Assert.Null(issue.Line);
        Assert.Equal("The IV openFormats block is missing 'shadinggroup'.", issue.Message);
    }

    [Fact]
    public void RecognizesAMissingPropertyOnALine()
    {
        var issue = OpenFormatsIssue.Parse($"{Source}\nLine 6. The item is missing 'Flags'.");

        Assert.Equal(OpenFormatsIssueKind.PropertyNotFound, issue.Kind);
        Assert.Equal(6, issue.Line);
        Assert.Equal("Flags", issue.Detail);
    }

    [Fact]
    public void RecognizesAMissingFile()
    {
        var issue = OpenFormatsIssue.Parse($"{Source}\nCould not find file 'C:\\mods\\props\\crate\\wood.dds'.");

        Assert.Equal(OpenFormatsIssueKind.FileNotFound, issue.Kind);
        Assert.Equal(@"C:\mods\props\crate\wood.dds", issue.Detail);
    }

    [Theory]
    [InlineData("The selected destination is no longer available for editing.")]
    [InlineData("OpenSix could not remove its temporary files in temp.\nAccess is denied.")]
    public void LeavesErrorsWithoutAFileAsTheyAre(string message)
    {
        var issue = OpenFormatsIssue.Parse(message);

        Assert.Equal(OpenFormatsIssueKind.General, issue.Kind);
        Assert.Null(issue.File);
        Assert.Equal(message, issue.Message);
    }
}
