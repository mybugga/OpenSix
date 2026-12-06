using System.Globalization;

namespace OpenSix.Core.Formats;

public readonly record struct TextLinePosition(int Line, int Column);

public static class TextLineNavigation
{
    /// <summary>Resolves a 1-based logical line or a signed offset from the current line.</summary>
    public static bool TryGetLineOffset(string text, int caret, string entry, out int offset)
    {
        offset = 0;
        entry = entry.Trim();
        if (!int.TryParse(entry, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int number))
            return false;

        long targetLine = number;
        if (entry[0] is '+' or '-')
            targetLine += PositionAt(text, caret).Line;
        while (targetLine > 1 && TryNextLine(text, offset, out _, out int next))
        {
            offset = next;
            targetLine--;
        }
        return true;
    }

    public static TextLinePosition PositionAt(string text, int offset)
    {
        offset = Math.Clamp(offset, 0, text.Length);
        int line = 1, start = 0;
        while (TryNextLine(text, start, out int end, out int next))
        {
            if (next > offset)
                return new TextLinePosition(line, Math.Min(end, offset) - start);
            start = next;
            line++;
        }
        return new TextLinePosition(line, offset - start);
    }

    public static int OffsetAt(string text, TextLinePosition position)
    {
        int start = 0;
        for (int line = 1; line < position.Line; line++)
        {
            if (!TryNextLine(text, start, out _, out int next))
                return text.Length;
            start = next;
        }
        TryNextLine(text, start, out int end, out _);
        return start + Math.Clamp(position.Column, 0, end - start);
    }

    static bool TryNextLine(string text, int start, out int end, out int offset)
    {
        int relative = text.AsSpan(start).IndexOfAny('\r', '\n');
        if (relative < 0)
        {
            end = text.Length;
            offset = start;
            return false;
        }
        int newline = start + relative;
        end = newline;
        offset = newline + (text[newline] == '\r' && newline + 1 < text.Length && text[newline + 1] == '\n' ? 2 : 1);
        return true;
    }
}
