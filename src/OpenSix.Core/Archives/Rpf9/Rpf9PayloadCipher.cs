using System.Buffers.Binary;

namespace OpenSix.Core.Archives.Rpf9;

/// <summary>
/// One key of the cipher that encrypts parts of some RPF9 payloads (compiled scripts, settings, many meta files): a
/// 13-round T-table block cipher like the table cipher but with its own shared tables, round order and output
/// permutation, used in big-endian CTR mode. Only the block encryption is needed, to make the keystream. Found by
/// tracing the game's decrypting read (sub_141331470, block function sub_1456437C0, tables at 0x146040F30, keys at
/// 0x1466F0560).
/// </summary>
internal sealed class Rpf9PayloadCipher
{
    readonly byte[] inputSboxes;
    readonly uint[] tables;
    readonly uint[] roundKeys = new uint[60];
    readonly byte[] outputSboxes;

    /// <param name="sharedTables">The 20 KB table blob: 16 input S-boxes, then 16 T-tables of 256 little-endian words.</param>
    /// <param name="schedule">One 0x10F4-byte key: a 4-byte magic, 60 little-endian round keys, then 16 output S-boxes.</param>
    internal Rpf9PayloadCipher(ReadOnlySpan<byte> sharedTables, ReadOnlySpan<byte> schedule)
    {
        if (sharedTables.Length != Rpf9Keys.TablesLength || schedule.Length != Rpf9Keys.ScheduleLength)
            throw new ArgumentException("Invalid RPF9 payload cipher data sizes.");
        inputSboxes = sharedTables[..0x1000].ToArray();
        tables = new uint[16 * 256];
        for (int i = 0; i < tables.Length; i++)
            tables[i] = BinaryPrimitives.ReadUInt32LittleEndian(sharedTables[(0x1000 + i * 4)..]);
        for (int i = 0; i < roundKeys.Length; i++)
            roundKeys[i] = BinaryPrimitives.ReadUInt32LittleEndian(schedule[(4 + i * 4)..]);
        outputSboxes = schedule[(4 + 0xF0)..].ToArray();
    }

    uint T(int table, uint value) => tables[(table << 8) | (int)(value & 0xFF)];

    uint InputWord(ReadOnlySpan<byte> input, int at) =>
        (uint)inputSboxes[(at << 8) | input[at]] << 24 | (uint)inputSboxes[((at + 1) << 8) | input[at + 1]] << 16 |
        (uint)inputSboxes[((at + 2) << 8) | input[at + 2]] << 8 | inputSboxes[((at + 3) << 8) | input[at + 3]];

    internal void EncryptBlock(ReadOnlySpan<byte> input, Span<byte> output)
    {
        var rk = roundKeys;
        uint v6 = InputWord(input, 0) ^ rk[0];
        uint v7 = InputWord(input, 4) ^ rk[1];
        uint v8 = InputWord(input, 8) ^ rk[2];
        uint v9 = InputWord(input, 12) ^ rk[3];
        int at = 4;
        uint a0, a1, a2, a3;
        // Two rounds per pass; the 13th round ends half way through the last pass.
        for (int round = 0; ; round += 2)
        {
            a0 = rk[at] ^ T(15, v9) ^ T(0, v6 >> 24) ^ T(10, v8 >> 8) ^ T(5, v7 >> 16);
            a1 = rk[at + 1] ^ T(3, v6) ^ T(4, v7 >> 24) ^ T(9, v8 >> 16) ^ T(14, v9 >> 8);
            a2 = rk[at + 2] ^ T(7, v7) ^ T(8, v8 >> 24) ^ T(2, v6 >> 8) ^ T(13, v9 >> 16);
            a3 = rk[at + 3] ^ T(11, v8) ^ T(12, v9 >> 24) ^ T(1, v6 >> 16) ^ T(6, v7 >> 8);
            if (round == 12)
                break;
            v6 = rk[at + 4] ^ T(15, a3) ^ T(0, a0 >> 24) ^ T(10, a2 >> 8) ^ T(5, a1 >> 16);
            v7 = rk[at + 5] ^ T(3, a0) ^ T(4, a1 >> 24) ^ T(9, a2 >> 16) ^ T(14, a3 >> 8);
            v8 = rk[at + 6] ^ T(7, a1) ^ T(8, a2 >> 24) ^ T(2, a0 >> 8) ^ T(13, a3 >> 16);
            v9 = rk[at + 7] ^ T(11, a2) ^ T(12, a3 >> 24) ^ T(6, a1 >> 8) ^ T(1, a0 >> 16);
            at += 8;
        }

        Span<uint> indexes =
        [
            a0 >> 24, (a1 >> 16) & 0xFF, (a2 >> 8) & 0xFF, a3 & 0xFF,
            a1 >> 24, (a2 >> 16) & 0xFF, (a3 >> 8) & 0xFF, a0 & 0xFF,
            a2 >> 24, (a3 >> 16) & 0xFF, (a0 >> 8) & 0xFF, a1 & 0xFF,
            a3 >> 24, (a0 >> 16) & 0xFF, (a1 >> 8) & 0xFF, a2 & 0xFF,
        ];
        for (int i = 0; i < 16; i++)
            output[i] = outputSboxes[(i << 8) | (int)indexes[i]];
    }

