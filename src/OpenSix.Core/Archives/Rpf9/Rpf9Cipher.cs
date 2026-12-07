using System.Buffers.Binary;
using System.Numerics;

namespace OpenSix.Core.Archives.Rpf9;

/// <summary>
/// One key schedule of the RPF9 table cipher: a 13-round T-table block cipher (16 input S-boxes and 16 T-tables shared
/// by every key, 60 round keys and 16 output S-boxes per key) used in CBC mode with a fixed IV. Ported from forge9's
/// <c>crypto.rs</c> by nineforge0 (MIT, see THIRD-PARTY-NOTICES.md).
/// </summary>
/// <remarks>
/// Encryption, for writing archives, runs the rounds backwards. Each round's output word is the XOR of four table
/// lookups, and every table is a linear map (over GF(2)) after a byte substitution, whose images for the four lookups of
/// a word together span all 32 bits. A word therefore splits back into its four lookups through one 32×32 bit-matrix
/// inverse, and each lookup into its byte; the input and output S-boxes are byte permutations.
/// </remarks>
internal sealed class Rpf9Cipher
{
    internal static ReadOnlySpan<byte> Iv => [0xC1, 0x7A, 0xAD, 0x4C, 0x53, 0xD6, 0x0E, 0xFA, 0xD6, 0x01, 0xD6, 0xAE, 0xBA, 0x5F, 0xC6, 0x0E];

    readonly byte[] inputSboxes;
    readonly uint[] tables;
    readonly uint[] roundKeys = new uint[60];
    readonly byte[] outputSboxes;

    /// <param name="sharedTables">The 20 KB table blob: 16 input S-boxes, then 16 T-tables of 256 little-endian words.</param>
    /// <param name="schedule">One 0x10F4-byte key: a 4-byte magic, 60 little-endian round keys, then 16 output S-boxes.</param>
    internal Rpf9Cipher(ReadOnlySpan<byte> sharedTables, ReadOnlySpan<byte> schedule)
    {
        if (sharedTables.Length != Rpf9Keys.TablesLength || schedule.Length != Rpf9Keys.ScheduleLength)
            throw new ArgumentException("Invalid RPF9 cipher data sizes.");
        inputSboxes = sharedTables[..0x1000].ToArray();
        tables = new uint[16 * 256];
        for (int i = 0; i < tables.Length; i++)
            tables[i] = BinaryPrimitives.ReadUInt32LittleEndian(sharedTables[(0x1000 + i * 4)..]);
        for (int i = 0; i < roundKeys.Length; i++)
            roundKeys[i] = BinaryPrimitives.ReadUInt32LittleEndian(schedule[(4 + i * 4)..]);
        outputSboxes = schedule[(4 + 0xF0)..].ToArray();
    }

    uint T(int table, uint value) => tables[(table << 8) | (int)(value & 0xFF)];

    // The four lookups of each round's output words: the table, and the shift of the state word it reads, for state
    // words 0-3. DecryptBlock spells these out with its own variable names.
    static readonly (int Table, int Shift)[][] RoundLookups =
    [
        [(0, 24), (7, 0), (10, 8), (13, 16)],
        [(1, 16), (4, 24), (11, 0), (14, 8)],
        [(2, 8), (5, 16), (8, 24), (15, 0)],
        [(3, 0), (6, 8), (9, 16), (12, 24)],
    ];

    // The state word and shift each output byte comes from, the last state being (w7, w9, w8, w10).
    static readonly (int Word, int Shift)[] OutputBytes =
    [
        (0, 24), (3, 16), (2, 8), (1, 0), (1, 24), (0, 16), (3, 8), (2, 0),
        (2, 24), (1, 16), (0, 8), (3, 0), (3, 24), (2, 16), (1, 8), (0, 0),
    ];

    uint InputWord(ReadOnlySpan<byte> input, int at) =>
        (uint)inputSboxes[(at << 8) | input[at]] << 24 | (uint)inputSboxes[((at + 1) << 8) | input[at + 1]] << 16 |
        (uint)inputSboxes[((at + 2) << 8) | input[at + 2]] << 8 | inputSboxes[((at + 3) << 8) | input[at + 3]];

