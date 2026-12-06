using System.Security.Cryptography;

namespace OpenSix.Core.Archives.Legacy;

/// <summary>Locates and validates the AES key in a user-supplied installation or local key file.</summary>
public static class LegacyArchiveKeys
{
    const int KeySize = 32;
    const int Alignment = 16;
    // Fingerprints from OpenIV 4.1 build 1502's GTA IV and MP3 PC configuration. No key bytes are included.
    static readonly byte[] gtaIvFingerprint = Convert.FromHexString("41C72CE6F112A278B89F42CD34FB9DE38074DE03CDA89D367CEF381D087A27EC");
    static readonly byte[] maxPayneFingerprint = Convert.FromHexString("AAF77BD5450D470F8AD2E45212A1E237D735E375AF95A9EF7FD780D13419C2E8");

    public static byte[]? FindGtaIv(string executablePath, CancellationToken cancellationToken = default) =>
        Find(executablePath, gtaIvFingerprint, cancellationToken);

    public static byte[]? FindMaxPayne3(string executablePath, CancellationToken cancellationToken = default) =>
        Find(executablePath, maxPayneFingerprint, cancellationToken);

    public static byte[] LoadGtaIv(string keyPath) => Load(keyPath, gtaIvFingerprint, "GTA IV or Episodes from Liberty City");

    public static byte[] LoadMaxPayne3(string keyPath) => Load(keyPath, maxPayneFingerprint, "Max Payne 3");

    static byte[] Load(string keyPath, byte[] fingerprint, string game)
    {
        using var stream = File.OpenRead(keyPath);
        if (stream.Length != KeySize)
            throw new InvalidDataException($"The {game} archive key must be 32 bytes.");
        var key = new byte[KeySize];
        stream.ReadExactly(key);
        if (!SHA256.HashData(key).AsSpan().SequenceEqual(fingerprint))
            throw new InvalidDataException($"The selected archive key does not match {game}.");
        return key;
    }

    static byte[]? Find(string executablePath, byte[] fingerprint, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        byte[] executable = File.ReadAllBytes(executablePath);
        if (executable.Length < KeySize)
            return null;
        int match = -1;
        int slots = (executable.Length - KeySize) / Alignment + 1;
        Parallel.For(0, slots, new ParallelOptions { CancellationToken = token }, (slot, loop) =>
        {
            int offset = slot * Alignment;
            Span<byte> hash = stackalloc byte[32];
            SHA256.HashData(executable.AsSpan(offset, KeySize), hash);
            if (hash.SequenceEqual(fingerprint) && Interlocked.CompareExchange(ref match, offset, -1) == -1)
                loop.Stop();
        });
        return match >= 0 ? executable.AsSpan(match, KeySize).ToArray() : null;
    }
}
