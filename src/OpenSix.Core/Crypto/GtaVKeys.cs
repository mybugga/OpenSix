using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Crypto;

/// <summary>
/// GTA V key material. Nothing is shipped with OpenSix: the AES key is found in the user's own game executable
/// and the NG material is imported from a file the user provides. Everything is checked against SHA-256
/// fingerprints, which do not reveal the keys.
/// </summary>
public sealed class GtaVKeys
{
    public const int AesKeyLength = 32;
    public const int NgKeyCount = 101;
    public const int NgKeyLength = 272;
    public const int NgRounds = 17;
    public const int NgTablesLength = NgRounds * 16 * 256 * sizeof(uint);
    public const int AwcKeyLength = 16;

    public const string AesKeyFile = "gtav_aes_key.dat";
    public const string NgKeysFile = "gtav_ng_key.dat";
    public const string NgTablesFile = "gtav_ng_decrypt_tables.dat";
    public const string AwcKeyFile = "gtav_awc_key.dat";

    // Same values for GTA V Legacy and Enhanced.
    static readonly byte[] AesSha256 = Convert.FromHexString("1BC7625FC374717D47FA98C801562180873294A9D9DE9EEDB18876A208AFE077");
    static readonly byte[] NgKeysSha256 = Convert.FromHexString("3C956B6220627E4350FC9A4F6DA1C0269A7AAC180093992296C892DE5057DCF2");
    static readonly byte[] NgTablesSha256 = Convert.FromHexString("D6FBEF9059284A68F617824EA188C74EAE11B89F43C68580290F99CE75BB5FEE");
    static readonly byte[] AwcSha256 = Convert.FromHexString("49B93268ED4C9ECC717922B66F5D7140B012AFB9DE4FED99DEFD50563C490951");

    public byte[] AesKey { get; }
    public byte[] NgKeys { get; }
    public uint[] NgDecryptTables { get; }
    public byte[]? AwcKey { get; }

    GtaVKeys(byte[] aesKey, byte[] ngKeys, byte[] ngTables, byte[]? awcKey, bool verify = true)
    {
        if (verify)
        {
            Check(aesKey, AesSha256, "AES key");
            Check(ngKeys, NgKeysSha256, "NG keys");
            Check(ngTables, NgTablesSha256, "NG decrypt tables");
            if (awcKey != null)
                Check(awcKey, AwcSha256, "AWC key");
        }
        AesKey = aesKey;
        NgKeys = ngKeys;
        NgDecryptTables = MemoryMarshal.Cast<byte, uint>(ngTables).ToArray();
        AwcKey = awcKey;
    }

    /// <summary>Keys that are not GTA V's (for tests): same shapes, no fingerprint check.</summary>
    internal static GtaVKeys CreateUnverified(byte[] aesKey, byte[] ngKeys, uint[] ngTables) =>
        new(aesKey, ngKeys, MemoryMarshal.AsBytes(ngTables.AsSpan()).ToArray(), null, verify: false);

    static void Check(byte[] data, byte[] expected, string what)
    {
        if (!SHA256.HashData(data).AsSpan().SequenceEqual(expected))
            throw new InvalidDataException($"The {what} does not match GTA V's.");
    }

    public static string DefaultDirectory =>
        Path.Combine(AppDataFolder.Path, "Keys");

    /// <summary>Selects the NG key for an archive or file from its name and length.</summary>
    public ReadOnlySpan<byte> GetNgKey(string name, uint length) => GetNgKeyByIndex(GetNgKeyIndex(name, length));

    /// <summary>The index of the NG key for a name and length (0..100).</summary>
    public static int GetNgKeyIndex(string name, uint length) =>
        (int)((GtaHash.Joaat(name) + length + (NgKeyCount - 40)) % NgKeyCount);

    public ReadOnlySpan<byte> GetNgKeyByIndex(int index) => NgKeys.AsSpan(index * NgKeyLength, NgKeyLength);

