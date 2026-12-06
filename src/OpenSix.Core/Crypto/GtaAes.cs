using System.Security.Cryptography;

namespace OpenSix.Core.Crypto;

/// <summary>AES-256-ECB over whole 16-byte blocks; trailing bytes are left untouched.</summary>
public static class GtaAes
{
    public static void Decrypt(Span<byte> data, byte[] key)
    {
        int length = data.Length & ~15;
        if (length == 0)
            return;
        using var aes = Aes.Create();
        aes.Key = key;
        aes.DecryptEcb(data[..length], data[..length], PaddingMode.None);
    }

    public static void Encrypt(Span<byte> data, byte[] key)
    {
        int length = data.Length & ~15;
        if (length == 0)
            return;
        using var aes = Aes.Create();
        aes.Key = key;
        aes.EncryptEcb(data[..length], data[..length], PaddingMode.None);
    }
}
