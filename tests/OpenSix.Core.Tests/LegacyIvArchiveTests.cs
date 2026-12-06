using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

public sealed class LegacyIvArchiveTests : IDisposable
{
    readonly DirectoryInfo scratch = Directory.CreateTempSubdirectory("opensix-iv-archives-");
    static readonly byte[] key = Enumerable.Range(0, 32).Select(n => (byte)n).ToArray();
    static readonly byte[] text = "test data from a legacy archive\n"u8.ToArray();
    static readonly byte[] resource = "RSC\u0005fixture resource body"u8.ToArray();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Rpf2ReadsNestedArchivesCompressedFilesAndStandaloneResources(bool encrypted)
    {
        byte[] inner = Img3(encrypted);
        byte[] compressed;
        using (var output = new MemoryStream())
        {
            using (var deflate = new DeflateStream(output, CompressionMode.Compress, leaveOpen: true))
                deflate.Write(text);
            compressed = output.ToArray();
        }

        byte[] names = "\0data\0content.img\0readme.txt\0object.wdr\0"u8.ToArray();
        var bytes = new byte[0x4000 + resource.Length];
        RpfHeader(bytes, LegacyArchive.Rpf2Magic, 5, names.Length, encrypted);
        Put(bytes, 20, encrypted ? uint.MaxValue : 0);
        Row(bytes, 0, 0, 0, 0x80000001, 1);
        Row(bytes, 1, 1, 0, 0x80000002, 3);
        Row(bytes, 2, 6, (uint)inner.Length, 0x1000, 0);
        Row(bytes, 3, 18, (uint)text.Length, 0x3800, 0x40000000 | (uint)compressed.Length);
        Row(bytes, 4, 29, (uint)resource.Length, 0x406E, 0xC0000100);
        names.CopyTo(bytes, 0x850);
        inner.CopyTo(bytes, 0x1000);
        compressed.CopyTo(bytes, 0x3800);
        resource.CopyTo(bytes, 0x4000);
        if (encrypted)
        {
            Encrypt(bytes.AsSpan(0x800, 80 + names.Length));
            Encrypt(bytes.AsSpan(0x1000, inner.Length));
            Encrypt(bytes.AsSpan(0x3800, compressed.Length));
            Encrypt(bytes.AsSpan(0x4000, resource.Length));
        }

        string path = Save("common.rpf", bytes);
        if (encrypted)
        {
            Assert.Throws<InvalidOperationException>(() => LegacyArchive.Open(path));
            Assert.Throws<InvalidDataException>(() => LegacyArchive.Open(path, new byte[32]));
        }
        using var archive = LegacyArchive.Open(path, encrypted ? key : null);
        Assert.Equal(encrypted, archive.IsEncrypted);
        Assert.Equal(LegacyArchiveFormat.Rpf2, archive.Format);
        Assert.True(archive.Entries.Single(entry => entry.Path == "data").IsDirectory);
        var compressedFile = archive.Entries.Single(entry => entry.Path == "data/readme.txt");
        Assert.True(compressedFile.IsCompressed);
        Assert.Equal(text, archive.Extract(compressedFile));
        var drawable = archive.Entries.Single(entry => entry.Path == "data/object.wdr");
        Assert.True(drawable.IsResource);
        Assert.Equal(0x6Eu, drawable.ResourceVersion);
        Assert.Equal(resource, archive.Extract(drawable));
        using var nested = archive.OpenNested(archive.Entries.Single(entry => entry.IsArchive));
        Assert.Equal(LegacyArchiveFormat.Img3, nested.Format);
        Assert.Equal(text, nested.Extract(nested.Entries.Single(entry => entry.Path == "scripts/example.sco")));
    }

