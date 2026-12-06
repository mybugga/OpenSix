using System.Buffers.Binary;
using System.Security.Cryptography;
using OpenSix.Core.Archives.Legacy;

namespace OpenSix.Core.Tests;

public sealed class LegacyImgWriterTests
{
    static readonly byte[] gameKey = Enumerable.Range(0, 32).Select(value => (byte)value).ToArray();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CreatesNativeHeaderAndReopensNestedArchives(bool encrypted)
    {
        byte[]? key = encrypted ? gameKey : null;
        byte[] payload = [1, 2, 3, 4];
        using var inner = new MemoryStream();
        LegacyImgWriter.Write(inner, [FileEntry("script.sco", payload)], [], key);
        using var outer = new MemoryStream();
        LegacyImgWriter.Write(outer,
            [new("scripts") { IsDirectory = true }, FileEntry("scripts/café.img", inner.ToArray())], [], key);

        byte[] bytes = outer.ToArray();
        Assert.Equal(new byte[] { 16, 0, 0xE9, 0 }, bytes[16..20]);
        ReadOnlySpan<byte> header = encrypted ? Crypt(bytes[..16], encrypt: false) : bytes.AsSpan(0, 16);
        Assert.Equal(0xA94E2A52u, BinaryPrimitives.ReadUInt32LittleEndian(header));
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(header[8..]));
        int tableSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(header[12..]);
        byte[] table = bytes[20..(20 + tableSize)];
        if (encrypted)
            table = Crypt(table, encrypt: false);
        Assert.Equal(new byte[] { 1, 0, 0, 0, 2, 0, 0, 0 }, table[8..16]);
        Assert.Equal("scripts\\caf\u00e9.img\0", System.Text.Encoding.Latin1.GetString(table[16..]));
        Assert.All(bytes[(20 + tableSize)..2048], value => Assert.Equal(0, value));

        using var archive = LegacyArchive.OpenBorrowed(outer, "outer.img", key, null);
        Assert.Equal(encrypted, archive.IsEncrypted);
        Assert.True(archive.Entries[0].IsDirectory);
        using var nested = archive.OpenNested(archive.Entries[1]);
        Assert.Equal(payload, nested.Extract(Assert.Single(nested.Entries)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RebuildPreservesC5LayoutAndFullResourcePadding(bool encrypted)
    {
        byte[] payload = [0x52, 0x53, 0x43, 5, 7, 0, 0, 0, 2, 0, 0, 0xC0, 1, 2, 3, 4];
        byte[] input = new byte[6144];
        BinaryPrimitives.WriteUInt32LittleEndian(input, 0xA94E2A52);
        BinaryPrimitives.WriteUInt32LittleEndian(input.AsSpan(4), 3);
        BinaryPrimitives.WriteUInt32LittleEndian(input.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(input.AsSpan(12), 23);
        input[16] = 16;
        input[18] = 0xC5;
        BinaryPrimitives.WriteUInt32LittleEndian(input.AsSpan(20), 0xC0000002);
        BinaryPrimitives.WriteUInt32LittleEndian(input.AsSpan(24), 7);
        BinaryPrimitives.WriteUInt32LittleEndian(input.AsSpan(28), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(input.AsSpan(32), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(input.AsSpan(34), (ushort)(0x2000 | (4096 - payload.Length)));
        "fx.wdr\0"u8.CopyTo(input.AsSpan(36));
        payload.CopyTo(input, 2048);
        if (encrypted)
        {
            Crypt(input[..16], encrypt: true).CopyTo(input, 0);
            Crypt(input[20..43], encrypt: true).CopyTo(input, 20);
        }

        using var source = new MemoryStream(input);
        using var archive = LegacyArchive.OpenBorrowed(source, "original.img", gameKey, null);
        var resource = Assert.Single(archive.Entries);
        Assert.Equal(payload, archive.Extract(resource));
        using var output = new MemoryStream();
        LegacyImgWriter.Write(output, [LegacyArchiveWriteEntry.FromArchive(resource)], input.AsSpan(0, 20), gameKey);
        Assert.Equal(input, output.ToArray());
    }

    static LegacyArchiveWriteEntry FileEntry(string path, byte[] payload) => new(path)
    {
        Size = payload.Length,
        StoredSize = payload.Length,
        WritePayload = output => output.Write(payload),
    };

    static byte[] Crypt(byte[] bytes, bool encrypt)
    {
        using var aes = Aes.Create();
        aes.Key = gameKey;
        aes.Mode = CipherMode.ECB;
        aes.Padding = PaddingMode.None;
        using var cipher = encrypt ? aes.CreateEncryptor() : aes.CreateDecryptor();
        int length = bytes.Length - bytes.Length % 16;
        for (int round = 0; round < 16; round++)
            cipher.TransformFinalBlock(bytes, 0, length).CopyTo(bytes, 0);
        return bytes;
    }
}
