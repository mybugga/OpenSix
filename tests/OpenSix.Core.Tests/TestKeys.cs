using OpenSix.Core.Crypto;

namespace OpenSix.Core.Tests;

/// <summary>Made-up keys with the shapes and structure of GTA V's, so encryption can be tested without Rockstar's data.</summary>
static class TestKeys
{
    static readonly Lazy<GtaVKeys> Shared = new(() =>
    {
        var random = new Random(4321);
        var aes = new byte[GtaVKeys.AesKeyLength];
        random.NextBytes(aes);
        var ng = new byte[GtaVKeys.NgKeyCount * GtaVKeys.NgKeyLength];
        random.NextBytes(ng);
        return GtaVKeys.CreateUnverified(aes, ng, SyntheticTables(random));
    });

    public static GtaVKeys Synthetic => Shared.Value;

    /// <summary>
    /// NG tables with the structure of the game's: each output word XORs four lookups, table j being a random byte
    /// permutation followed by 8 columns of a random invertible 32x32 matrix, plus a random constant.
    /// </summary>
    public static uint[] SyntheticTables(Random random)
    {
        var tables = new uint[GtaVKeys.NgRounds * 16 * 256];
        for (int round = 0; round < GtaVKeys.NgRounds; round++)
        {
            int[] layout = round <= 1 || round == GtaVKeys.NgRounds - 1
                ? [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15]
                : [0, 7, 10, 13, 1, 4, 11, 14, 2, 5, 8, 15, 3, 6, 9, 12];
            for (int w = 0; w < 4; w++)
            {
                var columns = RandomInvertibleColumns(random);
                for (int j = 0; j < 4; j++)
                {
                    int b = layout[w * 4 + j];
                    var permutation = Enumerable.Range(0, 256).OrderBy(_ => random.Next()).ToArray();
                    uint constant = (uint)random.NextInt64(0, 1L << 32);
                    for (int x = 0; x < 256; x++)
                    {
                        uint value = constant;
                        for (int bit = 0; bit < 8; bit++)
                            if ((permutation[x] >> bit & 1) != 0)
                                value ^= columns[j * 8 + bit];
                        tables[round * 4096 + b * 256 + x] = value;
                    }
                }
            }
        }
        return tables;
    }

    static uint[] RandomInvertibleColumns(Random random)
    {
        while (true)
        {
            var columns = Enumerable.Range(0, 32).Select(_ => (uint)random.NextInt64(0, 1L << 32)).ToArray();
            var reduced = new uint[32];
            int rank = 0;
            foreach (var c in columns)
            {
                uint v = c;
                for (int bit = 31; bit >= 0 && v != 0; bit--)
                {
                    if ((v >> bit & 1) == 0)
                        continue;
                    if (reduced[bit] == 0)
                    {
                        reduced[bit] = v;
                        rank++;
                        break;
                    }
                    v ^= reduced[bit];
                }
            }
            if (rank == 32)
                return columns;
        }
    }
}
