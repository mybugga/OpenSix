using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using OpenSix.Core.Archives.Rpf8;

namespace OpenSix.Core.Archives;

/// <summary>The local string lists used by OpenIV build 1502.</summary>
internal static class OpenIvArchiveNameList
{
    const int SeedFileOffset = 0x39E59C;
    const int SeedLength = 32;
    const int EncryptedSizeLimit = 16 * 1024 * 1024;
    internal const int DecodedSizeLimit = 32 * 1024 * 1024;

    public static T Import<T>(string openIvExe, string gameId, string outputPath, Func<Stream, T> parse,
        string listName = "ArchiveItems")
    {
        byte[] executable = Rpf8KeyImport.LoadVerifiedOpenIv(openIvExe);
        string directory = Path.GetDirectoryName(Path.GetFullPath(openIvExe))!;
        string source = Path.Combine(directory, "Games", gameId, "strings", listName + ".dat");
        using var stream = File.OpenRead(source);
        if (stream.Length is < 8 or > EncryptedSizeLimit)
            throw new InvalidDataException("The OpenIV archive name dictionary has an invalid size.");
        var encoded = new byte[(int)stream.Length];
        stream.ReadExactly(encoded);

        // OpenIV applies ten passes to the complete blocks. The short zlib tail is left unchanged.
        using (var aes = Aes.Create())
        {
            byte[] key = executable.AsSpan(SeedFileOffset, SeedLength).ToArray();
            try
            {
                byte[] listId = Encoding.ASCII.GetBytes(listName);
                for (int i = 0; i < listId.Length; i++)
                    key[i] ^= listId[i];
                aes.Key = key;
                Span<byte> blocks = encoded.AsSpan(0, encoded.Length & ~15);
                for (int pass = 0; pass < 10 && !blocks.IsEmpty; pass++)
                    aes.DecryptEcb(blocks, blocks, PaddingMode.None);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
            }
        }

        using var decoded = new MemoryStream();
        using (var inflated = new ZLibStream(new MemoryStream(encoded, writable: false), CompressionMode.Decompress))
        {
            byte[] buffer = new byte[81920];
            int count;
            while ((count = inflated.Read(buffer)) > 0)
            {
                if (decoded.Length > DecodedSizeLimit - count)
                    throw new InvalidDataException("The OpenIV archive name dictionary exceeds its size limit.");
                decoded.Write(buffer, 0, count);
            }
        }

        decoded.Position = 0;
        T names = parse(decoded);
        string target = Path.GetFullPath(outputPath);
        string targetDirectory = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(targetDirectory);
        string temporary = Path.Combine(targetDirectory, $".archive-names-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                decoded.WriteTo(output);
            File.Move(temporary, target, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
        return names;
    }

    public static T Load<T>(string path, Func<Stream, T> parse)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > DecodedSizeLimit)
            throw new InvalidDataException("The local archive name dictionary exceeds its size limit.");
        return parse(stream);
    }
}
