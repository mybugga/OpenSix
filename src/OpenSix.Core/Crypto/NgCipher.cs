using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace OpenSix.Core.Crypto;

/// <summary>
/// GTA V "NG" table cipher. 17 rounds over 16-byte blocks; trailing bytes are left untouched.
/// </summary>
/// <remarks>
/// A decryption round computes each output word as the round key XOR four table lookups, one per input byte.
/// Every table's values lie in an 8-dimensional affine subspace of GF(2)^32, and the four subspaces of an output
/// word are independent. A round is therefore inverted by splitting the word (minus the key and the tables'
/// constants) into its four subspace components with a precomputed basis change, then looking each component up
/// in its table. Encryption runs these inverse rounds from last to first. Nothing beyond the decryption tables is
/// needed.
/// </remarks>
public static class NgCipher
{
    // Input byte feeding each output word, per round layout. Byte i always goes through table i.
    static readonly int[] Straight = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15];
    static readonly int[] Shifted = [0, 7, 10, 13, 1, 4, 11, 14, 2, 5, 8, 15, 3, 6, 9, 12];

    static int[] Layout(int round) => round <= 1 || round == GtaVKeys.NgRounds - 1 ? Straight : Shifted;

    public static void Decrypt(Span<byte> data, ReadOnlySpan<byte> key, uint[] tables)
    {
        Span<uint> roundKeys = stackalloc uint[GtaVKeys.NgRounds * 4];
        ReadRoundKeys(key, roundKeys);
        int length = data.Length & ~15;
        for (int offset = 0; offset < length; offset += 16)
        {
            var block = data.Slice(offset, 16);
            for (int round = 0; round < GtaVKeys.NgRounds; round++)
                DecryptRound(block, roundKeys.Slice(round * 4, 4), tables, round * 16 * 256, Layout(round));
        }
    }

    /// <summary>Encrypts so that <see cref="Decrypt"/> with the same key and tables gives the data back.</summary>
    public static void Encrypt(Span<byte> data, ReadOnlySpan<byte> key, uint[] tables)
    {
        Span<uint> roundKeys = stackalloc uint[GtaVKeys.NgRounds * 4];
        ReadRoundKeys(key, roundKeys);
        var inverse = InverseTables.Get(tables);
        Span<byte> input = stackalloc byte[16];
        int length = data.Length & ~15;
        for (int offset = 0; offset < length; offset += 16)
        {
            var block = data.Slice(offset, 16);
            for (int round = GtaVKeys.NgRounds - 1; round >= 0; round--)
            {
                var layout = Layout(round);
                for (int w = 0; w < 4; w++)
                {
                    var word = inverse.Words[round * 4 + w];
                    uint u = BinaryPrimitives.ReadUInt32LittleEndian(block.Slice(w * 4, 4)) ^ roundKeys[round * 4 + w] ^ word.Constant;
                    uint coordinates = word.Split[u & 0xFF] ^ word.Split[256 + ((u >> 8) & 0xFF)]
                                       ^ word.Split[512 + ((u >> 16) & 0xFF)] ^ word.Split[768 + (u >> 24)];
                    for (int j = 0; j < 4; j++)
                        input[layout[w * 4 + j]] = word.Bytes[j * 256 + (int)((coordinates >> (8 * j)) & 0xFF)];
                }
                input.CopyTo(block);
            }
        }
    }

    static void ReadRoundKeys(ReadOnlySpan<byte> key, Span<uint> roundKeys)
    {
        if (key.Length != GtaVKeys.NgKeyLength)
            throw new ArgumentException("NG key must be 272 bytes.", nameof(key));
        for (int i = 0; i < roundKeys.Length; i++)
            roundKeys[i] = BinaryPrimitives.ReadUInt32LittleEndian(key.Slice(i * 4, 4));
    }

    static void DecryptRound(Span<byte> block, ReadOnlySpan<uint> roundKey, uint[] tables, int roundBase, int[] layout)
    {
        Span<uint> words = stackalloc uint[4];
        for (int w = 0; w < 4; w++)
        {
            uint x = roundKey[w];
            for (int j = 0; j < 4; j++)
            {
                int b = layout[w * 4 + j];
                x ^= tables[roundBase + b * 256 + block[b]];
            }
            words[w] = x;
        }
        for (int w = 0; w < 4; w++)
            BinaryPrimitives.WriteUInt32LittleEndian(block.Slice(w * 4, 4), words[w]);
    }

    /// <summary>Per round and output word: the tables' combined constant, the basis change and the byte lookups.</summary>
    sealed class InverseTables
    {
        static readonly ConditionalWeakTable<uint[], InverseTables> Cache = new();

        public readonly record struct Word(uint Constant, uint[] Split, byte[] Bytes);

        public Word[] Words { get; } = new Word[GtaVKeys.NgRounds * 4];

        public static InverseTables Get(uint[] tables) => Cache.GetValue(tables, t => new InverseTables(t));

        InverseTables(uint[] tables)
        {
            for (int round = 0; round < GtaVKeys.NgRounds; round++)
            {
                var layout = Layout(round);
                for (int w = 0; w < 4; w++)
                    Words[round * 4 + w] = BuildWord(tables, round * 16 * 256, layout.AsSpan(w * 4, 4));
            }
        }

        static Word BuildWord(uint[] tables, int roundBase, ReadOnlySpan<int> inputBytes)
        {
            // Basis: 8 vectors from each table's subspace {T[x] ^ T[0]}, in table order.
            var basis = new uint[32];
            uint constant = 0;
            for (int j = 0; j < 4; j++)
            {
                int table = roundBase + inputBytes[j] * 256;
                constant ^= tables[table];
                var picked = PickBasis(tables.AsSpan(table, 256));
                picked.CopyTo(basis, j * 8);
            }

            // Columns of the inverse basis matrix: coordinates of each unit vector.
            var inverse = Invert(basis);
            var split = new uint[4 * 256];
            for (int position = 0; position < 4; position++)
                for (int value = 0; value < 256; value++)
                {
                    uint c = 0;
                    for (int bit = 0; bit < 8; bit++)
                        if ((value >> bit & 1) != 0)
                            c ^= inverse[position * 8 + bit];
                    split[position * 256 + value] = c;
                }

            // Coordinates of one subspace -> the table value -> the input byte that produced it.
            var bytes = new byte[4 * 256];
            for (int j = 0; j < 4; j++)
            {
                int table = roundBase + inputBytes[j] * 256;
                var reverse = new Dictionary<uint, byte>(256);
                for (int x = 0; x < 256; x++)
                    reverse[tables[table + x]] = (byte)x;
                for (int c = 0; c < 256; c++)
                {
                    uint value = tables[table];
                    for (int bit = 0; bit < 8; bit++)
                        if ((c >> bit & 1) != 0)
                            value ^= basis[j * 8 + bit];
                    bytes[j * 256 + c] = reverse.TryGetValue(value, out byte x)
                        ? x
                        : throw new InvalidDataException("The NG tables don't have the structure encryption relies on.");
                }
            }
            return new Word(constant, split, bytes);
        }

        /// <summary>Eight independent vectors among {T[x] ^ T[0]}.</summary>
        static uint[] PickBasis(ReadOnlySpan<uint> table)
        {
            var picked = new List<uint>(8);
            var reduced = new uint[32]; // reduced[bit] has its highest set bit at 'bit'
            for (int x = 1; x < 256 && picked.Count < 8; x++)
            {
                uint v = table[x] ^ table[0];
                uint r = v;
                for (int bit = 31; bit >= 0 && r != 0; bit--)
                {
                    if ((r >> bit & 1) == 0)
                        continue;
                    if (reduced[bit] == 0)
                    {
                        reduced[bit] = r;
                        picked.Add(v);
                        r = 0;
                        break;
                    }
                    r ^= reduced[bit];
                }
            }
            if (picked.Count != 8)
                throw new InvalidDataException("The NG tables don't have the structure encryption relies on.");
            return [.. picked];
        }

        /// <summary>
        /// Inverts the 32x32 GF(2) matrix whose column k is basis[k]. Returns, for each unit vector e_i, the
        /// coordinates (bit k = coefficient of basis[k]) that express it.
        /// </summary>
        static uint[] Invert(uint[] basis)
        {
            // Row i of the augmented matrix: bit k (low half) = bit i of basis[k]; high half starts as the identity.
            var rows = new ulong[32];
            for (int i = 0; i < 32; i++)
            {
                ulong row = 0;
                for (int k = 0; k < 32; k++)
                    if ((basis[k] >> i & 1) != 0)
                        row |= 1UL << k;
                rows[i] = row | (1UL << (32 + i));
            }
            for (int col = 0; col < 32; col++)
            {
                int pivot = col;
                while (pivot < 32 && (rows[pivot] >> col & 1) == 0)
                    pivot++;
                if (pivot == 32)
                    throw new InvalidDataException("The NG tables don't have the structure encryption relies on.");
                (rows[col], rows[pivot]) = (rows[pivot], rows[col]);
                for (int i = 0; i < 32; i++)
                    if (i != col && (rows[i] >> col & 1) != 0)
                        rows[i] ^= rows[col];
            }
            // Now row k's high half is row k of the inverse: coefficient k as a function of the vector's bits.
            var result = new uint[32];
            for (int i = 0; i < 32; i++)
            {
                uint coordinates = 0;
                for (int k = 0; k < 32; k++)
                    if ((rows[k] >> (32 + i) & 1) != 0)
                        coordinates |= 1u << k;
                result[i] = coordinates;
            }
            return result;
        }
    }
}
