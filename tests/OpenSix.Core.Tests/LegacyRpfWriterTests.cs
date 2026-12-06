using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using OpenSix.Core.Archives.Legacy;

namespace OpenSix.Core.Tests;

public class LegacyRpfWriterTests
{
    static readonly byte[] Key = Enumerable.Range(1, 32).Select(value => (byte)value).ToArray();
    static readonly byte[] Plain = "A test payload crossing a complete AES block."u8.ToArray();
    static readonly byte[] Resource = [0x52, 0x53, 0x43, 0x05, 8, 0, 0, 0, 1, 0, 0, 0xC0, 0x78, 0x9C, 2, 4, 6, 8];

    [Theory]
    [InlineData(LegacyArchiveFormat.Rpf2, false, false)]
    [InlineData(LegacyArchiveFormat.Rpf2, true, true)]
    [InlineData(LegacyArchiveFormat.Rpf3, false, false)]
    [InlineData(LegacyArchiveFormat.Rpf3, true, true)]
    [InlineData(LegacyArchiveFormat.Rpf4, false, false)]
    [InlineData(LegacyArchiveFormat.Rpf4, true, false)]
    public void ReopensRebuiltArchiveWithStoredDataAndNativeTree(LegacyArchiveFormat format, bool encryptedTable, bool encryptedFiles)
    {
        byte[] key = Key;
        bool hashed = format == LegacyArchiveFormat.Rpf3;
        var header = BuildHeader(format, encryptedTable, encryptedFiles);
        uint resourceFlags = ReadWord(Resource, 8);
        var rpf3Root = new byte[16];
        const uint originalRootHash = 0x130CA5E1;
        const uint originalRootOpaque = 0x42CD1234;
        WriteWord(rpf3Root, 0, originalRootHash);
        WriteWord(rpf3Root, 4, originalRootOpaque);
        WriteWord(rpf3Root, 8, 0x80000000);
        WriteWord(rpf3Root, 12, 0x27000000);
        using var nested = new MemoryStream();
        LegacyRpfWriter.Write(nested, format, [FileEntry("readme.txt", Plain)], [], encryptedTable ? key : null);
        byte[] nestedBytes = nested.ToArray();
        byte[] repetitive = new byte[4096];
        for (int i = 0; i < repetitive.Length; i++)
            repetitive[i] = (byte)(i % 5);

        LegacyArchiveWriteEntry[] entries =
        [
            FileEntry("data/deep/resource.wtd", Resource, encrypted: encryptedFiles) with
            {
                IsResource = true,
                ResourceVersion = 8,
                ResourceFlags = resourceFlags,
            },
            FileEntry("data/readme.txt", repetitive, compressed: true, encrypted: encryptedFiles),
            FileEntry("data/empty.bin", [], encrypted: encryptedFiles),
            FileEntry("data/deep/readme.txt", Plain, encrypted: encryptedFiles),
            FileEntry("archive.rpf", nestedBytes, encrypted: encryptedFiles),
            FileEntry("unknown.dat", Plain, encrypted: encryptedFiles) with { Hash = 0xDEADBEEF },
            new("data/deep") { IsDirectory = true },
            new("data") { IsDirectory = true },
        ];
        using var output = new MemoryStream();
        output.Write(new byte[0x20000]);
        output.Position = 9;
        LegacyRpfWriter.Write(output, format, entries, header, key, hashed ? rpf3Root : []);
        Assert.Equal(output.Length, output.Position);
        Assert.True(output.Length < 0x20000);
        byte[] built = output.ToArray();
        Assert.Equal(ReadWord(header, 16), ReadWord(built, 16));
        if (hashed)
        {
            int tableSize = checked((int)ReadWord(built, 4));
            var table = built.AsSpan(0x800, tableSize).ToArray();
            if (encryptedTable)
                Transform(table, encrypt: false);
            Assert.Equal(originalRootHash, ReadWord(table, 0));
            Assert.Equal(originalRootOpaque, ReadWord(table, 4));
            Assert.Equal(0x80000001u, ReadWord(table, 8));
            Assert.Equal(0x27000003u, ReadWord(table, 12));
            Assert.True(ReadWord(table, 16) < ReadWord(table, 32));
            Assert.True(ReadWord(table, 32) < ReadWord(table, 48));
        }

        var names = new[] { "data", "deep", "resource.wtd", "readme.txt", "empty.bin", "archive.rpf" }
            .ToDictionary(LegacyRpfWriter.GetRpf3Hash);
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, built);
            using var archive = LegacyArchive.Open(path, key, names);
            Assert.Equal(format, archive.Format);
            Assert.Equal(encryptedTable, archive.IsEncrypted);
            Assert.Equal(entries.Length, archive.Entries.Count);
            Assert.True(Find("data/deep").IsDirectory);
            var compressed = Find("data/readme.txt");
            Assert.True(compressed.IsCompressed);
            Assert.Equal(encryptedFiles, compressed.IsEncrypted);
            Assert.Equal(repetitive, archive.Extract(compressed));
            Assert.Empty(archive.Extract(Find("data/empty.bin")));
            var resource = Find("data/deep/resource.wtd");
            Assert.True(resource.IsResource);
            Assert.Equal(8u, resource.ResourceVersion);
            Assert.Equal(resourceFlags, resource.ResourceFlags);
            Assert.Equal(0L, resource.Offset % 0x800);
            Assert.Equal(Resource, archive.Extract(resource));
            Assert.Equal(Plain, archive.Extract(Find("data/deep/readme.txt")));
            Assert.Equal(Plain, archive.Extract(Find(hashed ? "0xDEADBEEF" : "unknown.dat")));
            using var nestedArchive = archive.OpenNested(Find("archive.rpf"));
            Assert.Equal(encryptedTable, nestedArchive.IsEncrypted);
            var nestedFile = Assert.Single(nestedArchive.Entries);
            Assert.Equal("readme.txt", nestedFile.Path);
            Assert.Equal(Plain, nestedArchive.Extract(nestedFile));