    [Fact]
    public void HashedRpf3ResolvesArchiveSpecificNamesAndDisplaysUnknownHashes()
    {
        var bytes = new byte[0x1100 + text.Length];
        RpfHeader(bytes, LegacyArchive.Rpf3Magic, 3, 0, encrypted: false);
        Row(bytes, 0, 0, 0, 0x80000001, 0x23000002);
        Row(bytes, 1, GtaHash.Joaat("track"), (uint)text.Length, 0x1000, 0);
        Row(bytes, 2, 0xABCD0067, (uint)text.Length, 0x1100, 0);
        text.CopyTo(bytes, 0x1000);
        text.CopyTo(bytes, 0x1100);
        string nameList = Path.Combine(scratch.FullName, "names.txt");
        File.WriteAllLines(nameList, ["track", "SOUNDS\\TRACK"]);
        var index = LegacyArchiveNames.Load(nameList);
        using var archive = LegacyArchive.Open(Save("sounds.rpf", bytes), names: index);
        Assert.Collection(archive.Entries,
            file => { Assert.Equal("TRACK", file.Path); Assert.Equal(text, archive.Extract(file)); },
            file => { Assert.Equal("0xABCD0067", file.Path); Assert.Equal(0xABCD0067u, file.Hash); });
        using var other = LegacyArchive.Open(Save("other.rpf", bytes), names: index);
        Assert.Equal("track", other.Entries[0].Path);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Img3ReadsSectorOffsetsWithoutCopyingPadding(bool encrypted)
    {
        string path = Save("script.img", Img3(encrypted));
        if (encrypted)
            Assert.Throws<InvalidOperationException>(() => LegacyArchive.Open(path));
        using var archive = LegacyArchive.Open(path, encrypted ? key : null);
        Assert.Equal(encrypted, archive.IsEncrypted);
        Assert.Collection(archive.Entries,
            folder => { Assert.Equal("scripts", folder.Path); Assert.True(folder.IsDirectory); },
            file => { Assert.Equal(0x800, file.Offset); Assert.Equal(text, archive.Extract(file)); },
            drawable => { Assert.True(drawable.IsResource); Assert.Equal(resource, archive.Extract(drawable)); });
    }

    [Fact]
    public void RejectsCyclicRpfDirectoriesAndEscapingImgNames()
    {
        byte[] rpf = new byte[0x840];
        RpfHeader(rpf, LegacyArchive.Rpf3Magic, 3, 0, encrypted: false);
        Row(rpf, 0, 0, 0, 0x80000001, 1);
        Row(rpf, 1, 1, 0, 0x80000002, 1);
        Row(rpf, 2, 2, 0, 0x80000001, 1);
        Assert.Throws<InvalidDataException>(() => LegacyArchive.Open(Save("cycle.rpf", rpf)));

        byte[] img = Img3(encrypted: false);
        "../"u8.CopyTo(img.AsSpan(0x34));
        Assert.Throws<InvalidDataException>(() => LegacyArchive.Open(Save("escape.img", img)));
    }

    static byte[] Img3(bool encrypted)
    {
        byte[] names = "scripts/example.sco\0object.wdr\0"u8.ToArray();
        byte[] img = new byte[0x1000 + resource.Length];
        Put(img, 0, LegacyArchive.Img3Magic);
        Put(img, 4, 3);
        Put(img, 8, 2);
        Put(img, 12, 32 + (uint)names.Length);
        Put(img, 16, 0x00C50010);
        Put(img, 0x14, (uint)text.Length);
        Put(img, 0x1C, 1);
        Put(img, 0x20, 1);
        Put(img, 0x24, 0xC0000100);
        Put(img, 0x28, 0x6E);
        Put(img, 0x2C, 2);
        Put(img, 0x30, ((uint)(0x2000 + 0x800 - resource.Length) << 16) | 1);
        names.CopyTo(img, 0x34);
        text.CopyTo(img, 0x800);
        resource.CopyTo(img, 0x1000);
        if (encrypted)
        {
            Encrypt(img.AsSpan(0, 16));
            Encrypt(img.AsSpan(0x14, 32 + names.Length));
        }
        return img;
    }

    static void RpfHeader(byte[] bytes, uint magic, uint rows, int namesLength, bool encrypted)
    {
        Put(bytes, 0, magic);
        Put(bytes, 4, rows * 16 + (uint)namesLength);
        Put(bytes, 8, rows);
        Put(bytes, 16, encrypted ? uint.MaxValue : 0);
    }

    static void Row(byte[] bytes, int row, uint name, uint size, uint offset, uint flags)
    {
        int at = 0x800 + row * 16;
        Put(bytes, at, name);
        Put(bytes, at + 4, size);
        Put(bytes, at + 8, offset);
        Put(bytes, at + 12, flags);
    }

    static void Put(byte[] bytes, int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), value);

    static void Encrypt(Span<byte> bytes)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        Span<byte> blocks = bytes[..(bytes.Length & ~15)];
        for (int i = 0; i < 16; i++)
            aes.EncryptEcb(blocks, blocks, PaddingMode.None);
    }

    string Save(string name, byte[] bytes)
    {
        string path = Path.Combine(scratch.FullName, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    public void Dispose()
    {
        foreach (var file in scratch.EnumerateFiles())
            file.Delete();
        scratch.Delete();
    }
}