    internal void DecryptBlock(ReadOnlySpan<byte> input, Span<byte> output)
    {
        var rk = roundKeys;
        uint w5 = InputWord(input, 0) ^ rk[0];
        uint w6 = InputWord(input, 4) ^ rk[1];
        uint w13 = InputWord(input, 8) ^ rk[2];
        uint w4 = InputWord(input, 12) ^ rk[3];

        int at = 5;
        uint w7, w9, w8, w10, b1, b2, b3;
        // Two rounds per pass; the 13th round ends half way through the last pass.
        for (int round = 0; ; round += 2)
        {
            w7 = T(10, w13 >> 8) ^ T(13, w4 >> 16) ^ T(0, w5 >> 24) ^ T(7, w6) ^ rk[at - 1];
            w9 = T(1, w5 >> 16) ^ T(14, w4 >> 8) ^ T(4, w6 >> 24) ^ T(11, w13) ^ rk[at];
            w8 = T(5, w6 >> 16) ^ T(2, w5 >> 8) ^ T(8, w13 >> 24) ^ T(15, w4) ^ rk[at + 1];
            w10 = T(9, w13 >> 16) ^ T(6, w6 >> 8) ^ T(12, w4 >> 24) ^ T(3, w5) ^ rk[at + 2];
            b1 = (w7 >> 16) & 0xFF;
            b2 = (w10 >> 8) & 0xFF;
            b3 = (w9 >> 16) & 0xFF;
            if (round == 12)
                break;
            w5 = T(10, w8 >> 8) ^ T(13, w10 >> 16) ^ T(0, w7 >> 24) ^ T(7, w9) ^ rk[at + 3];
            w6 = T(1, b1) ^ T(14, b2) ^ T(4, w9 >> 24) ^ T(11, w8) ^ rk[at + 4];
            w13 = T(2, w7 >> 8) ^ T(5, b3) ^ T(8, w8 >> 24) ^ T(15, w10) ^ rk[at + 5];
            w4 = T(6, w9 >> 8) ^ T(9, w8 >> 16) ^ T(12, w10 >> 24) ^ T(3, w7) ^ rk[at + 6];
            at += 8;
        }

        Span<uint> indexes =
        [
            w7 >> 24, (w10 >> 16) & 0xFF, (w8 >> 8) & 0xFF, w9 & 0xFF,
            w9 >> 24, b1, b2, w8 & 0xFF,
            w8 >> 24, b3, (w7 >> 8) & 0xFF, w10 & 0xFF,
            w10 >> 24, (w8 >> 16) & 0xFF, (w9 >> 8) & 0xFF, w7 & 0xFF,
        ];
        for (int i = 0; i < 16; i++)
            output[i] = outputSboxes[(i << 8) | (int)indexes[i]];
    }

    Inverse? inverse;

    /// <summary>The tables that undo the rounds, built on first use (only writing needs them).</summary>
    sealed class Inverse
    {
        public readonly byte[] InputSboxes = new byte[16 * 256];
        public readonly byte[] OutputSboxes = new byte[16 * 256];
        // Per output word: the XOR of its four tables' values at 0; the bit-matrix inverse as four byte-indexed tables (a
        // value's coordinates are the XOR of its bytes' entries); and per lookup, the byte behind each coordinate byte.
        readonly uint[] constants = new uint[4];
        readonly uint[] coordinates = new uint[4 * 1024];
        readonly byte[] lookupBytes = new byte[4 * 1024];