            LegacyArchiveEntry Find(string entryPath) => Assert.Single(archive.Entries, entry => entry.Path == entryPath);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(LegacyArchiveFormat.Rpf2, 0xFFFFFFFFu)]
    [InlineData(LegacyArchiveFormat.Rpf3, 0xFFFFFFFFu)]
    [InlineData(LegacyArchiveFormat.Rpf4, 0xFFFFFFFCu)]
    public void NewArchiveUsesNativeTableTagWhenKeyIsAvailable(LegacyArchiveFormat format, uint tag)
    {
        string path = Path.GetTempFileName();
        try
        {
            using (var output = File.Create(path))
                LegacyRpfWriter.Write(output, format, [FileEntry("0xF1234567", Plain)], [], Key);
            Assert.Equal(tag, ReadWord(File.ReadAllBytes(path), 16));
            Assert.Throws<InvalidOperationException>(() => LegacyArchive.Open(path));
            using var archive = LegacyArchive.Open(path, Key);
            var entry = Assert.Single(archive.Entries);
            Assert.Equal("0xF1234567", entry.Path);
            Assert.False(entry.IsEncrypted);
            Assert.Equal(Plain, archive.Extract(entry));
        }
        finally
        {
            File.Delete(path);
        }
    }

    static LegacyArchiveWriteEntry FileEntry(string path, byte[] input, bool compressed = false, bool encrypted = false)
    {
        byte[] stored = input.ToArray();
        if (compressed)
        {
            using var buffer = new MemoryStream();
            using (var deflate = new DeflateStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
                deflate.Write(input);
            stored = buffer.ToArray();
        }
        if (encrypted)
            Transform(stored, encrypt: true);
        return new(path)
        {
            IsCompressed = compressed,
            IsEncrypted = encrypted,
            Size = input.Length,
            StoredSize = stored.Length,
            WritePayload = output => output.Write(stored),
        };
    }

    static byte[] BuildHeader(LegacyArchiveFormat format, bool encryptedTable, bool encryptedFiles)
    {
        bool rpf4 = format == LegacyArchiveFormat.Rpf4;
        var header = new byte[rpf4 ? 20 : 24];
        WriteWord(header, 0, format switch
        {
            LegacyArchiveFormat.Rpf2 => LegacyArchive.Rpf2Magic,
            LegacyArchiveFormat.Rpf3 => LegacyArchive.Rpf3Magic,
            _ => LegacyArchive.Rpf4Magic,
        });
        if (encryptedTable)
            WriteWord(header, 16, rpf4 ? 0xFFFFFFFCu : uint.MaxValue);
        if (encryptedFiles)
            WriteWord(header, 20, uint.MaxValue);
        return header;
    }

    static void Transform(byte[] bytes, bool encrypt)
    {
        using var aes = Aes.Create();
        aes.Key = Key;
        Span<byte> blocks = bytes.AsSpan(0, bytes.Length & ~15);
        for (int pass = 0; pass < 16; pass++)
        {
            if (encrypt)
                aes.EncryptEcb(blocks, blocks, PaddingMode.None);
            else
                aes.DecryptEcb(blocks, blocks, PaddingMode.None);
        }
    }

    static uint ReadWord(byte[] bytes, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset));
    static void WriteWord(byte[] bytes, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), value);
}
