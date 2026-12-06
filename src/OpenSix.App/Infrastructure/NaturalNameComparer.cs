namespace OpenSix.App.Infrastructure;

/// <summary>
/// OpenIV's natural name order, a port of JCL's <c>CompareNaturalText</c> (JclStrings), which OpenIV links for its
/// natural sorts. Digit runs compare by value ("grime2" before "grime10"), except that a run starting with '0'
/// stops at its first differing digit and otherwise falls through to character order, so "0x026163B0" sorts before
/// "0x02BAF22E" and "0x1F3AC057" before "0x1506C357". Letters ignore case; a leading '-' or '+' signs the number.
/// </summary>
public sealed class NaturalNameComparer : IComparer<string>
{
    public static NaturalNameComparer Instance { get; } = new();

    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y))
            return 0;
        if (x == null)
            return -1;
        if (y == null)
            return 1;

        int i = 0, j = 0, result = 0;
        while (result == 0)
        {
            if (i >= x.Length || j >= y.Length)
                return Math.Sign((x.Length - i) - (y.Length - j));
            if (IsNumberStart(x[i]) && IsNumberStart(y[j]))
            {
                int startI = i, startJ = j;
                result = CompareNumbers(x, ref i, y, ref j);
                if (i != startI || j != startJ)
                    continue;
            }
            // StrLIComp on one character, then step past it.
            result = Math.Sign(char.ToUpperInvariant(x[i]) - char.ToUpperInvariant(y[j]));
            i++;
            j++;
        }
        return result;
    }

    static bool IsNumberStart(char c) => char.IsWhiteSpace(c) || char.IsAsciiDigit(c) || c is '-' or '+';

    static int CompareNumbers(string x, ref int i, string y, ref int j)
    {
        int result = 0;
        // Leading spaces count against each other.
        while (i < x.Length && char.IsWhiteSpace(x[i]))
        {
            result--;
            i++;
        }
        while (j < y.Length && char.IsWhiteSpace(y[j]))
        {
            result++;
            j++;
        }
        bool bothNumbers = i < x.Length && IsSignOrDigit(x[i]) && j < y.Length && IsSignOrDigit(y[j]);
        if (result != 0 && !bothNumbers)
            return result;
        if (i >= x.Length || j >= y.Length)
            return result;

        result = x[i] == '-' && y[j] != '-' ? 1 : y[j] == '-' && x[i] != '-' ? -1 : 0;
        if (x[i] is '-' or '+')
            i++;
        if (y[j] is '-' or '+')
            j++;

        bool firstDifferenceBreaks = (i < x.Length && x[i] == '0') || (j < y.Length && y[j] == '0');
        bool digits = false;
        while (i < x.Length && char.IsAsciiDigit(x[i]) && j < y.Length && char.IsAsciiDigit(y[j]))
        {
            digits = true;
            if (result == 0)
                result = Math.Sign(x[i] - y[j]);
            if (firstDifferenceBreaks && result != 0)
                break;
            i++;
            j++;
        }
        // Without a leading zero, the longer run of digits is the larger number.
        if (digits && !firstDifferenceBreaks)
        {
            if (i < x.Length && char.IsAsciiDigit(x[i]))
                result = 1;
            else if (j < y.Length && char.IsAsciiDigit(y[j]))
                result = -1;
        }
        return result;
    }

    static bool IsSignOrDigit(char c) => char.IsAsciiDigit(c) || c is '-' or '+';
}
