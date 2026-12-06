using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using OpenSix.Core.Archives.Legacy;

namespace OpenSix.Core.Tests;

public class Rpf4ArchiveTests
{
    // An unrelated fixture key. No game data is used to exercise the AES-encrypted table.
    static readonly byte[] FixtureKey = Enumerable.Range(1, 32).Select(value => (byte)value).ToArray();
    static readonly byte[] Plain = "a stored file in the nested archive\r\n"u8.ToArray();
    static readonly byte[] Compressed = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("<setting enabled=\"true\" />\r\n", 60)));
    static readonly byte[] Resource = [0x52, 0x53, 0x43, 0x05, 8, 0, 0, 0, 1, 0, 0, 0xC0, 0x78, 0x9C, 2, 4, 6, 8];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExtractsPlainCompressedAndResourceFilesFromRpf4(bool encryptTables)
    {
        var temp = Directory.CreateTempSubdirectory("opensix-rpf4-test-");
        try
        {
            byte[] nested = BuildArchive(encryptTables, FolderRow("root", 1, 1), FileRow("readme.txt", Plain));
            byte[] archiveBytes = BuildArchive(encryptTables,
                FolderRow("root", 1, 2), FolderRow("data", 3, 2), FileRow("nested.rpf", nested),
                FileRow("settings.xml", Compressed, compressed: true), new("textures.wtd", 8, 0xC0000001, Resource, Resource.Length));
            string path = Path.Combine(temp.FullName, "pc.rpf");
            File.WriteAllBytes(path, archiveBytes);

            if (encryptTables)
            {
                Assert.Throws<InvalidOperationException>(() => LegacyArchive.Open(path));
                Assert.Throws<InvalidDataException>(() => LegacyArchive.Open(path, new byte[32]));
            }
            using var archive = LegacyArchive.Open(path, encryptTables ? FixtureKey : null);
            Assert.Equal(LegacyArchiveFormat.Rpf4, archive.Format);
            Assert.Equal(encryptTables, archive.IsEncrypted);
            Assert.True(Assert.Single(archive.Entries, entry => entry.Path == "data").IsDirectory);

            var compressed = Assert.Single(archive.Entries, entry => entry.Path == "data/settings.xml");
            Assert.True(compressed.IsCompressed);
            Assert.False(compressed.IsEncrypted);
            Assert.Equal(Compressed.Length, compressed.Size);
            Assert.Equal(Compressed, archive.Extract(compressed));

            var resource = Assert.Single(archive.Entries, entry => entry.Path == "data/textures.wtd");
            Assert.True(resource.IsResource);
            Assert.Equal(0xC0000001u, resource.ResourceFlags);
            Assert.Equal(8u, resource.ResourceVersion);
            Assert.Equal(0, resource.Offset % 0x800);
            Assert.Equal(Resource, archive.Extract(resource));

            var package = Assert.Single(archive.Entries, entry => entry.Path == "nested.rpf");
            Assert.Equal(nested, archive.Extract(package));
            using var opened = archive.OpenNested(package);
            Assert.Equal(encryptTables, opened.IsEncrypted);
            var stored = Assert.Single(opened.Entries);
            Assert.Equal("readme.txt", stored.Path);
            Assert.Equal(Plain, opened.Extract(stored));
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Fact]
    public void SearchBatchKeepsNestedArchiveOpenAcrossFileAndFolderReads()
    {
        var temp = Directory.CreateTempSubdirectory("opensix-legacy-batch-");
        try
        {
            byte[] first = BuildArchive(true, FolderRow("root", 1, 2), FolderRow("data", 3, 1),
                FileRow("readme.txt", Plain), FileRow("settings.xml", Compressed, compressed: true));
            byte[] second = BuildArchive(true, FolderRow("root", 1, 1), FileRow("other.txt", Plain));
            string path = Path.Combine(temp.FullName, "pc.rpf");
            string other = Path.Combine(temp.FullName, "update.rpf");
            File.WriteAllBytes(path, BuildArchive(true, FolderRow("root", 1, 1), FileRow("inner.rpf", first, compressed: true)));
            File.WriteAllBytes(other, second);

            int opens = 0;
            using (var batch = new LegacyReadBatch(name =>
            {
                opens++;
                return LegacyArchive.Open(name, FixtureKey);
            }))
            {
                string inner = Path.Combine(path, "inner.rpf");
                string data = Path.Combine(inner, "data");
                var firstRead = batch.ReadFolder(data, (archive, folder) =>
                {
                    Assert.Equal("data", folder);
                    Assert.Throws<InvalidOperationException>(() => batch.Extract(Path.Combine(inner, "readme.txt"), out _));
                    return archive;
                });
                Assert.Throws<FileNotFoundException>(() => batch.Extract(Path.Combine(data, "missing.xml"), out _));
                Assert.Equal(Compressed, batch.Extract(Path.Combine(data, "settings.xml"), out var format));
                Assert.Equal(LegacyArchiveFormat.Rpf4, format);
                Assert.Equal(Plain, batch.Extract(Path.Combine(inner, "readme.txt"), out _));
                Assert.Same(firstRead, batch.ReadFolder(data, (archive, _) => archive));
                Assert.Equal(1, opens);
                Assert.Equal(first, batch.Extract(inner, out _));

                Assert.Equal(Plain, batch.Extract(Path.Combine(other, "other.txt"), out _));
                Assert.Equal(2, opens);
                using var released = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
            }
            using var final = File.Open(other, FileMode.Open, FileAccess.Read, FileShare.None);
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    sealed record FixtureRow(string Name, uint Location, uint Flags, byte[]? Payload, int Size);

    static FixtureRow FolderRow(string name, uint first, uint count) => new(name, 0x80000000 | first, count, null, 0);

    static FixtureRow FileRow(string name, byte[] payload, bool compressed = false)
    {
        if (!compressed)
            return new FixtureRow(name, 0, 0, payload, payload.Length);
        using var packed = new MemoryStream();
        using (var deflater = new DeflateStream(packed, CompressionLevel.Optimal, leaveOpen: true))
            deflater.Write(payload);
        return new FixtureRow(name, 0, 0x40000000 | (uint)packed.Length, packed.ToArray(), payload.Length);
    }

    static byte[] BuildArchive(bool encryptTable, params FixtureRow[] entries)
    {
        const int tableOffset = 0x800;
        byte[] names = Encoding.ASCII.GetBytes(string.Join('\0', entries.Select(entry => entry.Name)) + '\0');
        int tableSize = entries.Length * 16 + names.Length;
        using var archive = new MemoryStream(new byte[0x1000 + entries.Sum(entry => (entry.Payload?.Length ?? 0) + 0x800)], writable: true);
        using var writer = new BinaryWriter(archive);
        writer.Write("RPF4"u8);
        writer.Write(tableSize);
        writer.Write(entries.Length);
        writer.Write(0);
        writer.Write(encryptTable ? 0xFFFFFFFCu : 0u);

        int nameOffset = 0;
        int nextPayload = 0x1000;
        for (int i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            uint location = entry.Location;
            if (entry.Payload != null)
            {
                int alignment = (entry.Flags & 0xC0000000) == 0xC0000000 ? 0x800 : 8;
                int offset = (nextPayload + alignment - 1) & ~(alignment - 1);
                location |= (uint)offset / 8;
                archive.Position = offset;
                writer.Write(entry.Payload);
                nextPayload = checked((int)archive.Position);
            }
            archive.Position = tableOffset + i * 16;
            writer.Write(nameOffset);
            writer.Write(entry.Size);
            writer.Write(location);
            writer.Write(entry.Flags);
            nameOffset += entry.Name.Length + 1;
        }
        writer.Write(names);

        byte[] bytes = archive.ToArray()[..nextPayload];
        if (encryptTable)
        {
            using var aes = Aes.Create();
            aes.Key = FixtureKey;
            var blocks = bytes.AsSpan(tableOffset, tableSize & ~15);
            for (int round = 0; round < 16; round++)
                aes.EncryptEcb(blocks, blocks, PaddingMode.None);
        }
        return bytes;
    }
}
