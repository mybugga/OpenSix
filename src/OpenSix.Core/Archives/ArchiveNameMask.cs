using System.Collections;

namespace OpenSix.Core.Archives;

/// <summary>OpenIV filename mask syntax for searches that contain a star or question mark.</summary>
sealed class ArchiveNameMask(ArchiveNameMask.Part[] parts)
{
    const int MaxWildcardRuns = 30;

    internal readonly record struct Part(char Symbol, BitArray? Members = null, bool Negated = false)
    {
        public bool IsStar => Symbol == '*';

        public bool Matches(char value)
        {
            value = FoldAscii(value);
            return Members == null ? Symbol == '?' || Symbol == value
                : (value <= byte.MaxValue && Members[value]) != Negated;
        }
    }

    public static ArchiveNameMask? Parse(string pattern)
    {
        pattern = pattern.ToLowerInvariant();
        var parts = new List<Part>(pattern.Length);
        int runs = 0;
        for (int index = 0; index < pattern.Length; index++)
        {
            char symbol = pattern[index];
            if (symbol is '*' or '?' && parts.Count > 0 && parts[^1].IsStar)
                continue;
            if (symbol == '*' && ++runs > MaxWildcardRuns)
                return null;
            if (symbol == '[')
            {
                if (ReadSet(pattern, ref index) is not { } set)
                    return null;
                parts.Add(set);
            }
            else
            {
                parts.Add(new Part(FoldAscii(symbol)));
            }
        }
        return new ArchiveNameMask(parts.ToArray());
    }

    static Part? ReadSet(string pattern, ref int index)
    {
        int cursor = index + 1;
        bool negated = cursor < pattern.Length && pattern[cursor] == '!';
        if (negated)
            cursor++;
        var members = new BitArray(256);
        char previous = '\0';
        while (cursor < pattern.Length)
        {
            char value = pattern[cursor++];
            if (value == ']')
            {
                index = cursor - 1;
                return previous == '\0' ? null : new Part('[', members, negated);
            }
            if (char.IsSurrogate(value))
                continue;
            if (value == '-')
            {
                if (previous == '\0' || cursor == pattern.Length)
                    return null;
                char end = FoldAscii(pattern[cursor++]);
                for (int member = previous; member <= end; member++)
                    members[member & byte.MaxValue] = true;
                continue;
            }
            previous = FoldAscii(value);
            members[previous & byte.MaxValue] = true;
        }
        return null;
    }

    public bool Matches(string name)
    {
        name = name.ToLowerInvariant();
        int nameIndex = 0;
        int maskIndex = 0;
        int star = -1;
        int nextStart = 0;
        while (nameIndex < name.Length)
        {
            if (maskIndex < parts.Length && parts[maskIndex].IsStar)
            {
                star = maskIndex++;
                nextStart = nameIndex;
            }
            else if (maskIndex < parts.Length && parts[maskIndex].Matches(name[nameIndex]))
            {
                maskIndex++;
                nameIndex++;
            }
            else if (star >= 0)
            {
                // Give the most recent star one more character and retry the following parts.
                maskIndex = star + 1;
                nameIndex = ++nextStart;
            }
            else
            {
                return false;
            }
        }
        return maskIndex == parts.Length || (maskIndex == parts.Length - 1 && parts[maskIndex].IsStar);
    }

    static char FoldAscii(char value) => value is >= 'a' and <= 'z' ? (char)(value - ('a' - 'A')) : value;
}
