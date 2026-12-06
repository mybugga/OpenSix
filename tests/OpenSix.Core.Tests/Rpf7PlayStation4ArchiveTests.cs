using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using OpenSix.Core.Archives.Rpf7;

namespace OpenSix.Core.Tests;

public sealed class Rpf7PlayStation4ArchiveTests : IDisposable
{
    readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("opensix-orbis-rpf7-");
    static readonly byte[] Keys = Enumerable.Range(0, 101)
        .SelectMany(index => SHA256.HashData([(byte)index, 0x40])).ToArray();
    static readonly byte[] PackedText = Enumerable.Range(0, 4800).Select(index => (byte)(index % 31)).ToArray();
    static readonly byte[] StoredText = "Stored Orbis file with a partial AES block.\r\n"u8.ToArray();
    static readonly byte[] NestedText = "Read from a separate encrypted TOC."u8.ToArray();
    const string KeyName = "gtav_ps4_aes_keys.dat";

    [Theory]
    [InlineData("orbis.rpf")]
    [InlineData("renamed.rpf")]
    public void ReadsIndexedAesTocAndPerFileKeysThroughNestedPaths(string filename)
    {
        var source = WriteArchive(filename);
        File.WriteAllBytes(Path.Combine(folder.FullName, KeyName), Keys);
        Assert.Equal(Rpf7Platform.PlayStation4, Rpf7Archive.DetectPlatform(File.ReadAllBytes(source).AsSpan(0, 16)));
        using var archive = Rpf7Archive.OpenWithConsoleKeys(source, null, folder.FullName);
        Assert.Equal(Rpf7Platform.PlayStation4, archive.Platform);
        Assert.Equal(Rpf7Encryption.Aes, archive.Encryption);
        var packed = Assert.IsType<Rpf7BinaryFile>(archive.Find("pack.cbf"));
        Assert.True(packed.IsEncrypted);
        Assert.True(packed.IsCompressed);
        Assert.Equal(PackedText, archive.Extract(packed));
        Assert.Equal(StoredText, archive.Extract(Assert.IsType<Rpf7BinaryFile>(archive.Find("grun.dat"))));
        var resource = Assert.IsType<Rpf7ResourceFile>(archive.Find("script.ysc"));
        byte[] bytes = archive.Extract(resource);
        Assert.Equal("RSC7"u8.ToArray(), bytes[..4]);
        Assert.Equal(0x25u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4)));
        Assert.Equal(0x20000001u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8)));
        Assert.Equal(0x50000002u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(12)));
        Assert.Equal("unchanged console resource"u8.ToArray(), bytes[16..]);

        string nestedPath = Path.Combine(source, "nested.rpf", "inside.txt");
        using var nested = Rpf7Path.OpenWithConsoleKeys(nestedPath, null, folder.FullName);
        Assert.Equal(Rpf7Platform.PlayStation4, nested.Archive.Platform);
        Assert.Equal(NestedText, nested.Archive.Extract(Assert.IsType<Rpf7BinaryFile>(nested.Entry)));
    }

    [Fact]
    public void ReportsMissingMalformedAndIncorrectPlayStation4Tables()
    {
        var source = WriteArchive("orbis.rpf");
        string keyPath = Path.Combine(folder.FullName, KeyName);
        Assert.Contains(KeyName, Assert.Throws<InvalidOperationException>(() =>
            Rpf7Archive.OpenWithConsoleKeys(source, null, folder.FullName)).Message);
        File.WriteAllBytes(keyPath, new byte[32]);
        Assert.Contains("3232 bytes", Assert.Throws<InvalidDataException>(() =>
            Rpf7Archive.OpenWithConsoleKeys(source, null, folder.FullName)).Message);
        File.WriteAllBytes(keyPath, new byte[3232]);
        Assert.Contains("could not decrypt", Assert.Throws<InvalidDataException>(() =>
            Rpf7Archive.OpenWithConsoleKeys(source, null, folder.FullName)).Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ProtectsRecognizedOrbisArchivesFromThePcEditor(bool readOnly)
    {
        var source = WriteArchive("orbis.rpf");
        byte[] data = File.ReadAllBytes(source);
        Assert.True(Rpf7Archive.IsConsoleHeader(data.AsSpan(0, 16)));
        Assert.False(Rpf7Archive.IsConsoleHeader(data.AsSpan(0, 4)));
        var attributes = File.GetAttributes(source);
        if (readOnly)
            File.SetAttributes(source, attributes | FileAttributes.ReadOnly);
        try
        {
            Assert.Contains("console RPF7", Assert.Throws<InvalidOperationException>(() => Rpf7Editor.Open(source, null)).Message);
            Assert.Equal(data, File.ReadAllBytes(source));
            Assert.Equal(readOnly, (File.GetAttributes(source) & FileAttributes.ReadOnly) != 0);
        }
        finally
        {
            if (readOnly)
                File.SetAttributes(source, attributes);
        }
    }

    string WriteArchive(string filename)
    {
        var bytes = new byte[3072];
        var nested = new byte[1024];
        // The key indices were calculated independently from the native name hash and lengths.
        Build(nested, 88, [new("inside.txt", NestedText, 1)]);
        var packed = Deflate(PackedText);
        Encrypt(packed, 75);
        Assert.Equal(45, StoredText.Length);
        var stored = (byte[])StoredText.Clone();
        Encrypt(stored, 6);
        var resource = new byte[16 + "unchanged console resource"u8.Length];
        "unchanged console resource"u8.CopyTo(resource.AsSpan(16));
        Build(bytes, 94,
        [
            new("nested.rpf", nested, 4), new("pack.cbf", packed, 1, PackedText.Length, Encrypted: true),
            new("grun.dat", stored, 2, Encrypted: true), new("script.ysc", resource, 3, Resource: true),
        ]);
        string path = Path.Combine(folder.FullName, filename);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    sealed record FixtureEntry(string Name, byte[] Data, int Block, int LogicalSize = 0, bool Encrypted = false, bool Resource = false);

    static void Build(byte[] output, int tocKey, FixtureEntry[] files)
    {
        int namesStart = 16 + (files.Length + 1) * 16;
        int nextName = namesStart + 1;
        "7FPR"u8.CopyTo(output);
        WriteUInt(output.AsSpan(4), (uint)(files.Length + 1));
        WriteUInt(output.AsSpan(12), 0x0FFEFFFF);
        WriteUInt(output.AsSpan(20), 0x7FFFFF00);
        WriteUInt(output.AsSpan(24), 1);
        WriteUInt(output.AsSpan(28), (uint)files.Length);
        for (int i = 0; i < files.Length; i++)
        {
            var file = files[i];
            var row = output.AsSpan(32 + i * 16, 16);
            uint stored = file.Resource || file.LogicalSize != 0 ? (uint)file.Data.Length : 0;
            ulong packed = (ulong)file.Block << 40 | (ulong)stored << 16 | (uint)(nextName - namesStart);
            if (file.Resource)
                packed |= 1UL << 63;
            BinaryPrimitives.WriteUInt64LittleEndian(row, packed);
            WriteUInt(row[8..], file.Resource ? 0x20000001 : (uint)(file.LogicalSize == 0 ? file.Data.Length : file.LogicalSize));
            WriteUInt(row[12..], file.Resource ? 0x50000002 : file.Encrypted ? 2u : 0u);
            nextName += Encoding.ASCII.GetBytes(file.Name, output.AsSpan(nextName)) + 1;
            file.Data.CopyTo(output, file.Block * 512);
        }
        WriteUInt(output.AsSpan(8), (uint)(nextName - namesStart));
        Encrypt(output.AsSpan(16, ((nextName + 15) & ~15) - 16), tocKey);
    }

    static void Encrypt(Span<byte> value, int index)
    {
        using var aes = Aes.Create();
        aes.Key = Keys.AsSpan(index * 32, 32).ToArray();
        var blocks = value[..(value.Length & ~15)];
        aes.EncryptEcb(blocks, blocks, PaddingMode.None);
    }

    static byte[] Deflate(byte[] bytes)
    {
        using var output = new MemoryStream();
        using (var compressor = new DeflateStream(output, CompressionMode.Compress, leaveOpen: true))
            compressor.Write(bytes);
        return output.ToArray();
    }

    static void WriteUInt(Span<byte> target, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(target, value);

    public void Dispose() => folder.Delete(recursive: true);
}