    /// <summary>
    /// XORs the keystream into <paramref name="data"/>, which starts <paramref name="position"/> bytes into the payload.
    /// The keystream block for payload offset p is the encryption of the big-endian 128-bit counter IV + p / 16.
    /// </summary>
    internal void Apply(ReadOnlySpan<byte> iv, long position, Span<byte> data)
    {
        Span<byte> counter = stackalloc byte[16];
        Span<byte> stream = stackalloc byte[16];
        ulong high = BinaryPrimitives.ReadUInt64BigEndian(iv);
        ulong low = BinaryPrimitives.ReadUInt64BigEndian(iv[8..]);
        int done = 0;
        while (done < data.Length)
        {
            long at = position + done;
            ulong block = (ulong)(at / 16);
            ulong sumLow = low + block;
            BinaryPrimitives.WriteUInt64BigEndian(counter, high + (sumLow < low ? 1UL : 0UL));
            BinaryPrimitives.WriteUInt64BigEndian(counter[8..], sumLow);
            EncryptBlock(counter, stream);
            int skip = (int)(at % 16);
            int count = Math.Min(16 - skip, data.Length - done);
            for (int i = 0; i < count; i++)
                data[done + i] ^= stream[skip + i];
            done += count;
        }
    }
}

/// <summary>
/// An entry's payload encryption, from its row in the table's crypt column (FB89A758A3306028): a key ID, the CTR
/// algorithm (17), a 16-byte IV, and the ranges encrypted: the first <see cref="Head"/> bytes, then repeatedly
/// <see cref="Encrypted"/> bytes followed by <see cref="Clear"/> plain bytes, and the last <see cref="Tail"/> bytes.
/// Offsets count from the payload's start (for a resource, after its 16 zero bytes).
/// </summary>
public sealed class Rpf9PayloadEncryption
{
    internal const int RowSize = 64;
    public const uint FirstKeyId = 0x10000029;
    const ushort CounterAlgorithm = 17;

    public uint KeyId { get; }
    public byte[] Iv { get; }
    public long Head { get; }
    public long Encrypted { get; }
    public long Clear { get; }
    public long Tail { get; }

    Rpf9PayloadEncryption(uint keyId, byte[] iv, long head, long encrypted, long clear, long tail)
    {
        KeyId = keyId;
        Iv = iv;
        Head = head;
        Encrypted = encrypted;
        Clear = clear;
        Tail = tail;
    }

    /// <summary>Reads a crypt row; null when it is not one OpenSix can apply.</summary>
    internal static Rpf9PayloadEncryption? Parse(ReadOnlySpan<byte> row)
    {
        if (row.Length < RowSize || BinaryPrimitives.ReadUInt16LittleEndian(row[4..]) != CounterAlgorithm)
            return null;
        return new Rpf9PayloadEncryption(BinaryPrimitives.ReadUInt32LittleEndian(row), row.Slice(6, 16).ToArray(),
            Field(row, 24), Field(row, 32), Field(row, 40), Field(row, 48));
    }

    static long Field(ReadOnlySpan<byte> row, int at) => (long)Math.Min(BinaryPrimitives.ReadUInt64LittleEndian(row[at..]), long.MaxValue);

    internal static Rpf9PayloadEncryption Create(uint keyId, byte[] iv, long head, long encrypted, long clear, long tail) =>
        new(keyId, iv, head, encrypted, clear, tail);

    /// <summary>The encrypted ranges [start, end) of a payload of <paramref name="size"/> bytes, clipped to [from, to).</summary>
    internal IEnumerable<(long Start, long End)> Ranges(long size, long from, long to)
    {
        long head = Math.Min(Head, size);
        long middleEnd = Math.Max(size >= Tail ? size - Tail : 0, head);
        if (Math.Max(0, from) < Math.Min(head, to))
            yield return (Math.Max(0, from), Math.Min(head, to));
        if (Encrypted > 0)
        {
            long period = Encrypted + Clear;
            // Start at the first period that can reach [from, to).
            long first = from > head ? head + (from - head) / period * period : head;
            for (long at = first; at < middleEnd && at < to; at += period)
            {
                long start = Math.Max(at, from), end = Math.Min(Math.Min(at + Encrypted, middleEnd), to);
                if (start < end)
                    yield return (start, end);
            }
        }
        if (Math.Max(middleEnd, from) < Math.Min(size, to))
            yield return (Math.Max(middleEnd, from), Math.Min(size, to));
    }
}
