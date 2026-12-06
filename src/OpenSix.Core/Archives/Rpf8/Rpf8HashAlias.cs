using System.Globalization;

namespace OpenSix.Core.Archives.Rpf8;

internal readonly record struct Rpf8HashAlias(uint Hash, string? Extension)
{
    internal static Rpf8HashAlias? Parse(ReadOnlySpan<char> text)
    {
        if (text.Length < 10 || !text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ||
            !uint.TryParse(text.Slice(2, 8), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint hash))
            return null;
        if (text.Length == 10)
            return new(hash, null);
        if (text[10] != '.' || text.Length == 11)
            return null;
        var extension = text[11..];
        foreach (char character in extension)
            if (!char.IsAsciiLetterOrDigit(character))
                return null;
        return new(hash, extension.ToString());
    }

    internal bool Matches(Rpf8Entry entry) => entry.Hash == Hash && (Extension == null ||
        Extension.Equals(FallbackExtension(entry.ExtensionId), StringComparison.OrdinalIgnoreCase));

    internal static string FallbackExtension(byte id) => Rpf8Archive.Extension(id) ?? (id == 0xFF ? "bin" : $"ext{id:X2}");
}
