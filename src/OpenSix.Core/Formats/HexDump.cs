using System.Text;

namespace OpenSix.Core.Formats;

public static class HexDump
{
    /// <summary>Classic 16-bytes-per-line dump: offset, hex bytes, printable ASCII.</summary>
    public static string Format(ReadOnlySpan<byte> data, int maxBytes = 4 * 1024 * 1024)
    {
        int length = Math.Min(data.Length, maxBytes);
        string output = FormatRange(data[..length], 0);
        return length == data.Length ? output :
            output + $"... {data.Length - length:N0} more bytes not shown" + Environment.NewLine;
    }

    public static string FormatRange(ReadOnlySpan<byte> data, long offset)
    {
        var sb = new StringBuilder(data.Length / 16 * 78 + 64);
        for (int line = 0; line < data.Length; line += 16)
        {
            sb.Append((offset + line).ToString("X8")).Append("  ");
            for (int i = 0; i < 16; i++)
            {
                if (line + i < data.Length)
                    sb.Append(data[line + i].ToString("X2")).Append(' ');
                else
                    sb.Append("   ");
                if (i == 7)
                    sb.Append(' ');
            }
            sb.Append(' ');
            for (int i = 0; i < 16 && line + i < data.Length; i++)
            {
                byte b = data[line + i];
                sb.Append(Printable(b));
            }
            sb.AppendLine();
        }
        return sb.ToString();
    }

    public static char Printable(byte value) => value is >= 0x20 and < 0x7F ? (char)value : '.';
}
