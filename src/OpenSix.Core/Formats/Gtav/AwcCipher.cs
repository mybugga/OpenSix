using System.Buffers.Binary;

namespace OpenSix.Core.Formats.Gtav;

internal static class AwcCipher
{
    const uint Delta = 0x9E3779B9;
    const uint KeyAdjustment = 0x7B3A207F;

    internal static void Decrypt(Span<byte> block, ReadOnlySpan<byte> key)
    {
        if (key.Length != Crypto.GtaVKeys.AwcKeyLength)
            throw new InvalidDataException("The GTA V AWC key must be 16 bytes.");
        if (block.Length % 4 != 0)
            throw new InvalidDataException("An encrypted AWC payload is not aligned to a 4-byte word.");
        int words = block.Length / 4;
        if (words < 2)
            return;

        Span<uint> keyWords = stackalloc uint[4];
        for (int i = 0; i < keyWords.Length; i++)
            keyWords[i] = ReadWord(key, i) ^ KeyAdjustment;

        unchecked
        {
            uint sum = Delta * (uint)(6 + 52 / words);
            uint next = ReadWord(block, 0);
            while (sum != 0)
            {
                int selector = (int)((sum >> 2) & 3);
                for (int i = words - 1; i >= 0; i--)
                {
                    uint previous = ReadWord(block, i == 0 ? words - 1 : i - 1);
                    uint shifts = ((previous >> 5) ^ (next << 2)) + ((next >> 3) ^ (previous << 4));
                    uint keyed = (sum ^ next) + (keyWords[(i & 3) ^ selector] ^ previous);
                    next = ReadWord(block, i) - (shifts ^ keyed);
                    BinaryPrimitives.WriteUInt32LittleEndian(block[(4 * i)..], next);
                }
                sum -= Delta;
            }
        }
    }

    static uint ReadWord(ReadOnlySpan<byte> bytes, int word) => BinaryPrimitives.ReadUInt32LittleEndian(bytes[(4 * word)..]);
}