        public Inverse(Rpf9Cipher cipher)
        {
            for (int i = 0; i < 16 * 256; i++)
            {
                InputSboxes[(i & ~0xFF) | cipher.inputSboxes[i]] = (byte)i;
                OutputSboxes[(i & ~0xFF) | cipher.outputSboxes[i]] = (byte)i;
            }
            Span<uint> columns = stackalloc uint[32];
            for (int word = 0; word < 4; word++)
            {
                var lookups = RoundLookups[word];
                uint constant = 0;
                for (int lookup = 0; lookup < 4; lookup++)
                {
                    int table = lookups[lookup].Table;
                    constant ^= cipher.T(table, 0);
                    var basis = columns.Slice(lookup * 8, 8);
                    int found = 0;
                    for (uint x = 1; x < 256 && found < 8; x++)
                        if (Reduce(cipher.T(table, x) ^ cipher.T(table, 0), basis[..found]) is not 0 and var reduced)
                            Insert(reduced, basis, ref found);
                    if (found != 8)
                        throw new InvalidDataException("The RPF9 cipher tables can't be inverted.");
                }
                constants[word] = constant;
                var rows = Invert(columns);
                var wordCoordinates = coordinates.AsSpan(word * 1024, 1024);
                for (int b = 0; b < 4; b++)
                    for (int v = 0; v < 256; v++)
                        wordCoordinates[b * 256 + v] = Apply(rows, (uint)v << (8 * b));
                var bytes = lookupBytes.AsSpan(word * 1024, 1024);
                for (int lookup = 0; lookup < 4; lookup++)
                {
                    int table = lookups[lookup].Table;
                    for (uint x = 0; x < 256; x++)
                    {
                        uint c = CoordinatesOf(wordCoordinates, cipher.T(table, x) ^ cipher.T(table, 0));
                        // A lookup's values have coordinates in its own byte only.
                        if ((c & ~(0xFFu << (8 * lookup))) != 0)
                            throw new InvalidDataException("The RPF9 cipher tables can't be inverted.");
                        bytes[lookup * 256 + (int)(c >> (8 * lookup))] = (byte)x;
                    }
                }
            }
        }

        static uint CoordinatesOf(ReadOnlySpan<uint> table, uint value) =>
            table[(int)(value & 0xFF)] ^ table[256 + (int)((value >> 8) & 0xFF)] ^
            table[512 + (int)((value >> 16) & 0xFF)] ^ table[768 + (int)(value >> 24)];

        /// <summary>The bytes the four lookups of an output word read, from the word with its round key removed.</summary>
        public void Split(int word, uint value, Span<uint> bytes)
        {
            uint c = CoordinatesOf(coordinates.AsSpan(word * 1024, 1024), value ^ constants[word]);
            for (int lookup = 0; lookup < 4; lookup++)
                bytes[lookup] = lookupBytes[word * 1024 + lookup * 256 + (int)((c >> (8 * lookup)) & 0xFF)];
        }

        // The basis is kept in echelon form, ordered by highest bit, so reducing from the highest vector down works.
        static uint Reduce(uint value, ReadOnlySpan<uint> basis)
        {
            foreach (uint vector in basis)
                if ((value ^ vector) < value)
                    value ^= vector;
            return value;
        }

        static void Insert(uint vector, Span<uint> basis, ref int count)
        {
            int at = count++;
            for (; at > 0 && basis[at - 1] < vector; at--)
                basis[at] = basis[at - 1];
            basis[at] = vector;
        }

        /// <summary>Rows of the inverse of the 32×32 bit matrix with these columns: coordinate c = parity(row c AND y).</summary>
        static uint[] Invert(ReadOnlySpan<uint> columns)
        {
            var rows = new uint[32];
            var inverse = new uint[32];
            for (int r = 0; r < 32; r++)
            {
                for (int c = 0; c < 32; c++)
                    rows[r] |= ((columns[c] >> r) & 1) << c;
                inverse[r] = 1u << r;
            }
            for (int c = 0; c < 32; c++)
            {
                int pivot = c;
                while (pivot < 32 && ((rows[pivot] >> c) & 1) == 0)
                    pivot++;
                if (pivot == 32)
                    throw new InvalidDataException("The RPF9 cipher tables can't be inverted.");
                (rows[c], rows[pivot]) = (rows[pivot], rows[c]);
                (inverse[c], inverse[pivot]) = (inverse[pivot], inverse[c]);
                for (int r = 0; r < 32; r++)
                {
                    if (r != c && ((rows[r] >> c) & 1) != 0)
                    {
                        rows[r] ^= rows[c];
                        inverse[r] ^= inverse[c];
                    }
                }
            }
            return inverse;
        }

        static uint Apply(uint[] rows, uint value)
        {
            uint result = 0;
            for (int c = 0; c < 32; c++)
                result |= (uint)(BitOperations.PopCount(rows[c] & value) & 1) << c;
            return result;
        }
    }

