using System.Security.Cryptography;
using OpenSix.Core.Crypto;

namespace OpenSix.Core.Archives.Rpf8;

public static class Rpf8KeyImport
{
    // These profiles describe file locations in two inputs verified byte-for-byte before use.
    static readonly byte[] openIvHash = Convert.FromHexString("51BAD3DEA5D533CF53779F852B106DACC356991E5FFD0878C3C7ABE9CD6BD9D8");
    static readonly byte[] gameHash = Convert.FromHexString("B56C9548F670654A9B73BF25DEF3CD73AF12E269F6E47DBA28A34079ADAF465E");
    static readonly (int Lookup, int Masks)[] rounds =
    [
        (0x3710350, 0x37083D0), (0x3718350, 0x3708C50), (0x3730350, 0x37094D0),
        (0x3738350, 0x3709D50), (0x3740350, 0x370A5D0), (0x3748350, 0x370AE50),
        (0x3750350, 0x370B6D0), (0x3730350, 0x370BF50), (0x3750350, 0x370C7D0),
        (0x3730350, 0x370BF50), (0x3748350, 0x370D050), (0x3740350, 0x370D8D0),
        (0x3738350, 0x370E150), (0x3750350, 0x370E9D0), (0x3730350, 0x370BF50),
        (0x3720350, 0x370F250), (0x3728350, 0x370FAD0),
    ];

    /// <summary>Imports local archives keys using OpenIV build 1502 and an RDR2 1.0.1491.50 Steam executable.</summary>
    public static Rpf8Keys ImportOpenIv(string openIvExe, string rdr2Exe)
    {
        byte[] reference = LoadVerifiedOpenIv(openIvExe);
        byte[] game = ReadVerified(rdr2Exe, gameHash, "the supported Steam build of RDR2 (1.0.1491.50)");

        var context = new byte[Rpf8Keys.ContextSize];
        int writeAt = 0;
        Copy(0x3758350, 32768);
        foreach (var (lookup, masks) in rounds)
        {
            Copy(lookup, 32768);
            for (int i = 0; i < 16; i++)
            {
                int offset = masks + (i / 2) * 0x110 + (i % 2) * 0x90;
                Copy(offset, 128);
                Copy(i % 2 == 0 ? offset + 128 : offset - 8, 4);
                writeAt += 4; // Alignment padding in the assembled cipher context.
            }
        }
        Copy(0x3760350, 1024);
        Copy(0x3760760, 4096);
        Copy(0x3760750, 16);

        const int keyCount = 165;
        Span<byte> wrapped = reference.AsSpan(0x1AFE4E8, keyCount * Rpf8Keys.KeySize);
        byte[] wrappingKey = game.AsSpan(0x3C74978, 32).ToArray();
        GtaAes.Decrypt(wrapped, wrappingKey);
        CryptographicOperations.ZeroMemory(wrappingKey);
        var keys = new Dictionary<ushort, byte[]>(keyCount);
        for (int i = 0; i < keyCount; i++)
        {
            ushort tag = i < 163 ? (ushort)i : (ushort)(0xC5 + i - 163);
            keys.Add(tag, wrapped.Slice(i * Rpf8Keys.KeySize, Rpf8Keys.KeySize).ToArray());
        }
        CryptographicOperations.ZeroMemory(wrapped);
        return new Rpf8Keys(context, game.AsSpan(0x3C74940, 16), keys);

        void Copy(int offset, int length)
        {
            game.AsSpan(offset, length).CopyTo(context.AsSpan(writeAt));
            writeAt += length;
        }
    }

    internal static byte[] LoadVerifiedOpenIv(string path) => ReadVerified(path, openIvHash, "OpenIV 4.1 build 1502");

    static byte[] ReadVerified(string path, byte[] expectedHash, string version)
    {
        using var input = File.OpenRead(path);
        if (input.Length > 160 * 1024 * 1024)
            throw new InvalidDataException($"The selected file does not match {version}.");
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        if (!SHA256.HashData(bytes).AsSpan().SequenceEqual(expectedHash))
            throw new InvalidDataException($"The selected file does not match {version}.");
        return bytes;
    }
}
