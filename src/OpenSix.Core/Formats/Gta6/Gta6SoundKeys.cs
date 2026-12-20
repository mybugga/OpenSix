using System.Buffers.Binary;
using System.Security.Cryptography;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// The two 128-bit XXTEA keys of the bank name table in a GTA VI Sounds REL: one for modules whose path contains
/// "common" (key ID 0xAC9E7E35), one for the others (key ID 0x5B3F458A). Nothing is shipped with OpenSix: the keys are
/// read from the user's own game_scarlett_master.exe and checked against SHA-256 fingerprints.
/// </summary>
internal sealed class Gta6SoundKeys
{
    const uint CommonKeyId = 0xAC9E7E35, OtherKeyId = 0x5B3F458A;
    // Game build 1.0.2.1.
    static readonly byte[] CommonSha256 = Convert.FromHexString("84B94439CCE9EA4DA35EC876F4A124C35B48C3E40EB89FA660A1CA50D1305F22");
    static readonly byte[] OtherSha256 = Convert.FromHexString("9C8C338588A84C716A7B72D97A6590909E3A50D9A7BD6E9894C4764A7F9D9677");

    public byte[] Common { get; }
    public byte[] Other { get; }

    Gta6SoundKeys(byte[] common, byte[] other)
    {
        Common = common;
        Other = other;
    }

    internal static Gta6SoundKeys CreateUnverified(byte[] common, byte[] other) => new(common, other);

    /// <summary>The key the game uses for a module, by whether its path contains "common".</summary>
    public byte[] For(string module) => module.Contains("common", StringComparison.OrdinalIgnoreCase) ? Common : Other;

    /// <summary>
    /// Finds the keys through the game's key lookups (<c>cmp ecx, keyId; jne; lea rax, [rip+key]</c>), of which the
    /// executable has several per subsystem, keeping the key whose fingerprint matches. Null when either is missing.
    /// </summary>
    public static Gta6SoundKeys? FindInExecutable(string executablePath)
    {
        byte[] image = File.ReadAllBytes(executablePath);
        var sections = Sections(image);
        byte[]? common = Find(image, sections, CommonKeyId, CommonSha256), other = Find(image, sections, OtherKeyId, OtherSha256);
        return common == null || other == null ? null : new(common, other);
    }

    static byte[]? Find(byte[] image, List<(uint Rva, uint Size, uint Raw)> sections, uint keyId, byte[] fingerprint)
    {
        Span<byte> pattern = [0x81, 0xF9, 0, 0, 0, 0];
        BinaryPrimitives.WriteUInt32LittleEndian(pattern[2..], keyId);
        Span<byte> hash = stackalloc byte[32];
        for (int at = image.AsSpan().IndexOf(pattern); at >= 0;)
        {
            int lea = at + pattern.Length + 2;
            if (lea + 7 <= image.Length && image[at + pattern.Length] == 0x75
                && image.AsSpan(lea, 3).SequenceEqual((ReadOnlySpan<byte>)[0x48, 0x8D, 0x05]) && ToRva(sections, lea + 7) is uint next)
            {
                uint target = next + (uint)BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(lea + 3));
                if (ToOffset(sections, target) is int key && key + 16 <= image.Length)
                {
                    SHA256.HashData(image.AsSpan(key, 16), hash);
                    if (hash.SequenceEqual(fingerprint))
                        return image.AsSpan(key, 16).ToArray();
                }
            }
            int skip = image.AsSpan(at + 1).IndexOf(pattern);
            at = skip < 0 ? -1 : at + 1 + skip;
        }
        return null;
    }

    static List<(uint Rva, uint Size, uint Raw)> Sections(byte[] image)
    {
        if (image.Length < 0x40 || image[0] != 'M' || image[1] != 'Z')
            throw new InvalidDataException("Expected the game's executable (a PE image).");
        int pe = BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(0x3C));
        if (pe < 0 || pe + 24 > image.Length || BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(pe)) != 0x00004550)
            throw new InvalidDataException("Expected the game's executable (a PE image).");
        int count = BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(pe + 6));
        int table = pe + 24 + BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(pe + 20));
        var sections = new List<(uint, uint, uint)>();
        for (int i = 0; i < count && table + 40 * (i + 1) <= image.Length; i++)
        {
            var header = image.AsSpan(table + 40 * i);
            sections.Add((BinaryPrimitives.ReadUInt32LittleEndian(header[12..]), BinaryPrimitives.ReadUInt32LittleEndian(header[16..]),
                BinaryPrimitives.ReadUInt32LittleEndian(header[20..])));
        }
        return sections;
    }

    static uint? ToRva(List<(uint Rva, uint Size, uint Raw)> sections, int offset)
    {
        foreach (var (rva, size, raw) in sections)
            if ((uint)offset >= raw && (uint)offset < raw + size)
                return rva + (uint)offset - raw;
        return null;
    }

    static int? ToOffset(List<(uint Rva, uint Size, uint Raw)> sections, uint rva)
    {
        foreach (var (start, size, raw) in sections)
            if (rva >= start && rva < start + size)
                return (int)(raw + rva - start);
        return null;
    }
}