    public static GtaVKeys LoadFromDirectory(string directory)
    {
        byte[] Read(string file) => File.ReadAllBytes(Path.Combine(directory, file));
        var awcPath = Path.Combine(directory, AwcKeyFile);
        return new GtaVKeys(Read(AesKeyFile), Read(NgKeysFile), Read(NgTablesFile),
            File.Exists(awcPath) ? File.ReadAllBytes(awcPath) : null);
    }

    public static bool TryLoadFromDirectory(string directory, out GtaVKeys? keys)
    {
        keys = null;
        try
        {
            keys = LoadFromDirectory(directory);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return false;
        }
    }

    public void SaveToDirectory(string directory)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, AesKeyFile), AesKey);
        File.WriteAllBytes(Path.Combine(directory, NgKeysFile), NgKeys);
        File.WriteAllBytes(Path.Combine(directory, NgTablesFile), MemoryMarshal.AsBytes(NgDecryptTables.AsSpan()).ToArray());
        if (AwcKey != null)
            File.WriteAllBytes(Path.Combine(directory, AwcKeyFile), AwcKey);
    }

    /// <summary>Scans GTA5.exe or GTA5_Enhanced.exe for the AES key (stored in plain, 8-byte aligned).</summary>
    public static byte[]? FindAesKey(string executablePath)
    {
        var exe = File.ReadAllBytes(executablePath);
        var found = new byte[AesKeyLength];
        int result = -1;
        Parallel.For(0, (exe.Length - AesKeyLength) / 8 + 1, (i, state) =>
        {
            int pos = i * 8;
            Span<byte> hash = stackalloc byte[32];
            SHA256.HashData(exe.AsSpan(pos, AesKeyLength), hash);
            if (hash.SequenceEqual(AesSha256) && Interlocked.CompareExchange(ref result, pos, -1) == -1)
                state.Stop();
        });
        if (result < 0)
            return null;
        exe.AsSpan(result, AesKeyLength).CopyTo(found);
        return found;
    }

    /// <summary>
    /// Imports NG material from a CodeWalker <c>magic.dat</c>: raw DEFLATE of
    /// [NG keys, NG decrypt tables, hash LUT, AWC key], AES-encrypted with the GTA V AES key, plus four streams of
    /// bytes from <c>System.Random</c> seeded with the AES key's one-at-a-time hash.
    /// </summary>
    public static GtaVKeys ImportCodeWalkerMagic(byte[] magic, byte[] aesKey)
    {
        Check(aesKey, AesSha256, "AES key");
        uint seed = 0;
        foreach (byte b in aesKey)
        {
            seed += b;
            seed += seed << 10;
            seed ^= seed >> 6;
        }
        seed += seed << 3;
        seed ^= seed >> 11;
        seed += seed << 15;

        var random = new Random((int)seed);
        var noise = new byte[4][];
        for (int i = 0; i < noise.Length; i++)
        {
            noise[i] = new byte[magic.Length];
            random.NextBytes(noise[i]);
        }
        var data = new byte[magic.Length];
        for (int i = 0; i < data.Length; i++)
            data[i] = (byte)(magic[i] - noise[0][i] - noise[1][i] - noise[2][i] - noise[3][i]);
        GtaAes.Decrypt(data, aesKey);

        using var inflated = new MemoryStream();
        using (var deflate = new DeflateStream(new MemoryStream(data), CompressionMode.Decompress))
            deflate.CopyTo(inflated);
        var payload = inflated.ToArray();

        int ngKeysLength = NgKeyCount * NgKeyLength;
        const int lutLength = 256;
        if (payload.Length < ngKeysLength + NgTablesLength + lutLength + AwcKeyLength)
            throw new InvalidDataException("magic.dat is too short.");
        return new GtaVKeys(
            aesKey,
            payload.AsSpan(0, ngKeysLength).ToArray(),
            payload.AsSpan(ngKeysLength, NgTablesLength).ToArray(),
            payload.AsSpan(ngKeysLength + NgTablesLength + lutLength, AwcKeyLength).ToArray());
    }
}
