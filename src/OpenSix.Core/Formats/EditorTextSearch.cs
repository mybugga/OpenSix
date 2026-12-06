using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using PCRE;

namespace OpenSix.Core.Formats;

public enum TextSearchMode
{
    Literal,
    RegularExpression,
    Wildcard,
}

public readonly record struct TextSearchRange(int Start, int Length)
{
    public int End => Start + Length;
}

/// <summary>Returns sorted, nonoverlapping editor matches in UTF-16 document coordinates.</summary>
public static class EditorTextSearch
{
    public static IReadOnlyList<TextSearchRange> FindAll(string text, string query, TextSearchMode mode, bool matchCase,
        bool wholeWords, TextSearchRange scope, CancellationToken cancellation = default)
    {
        if (scope.Start < 0 || scope.Length < 0 || scope.Start > text.Length - scope.Length)
            throw new ArgumentOutOfRangeException(nameof(scope));
        if (query.Length == 0 || scope.Length == 0)
            return [];

        var matches = new List<TextSearchRange>();
        if (mode == TextSearchMode.Literal)
        {
            var comparison = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            int start = 0;
            while (start < scope.End && text.Length - start >= query.Length)
            {
                cancellation.ThrowIfCancellationRequested();
                int relative = text.AsSpan(start).IndexOf(query, comparison);
                if (relative < 0)
                    break;
                int index = start + relative;
                if (index >= scope.End)
                    break;
                if (!wholeWords || (IsWordBoundary(text, index - 1) && IsWordBoundary(text, index + query.Length)))
                {
                    if (index >= scope.Start && index + query.Length <= scope.End)
                        matches.Add(new TextSearchRange(index, query.Length));
                    start = index + query.Length;
                }
                else
                    start = index + 1;
            }
            return matches;
        }

        string pattern = mode switch
        {
            TextSearchMode.RegularExpression => query,
            TextSearchMode.Wildcard => query.Replace("*", ".*", StringComparison.Ordinal).Replace("?", ".?", StringComparison.Ordinal),
            _ => throw new ArgumentOutOfRangeException(nameof(mode)),
        };
        var options = PcreOptions.MultiLine | PcreOptions.Utf | PcreOptions.AutoCallout;
        if (!matchCase)
            options |= PcreOptions.IgnoreCase;
        cancellation.ThrowIfCancellationRequested();
        PcreRegex regex;
        try
        {
            regex = new PcreRegex(pattern, new PcreRegexSettings { Options = options, NewLine = PcreNewLine.Any });
        }
        catch (PcrePatternException error)
        {
            throw new ArgumentException(error.Message, nameof(query), error);
        }

        var (subject, inserted) = NormalizePatternSubject(text, cancellation);
        var timeout = TimeSpan.FromMilliseconds(250);
        long matchStarted = Stopwatch.GetTimestamp();
        bool timedOut = false;
        try
        {
            foreach (var match in regex.Matches(subject, 0, PcreMatchOptions.NotEmpty, CheckMatch, new PcreMatchSettings()))
            {
                cancellation.ThrowIfCancellationRequested();
                matchStarted = Stopwatch.GetTimestamp();
                int start = DocumentOffset(match.Index, inserted);
                if (start >= scope.End)
                    break;
                if (start < scope.Start)
                    continue;
                int end = DocumentOffset(match.Index + match.Length, inserted);
                if (end > start && end <= scope.End)
                    matches.Add(new TextSearchRange(start, end - start));
            }
        }
        catch (PcreException error)
        {
            cancellation.ThrowIfCancellationRequested();
            if (timedOut || error.ErrorCode is PcreErrorCode.MatchLimit or PcreErrorCode.DepthLimit or PcreErrorCode.HeapLimit)
                throw new RegexMatchTimeoutException(subject, pattern, timeout);
            throw new ArgumentException(error.Message, nameof(query), error);
        }
        cancellation.ThrowIfCancellationRequested();
        if (timedOut)
            throw new RegexMatchTimeoutException(subject, pattern, timeout);
        return matches;

        PcreCalloutResult CheckMatch(PcreCallout _)
        {
            if (cancellation.IsCancellationRequested)
                return PcreCalloutResult.Abort;
            timedOut = Stopwatch.GetElapsedTime(matchStarted) >= timeout;
            return timedOut ? PcreCalloutResult.Abort : PcreCalloutResult.Pass;
        }
    }

    static bool IsWordBoundary(string text, int index) =>
        index < 0 || index >= text.Length || (!char.IsLetterOrDigit(text[index]) && text[index] != '_');

    // The pattern engines see CRLF between logical lines. Translate any inserted boundary characters back
    // to offsets in the actual document so the editor never changes its text or saved line endings.
    static (string Subject, List<int> Inserted) NormalizePatternSubject(string document, CancellationToken cancellation)
    {
        StringBuilder? subject = null;
        var inserted = new List<int>();
        int copied = 0;
        for (int index = 0; index < document.Length; index++)
        {
            char current = document[index];
            bool addCr = current == '\n' && (index == 0 || document[index - 1] != '\r');
            bool addLf = current == '\r' && (index + 1 == document.Length || document[index + 1] != '\n');
            if ((index & 0x3FFF) == 0)
                cancellation.ThrowIfCancellationRequested();
            if (!addCr && !addLf)
                continue;
            int boundary = addCr ? index : index + 1;
            subject ??= new StringBuilder(document.Length);
            subject.Append(document, copied, boundary - copied);
            inserted.Add(subject.Length);
            subject.Append(addCr ? '\r' : '\n');
            copied = boundary;
        }
        if (subject == null)
            return (document, inserted);
        subject.Append(document, copied, document.Length - copied);
        return (subject.ToString(), inserted);
    }

    static int DocumentOffset(int subjectOffset, List<int> inserted)
    {
        int index = inserted.BinarySearch(subjectOffset);
        return subjectOffset - (index >= 0 ? index : ~index);
    }

    public static int FirstMatchStartingAtOrAfter(IReadOnlyList<TextSearchRange> matches, int position) =>
        SearchBoundary(matches, position, compareEnd: false);

    public static int FirstMatchEndingAfter(IReadOnlyList<TextSearchRange> matches, int position) =>
        SearchBoundary(matches, position, compareEnd: true);

    static int SearchBoundary(IReadOnlyList<TextSearchRange> matches, int position, bool compareEnd)
    {
        int left = 0, right = matches.Count;
        while (left < right)
        {
            int middle = left + (right - left) / 2;
            var match = matches[middle];
            if (compareEnd ? match.End <= position : match.Start < position)
                left = middle + 1;
            else
                right = middle;
        }
        return left;
    }
}
