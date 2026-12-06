using System.Globalization;
using System.Text.RegularExpressions;

namespace OpenSix.Core.Formats;

/// <summary>The kinds of openFormats errors that OpenIV's validator window words with a message of its own.</summary>
public enum OpenFormatsIssueKind
{
    /// <summary>An error with no file, such as a destination that is no longer available.</summary>
    General,
    /// <summary>A file's error, shown as "file(Line n): message" when its line is known.</summary>
    Message,
    /// <summary>A file that could not be found; <see cref="OpenFormatsIssue.Detail"/> names it.</summary>
    FileNotFound,
    /// <summary>A required property is missing; <see cref="OpenFormatsIssue.Detail"/> names it.</summary>
    PropertyNotFound,
}

/// <summary>
/// One import or validation error, split into the parts OpenIV's openFormats validator shows: the file, the line, and the
/// message. Importers report errors as "source path, newline, message", with line numbers inside the message in several
/// wordings ("Line 4. ...", "ONV line 4: ...", "... on OXT line 4.", XML's "Line 4, position 2."). Parsing them here keeps
/// the importers unchanged, so new importers that report the same way get the same presentation.
/// </summary>
public sealed record OpenFormatsIssue(OpenFormatsIssueKind Kind, string? File, int? Line, string Message, string? Detail = null)
{
    static readonly Regex LeadingLine = new(
        @"^(?:[A-Z]{2,4} )?[Ll]ine (?<line>\d+)(?:[.:]\s*|\s+(?=[a-z]))(?<rest>.+)$", RegexOptions.Singleline | RegexOptions.CultureInvariant);
    static readonly Regex InnerLine = new(
        @"^(?<head>.+?) (?:on|at|near) (?:[A-Z]{2,4} )?line (?<line>\d+)(?<tail>\b.*)$", RegexOptions.Singleline | RegexOptions.CultureInvariant);
    static readonly Regex XmlPosition = new(
        @"^(?<head>.+?)\s*Line (?<line>\d+), position \d+\.$", RegexOptions.Singleline | RegexOptions.CultureInvariant);
    static readonly Regex MissingFile = new(
        @"^Could not find (?:file|a part of the path) '(?<file>[^']+)'\.$", RegexOptions.CultureInvariant);
    static readonly Regex MissingProperty = new(
        @"^.*\bis missing '(?<name>[^']+)'\.$", RegexOptions.CultureInvariant);

    /// <summary>Splits one reported error. The first line is the file when the report starts with a rooted path.</summary>
    public static OpenFormatsIssue Parse(string issue)
    {
        string text = issue.Trim();
        string? file = null;
        int split = text.IndexOf('\n');
        if (split > 0 && IsPath(text[..split].TrimEnd('\r')))
        {
            file = text[..split].TrimEnd('\r');
            text = text[(split + 1)..].Trim();
        }

        if (MissingFile.Match(text) is { Success: true } missing)
            return new OpenFormatsIssue(OpenFormatsIssueKind.FileNotFound, file, null, text, missing.Groups["file"].Value);

        int? line = null;
        if (XmlPosition.Match(text) is { Success: true } xml)
        {
            line = Number(xml.Groups["line"].Value);
            text = xml.Groups["head"].Value.Trim();
        }
        else if (LeadingLine.Match(text) is { Success: true } leading)
        {
            line = Number(leading.Groups["line"].Value);
            text = Capitalized(leading.Groups["rest"].Value.Trim());
        }
        else if (InnerLine.Match(text) is { Success: true } inner)
        {
            line = Number(inner.Groups["line"].Value);
            text = inner.Groups["head"].Value + inner.Groups["tail"].Value;
            if (!text.EndsWith('.'))
                text += ".";
        }

        if (file == null)
            return new OpenFormatsIssue(OpenFormatsIssueKind.General, null, line, text);
        if (line != null && MissingProperty.Match(text) is { Success: true } property)
            return new OpenFormatsIssue(OpenFormatsIssueKind.PropertyNotFound, file, line, text, property.Groups["name"].Value);
        return new OpenFormatsIssue(OpenFormatsIssueKind.Message, file, line, text);
    }

    static bool IsPath(string text) =>
        text.Length > 2 && text.IndexOfAny(Path.GetInvalidPathChars()) < 0 &&
        (text[1] == ':' && (text[2] == '\\' || text[2] == '/') || text.StartsWith(@"\\", StringComparison.Ordinal));

    static int Number(string text) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value) ? value : 0;

    static string Capitalized(string text) => text.Length > 0 && char.IsLower(text[0]) ? char.ToUpperInvariant(text[0]) + text[1..] : text;
}