    /// <summary>The block that <see cref="DecryptBlock"/> turns into <paramref name="input"/>: the rounds run backwards.</summary>
    internal void EncryptBlock(ReadOnlySpan<byte> input, Span<byte> output)
    {
        var inv = inverse ??= new Inverse(this);
        Span<uint> state = stackalloc uint[4];
        Span<uint> next = stackalloc uint[4];
        Span<uint> bytes = stackalloc uint[4];
        for (int i = 0; i < 16; i++)
            state[OutputBytes[i].Word] |= (uint)inv.OutputSboxes[(i << 8) | input[i]] << OutputBytes[i].Shift;
        for (int round = 12; round >= 0; round--)
        {
            next.Clear();
            for (int word = 0; word < 4; word++)
            {
                inv.Split(word, state[word] ^ roundKeys[4 + 4 * round + word], bytes);
                for (int lookup = 0; lookup < 4; lookup++)
                    next[lookup] |= bytes[lookup] << RoundLookups[word][lookup].Shift;
            }
            next.CopyTo(state);
        }
        for (int word = 0; word < 4; word++)
        {
            uint value = state[word] ^ roundKeys[word];
            for (int b = 0; b < 4; b++)
            {
                int at = word * 4 + b;
                output[at] = inv.InputSboxes[(at << 8) | (int)((value >> (24 - 8 * b)) & 0xFF)];
            }
        }
    }

    /// <summary>Encrypts whole 16-byte blocks in place, as the game's tables are; a trailing partial block is left as it is.</summary>
    internal void EncryptCbc(Span<byte> data)
    {
        Span<byte> previous = stackalloc byte[16];
        Iv.CopyTo(previous);
        for (int pos = 0; pos <= data.Length - 16; pos += 16)
        {
            var block = data.Slice(pos, 16);
            for (int i = 0; i < 16; i++)
                block[i] ^= previous[i];
            EncryptBlock(block, block);
            block.CopyTo(previous);
        }
    }

    /// <summary>Decrypts whole 16-byte blocks in place; a trailing partial block is left as it is.</summary>
    internal void DecryptCbc(Span<byte> data) => DecryptCbc(data, Iv);

    // Tables at least this long are decrypted in parallel, in runs of this many bytes.
    const int ParallelRunLength = 64 * 1024;

    /// <summary>
    /// Decrypts as <see cref="DecryptCbc(Span{byte})"/> does. CBC decryption needs only each block's ciphertext and the
    /// one before it, so long tables (big archives list tens of thousands of entries) are decrypted in parallel runs.
    /// </summary>
    internal void DecryptCbc(byte[] data)
    {
        int runs = (data.Length / 16 * 16 + ParallelRunLength - 1) / ParallelRunLength;
        if (runs < 4)
        {
            DecryptCbc(data.AsSpan(), Iv);
            return;
        }
        // Each run chains from the ciphertext of the block before it, kept before any run decrypts in place.
        var chains = new byte[runs * 16];
        Iv.CopyTo(chains);
        for (int run = 1; run < runs; run++)
            data.AsSpan(run * ParallelRunLength - 16, 16).CopyTo(chains.AsSpan(run * 16));
        int whole = data.Length / 16 * 16;
        Parallel.For(0, runs, run =>
        {
            int start = run * ParallelRunLength;
            DecryptCbc(data.AsSpan(start, Math.Min(ParallelRunLength, whole - start)), chains.AsSpan(run * 16, 16));
        });
    }

    void DecryptCbc(Span<byte> data, ReadOnlySpan<byte> iv)
    {
        Span<byte> previous = stackalloc byte[16];
        Span<byte> cipher = stackalloc byte[16];
        iv.CopyTo(previous);
        for (int pos = 0; pos <= data.Length - 16; pos += 16)
        {
            var block = data.Slice(pos, 16);
            block.CopyTo(cipher);
            DecryptBlock(cipher, block);
            for (int i = 0; i < 16; i++)
                block[i] ^= previous[i];
            cipher.CopyTo(previous);
        }
    }
}
