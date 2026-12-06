using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using OpenSix.Core.Archives.Rpf7;

namespace OpenSix.Core.Tests;

public class Rpf7ArchiveTests
{
    static readonly byte[] PlainText = Encoding.ASCII.GetBytes("hello from an uncompressed file");
    static readonly byte[] CompressedText = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("compress me ", 50)));

    [Fact]
    public void ReadsTreeAndFiles()
    {
        var path = WriteTemp(BuildArchive(nested: BuildArchive(nested: null)));
        using var archive = Rpf7Archive.Open(path, keys: null);

        Assert.Equal(Rpf7Encryption.Open, archive.Encryption);
        Assert.Equal(["a.txt", "inner.rpf", "sub"], archive.Root.Children.Select(c => c.Name));

        var a = Assert.IsType<Rpf7BinaryFile>(archive.Find("a.txt"));
        Assert.False(a.IsCompressed);
        Assert.Equal(PlainText, archive.ReadBinary(a));

        var b = Assert.IsType<Rpf7BinaryFile>(archive.Find("SUB/b.bin"));
        Assert.True(b.IsCompressed);
        Assert.Equal("sub\\b.bin", b.Path);
        Assert.Equal(CompressedText, archive.ReadBinary(b));
    }

    [Fact]
    public void OpensNestedArchives()
    {
        var path = WriteTemp(BuildArchive(nested: BuildArchive(nested: null)));
        using var location = Rpf7Path.Open(Path.Combine(path, "inner.rpf", "sub", "b.bin"), keys: null);

        Assert.Equal("inner.rpf", location.Archive.Name);
        Assert.Equal(CompressedText, location.Archive.ReadBinary(Assert.IsType<Rpf7BinaryFile>(location.Entry)));
    }

    [Fact]
    public void RejectsOtherFiles()
    {
        var path = WriteTemp(Encoding.ASCII.GetBytes("not an archive at all, just some text"));
        Assert.Throws<InvalidDataException>(() => Rpf7Archive.Open(path, keys: null));
    }

    [Fact]
    public void OpenFileKeepsTheLastNestedArchiveAsAFile()
    {
        byte[] nested = BuildArchive(nested: null);
        var path = WriteTemp(BuildArchive(nested));
        using (var input = Rpf7Path.OpenFileWithConsoleKeys(Path.Combine(path, "inner.rpf"), keys: null,
            Path.GetDirectoryName(path)!, out bool isResource, out var platform))
        {
            Assert.False(isResource);
            Assert.Equal(Rpf7Platform.Pc, platform);
            Assert.True(input.CanSeek);
            Assert.False(input.CanWrite);
            Assert.Equal(nested.Length, input.Length);
            Assert.Equal(nested.Length - 15, input.Seek(-15, SeekOrigin.End));
            var tail = new byte[15];
            input.ReadExactly(tail);
            Assert.Equal(nested[^15..], tail);
            input.Position = 0;
            var whole = new byte[nested.Length];
            input.ReadExactly(whole);
            Assert.Equal(nested, whole);
            Assert.Equal(-1, input.ReadByte());
        }
        using var exclusive = System.IO.File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.True(exclusive.Length > nested.Length);
    }

    [Fact]
    public void BatchReusesNestedTablesAndRecoversAfterAMissingResult()
    {
        byte[] nested = BuildArchive(nested: null);
        var firstPath = WriteTemp(BuildArchive(nested));
        var secondPath = WriteTemp(BuildArchive(nested: null));
        var openedPaths = new List<string>();
        using var batch = new Rpf7ReadBatch(path =>
        {
            openedPaths.Add(path);
            return Rpf7Archive.Open(path, keys: null);
        });
        var branch = Path.Combine(firstPath, "inner.rpf");
        var folderPath = Path.Combine(branch, "sub");
        Rpf7Archive firstNested = batch.ReadFolder(folderPath, (archive, folder) =>
        {
            Assert.Equal("sub", folder.Name);
            return archive;
        });

        using (var first = batch.OpenFile(Path.Combine(branch, "a.txt"), out bool isResource, out var platform))
        {
            Assert.False(isResource);
            Assert.Equal(Rpf7Platform.Pc, platform);
            Assert.Throws<InvalidOperationException>(() => batch.OpenFile(Path.Combine(branch, "a.txt"), out _, out _));
            Assert.Equal(PlainText[0], first.ReadByte());
        }
        Assert.Throws<FileNotFoundException>(() => batch.OpenFile(Path.Combine(folderPath, "missing.bin"), out _, out _));
        Assert.Same(firstNested, batch.ReadFolder(folderPath, (archive, _) => archive));
        using (var compressed = batch.OpenFile(Path.Combine(folderPath, "b.bin"), out _, out _))
        {
            var bytes = new byte[CompressedText.Length];
            compressed.ReadExactly(bytes);
            Assert.Equal(CompressedText, bytes);
        }
        using (var rawNested = batch.OpenFile(branch, out _, out _))
        {
            var bytes = new byte[nested.Length];
            rawNested.ReadExactly(bytes);
            Assert.Equal(nested, bytes);
        }
        using (var other = batch.OpenFile(Path.Combine(secondPath, "a.txt"), out _, out _))
            Assert.Equal(PlainText[0], other.ReadByte());
        Assert.Equal([firstPath, secondPath], openedPaths);
        using var previous = new FileStream(firstPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.True(previous.Length > nested.Length);
    }

    [Fact]
    public void LargeDeflateOpensAsASeekableStreamWithBoundedAllocations()
    {
        const int size = 64 * 1024 * 1024;
        var path = WriteTemp([]);
        var payload = new byte[size];
        payload[0] = 0xA9;
        payload[^1] = 0x7B;
        using (var editor = Rpf7Editor.Create(path))
            editor.AddFile("large.bin", payload);

        using var archive = Rpf7Archive.Open(path, keys: null);
        var file = Assert.IsType<Rpf7BinaryFile>(archive.Find("large.bin"));
        Assert.True(file.IsCompressed);
        long before = GC.GetAllocatedBytesForCurrentThread();
        using var input = archive.OpenFile(file);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 4 * 1024 * 1024);
        Assert.False(input.CanWrite);
        Assert.Equal(size, input.Length);
        Assert.Equal(0xA9, input.ReadByte());
        input.Seek(-1, SeekOrigin.End);
        Assert.Equal(0x7B, input.ReadByte());
        Assert.Equal(-1, input.ReadByte());
    }

    static string WriteTemp(byte[] data)
    {
        var path = Path.Combine(Path.GetTempPath(), $"opensix-test-{Guid.NewGuid():N}.rpf");
        File.WriteAllBytes(path, data);
        return path;
    }

    // Root: a.txt (stored), [inner.rpf], sub/ -> b.bin (deflated). Unencrypted ("OPEN").
    static byte[] BuildArchive(byte[]? nested)
    {
        var names = new List<string> { "", "a.txt", "sub", "b.bin" };
        if (nested != null)
            names.Add("inner.rpf");
        var nameOffsets = new Dictionary<string, int>();
        var namesBlock = new MemoryStream();
        foreach (var n in names)
        {
            nameOffsets[n] = (int)namesBlock.Length;
            namesBlock.Write(Encoding.ASCII.GetBytes(n + "\0"));
        }

        var compressed = new MemoryStream();
        using (var deflate = new DeflateStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
            deflate.Write(CompressedText);

        // Entry order: 0 root, root children (1..), then sub's child.
        var rootChildren = nested == null ? new[] { "a.txt", "sub" } : ["a.txt", "inner.rpf", "sub"];
        int entryCount = 1 + rootChildren.Length + 1;
        int subChildIndex = 1 + rootChildren.Length;
        var data = new List<(string Name, byte[] Bytes)> { ("a.txt", PlainText), ("b.bin", compressed.ToArray()) };
        if (nested != null)
            data.Add(("inner.rpf", nested));

        var blocks = new Dictionary<string, uint>();
        uint nextBlock = (uint)((16 + entryCount * 16 + namesBlock.Length + 511) / 512);
        foreach (var (name, bytes) in data)
        {
            blocks[name] = nextBlock;
            nextBlock += (uint)((bytes.Length + 511) / 512);
        }

        var archive = new byte[nextBlock * 512];
        var span = archive.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(span, Rpf7Archive.Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(span[4..], (uint)entryCount);
        BinaryPrimitives.WriteUInt32LittleEndian(span[8..], (uint)namesBlock.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(span[12..], (uint)Rpf7Encryption.Open);

        int index = 0;
        void Directory(string name, int first, int count)
        {
            var e = archive.AsSpan(16 + index++ * 16, 16);
            BinaryPrimitives.WriteUInt32LittleEndian(e, (uint)nameOffsets[name]);
            BinaryPrimitives.WriteUInt32LittleEndian(e[4..], 0x7FFFFF00);
            BinaryPrimitives.WriteUInt32LittleEndian(e[8..], (uint)first);
            BinaryPrimitives.WriteUInt32LittleEndian(e[12..], (uint)count);
        }
        void File(string name, uint storedSize, uint size)
        {
            var e = archive.AsSpan(16 + index++ * 16, 16);
            ulong v = (uint)nameOffsets[name] | (ulong)storedSize << 16 | (ulong)blocks[name] << 40;
            BinaryPrimitives.WriteUInt64LittleEndian(e, v);
            BinaryPrimitives.WriteUInt32LittleEndian(e[8..], size);
        }

        Directory("", 1, rootChildren.Length);
        foreach (var child in rootChildren)
        {
            switch (child)
            {
                case "a.txt": File("a.txt", 0, (uint)PlainText.Length); break;
                case "inner.rpf": File("inner.rpf", 0, (uint)nested!.Length); break;
                case "sub": Directory("sub", subChildIndex, 1); break;
            }
        }
        File("b.bin", (uint)compressed.Length, (uint)CompressedText.Length);

        namesBlock.ToArray().CopyTo(span[(16 + entryCount * 16)..]);
        foreach (var (name, bytes) in data)
            bytes.CopyTo(span[(int)(blocks[name] * 512)..]);
        return archive;
    }
}
