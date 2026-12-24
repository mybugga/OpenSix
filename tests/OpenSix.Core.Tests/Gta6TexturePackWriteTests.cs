using System.Buffers.Binary;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.Core.Tests;

/// <summary>A texture database written as a stream, against writing it from memory as before (made-up files, no game needed).</summary>
public class Gta6TexturePackWriteTests
{
    const int PageSize = 4096;

    static ulong Row(long offset, int codec, long page, int padding) =>
        (ulong)(offset / 256) | (ulong)codec << 24 | (ulong)page << 30 | (ulong)padding << 52;

    // How the file was written until 2026-12-23: all of it in memory. Not to be changed.
    static byte[] FromMemory(byte[] file, List<ulong> rows, byte[] index, List<(byte[] Stored, long Page)> blocks, long pages)
    {
        static long Offset(ulong row) => (long)(row & 0xFFFFFF) * 256;
        static long Page(ulong row) => (long)(row >> 30) & 0x3FFFFF;
        static int Codec(ulong row) => (int)(row >> 24) & 0x3F;
        long dataStart = Offset(rows[0]);
        int newRows = rows.Count + blocks.Count;
        long tableEnd = 16 + newRows * 8L + 16;
        long shift = tableEnd > dataStart ? (tableEnd - dataStart + 255) / 256 * 256 : 0;
        long dataEnd = Offset(rows[^1]);
        var output = new MemoryStream();
        var header = file.AsSpan(0, 16).ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), newRows);
        ulong size = BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(8));
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(8), (size & ~0xFF_FFFF_FFFFUL) | (ulong)(pages * PageSize));
        output.Write(header);
        var table = new byte[dataStart + shift - 16];
        for (int i = 0; i < rows.Count - 1; i++)
        {
            ulong row = rows[i];
            BinaryPrimitives.WriteUInt64LittleEndian(table.AsSpan(i * 8), Row(Offset(row) + shift, Codec(row), Page(row), (int)(row >> 52)));
        }
        long at = dataEnd + shift;
        var appended = new MemoryStream();
        for (int b = 0; b < blocks.Count; b++)
        {
            long start = at + appended.Length;
            appended.Write(blocks[b].Stored);
            long length = blocks[b].Stored.Length;
            int padding = (int)((256 - length % 256) % 256);
            appended.Write(new byte[padding]);
            BinaryPrimitives.WriteUInt64LittleEndian(table.AsSpan((rows.Count - 1 + b) * 8), Row(start, 0x20, blocks[b].Page, padding));
        }
        BinaryPrimitives.WriteUInt64LittleEndian(table.AsSpan((newRows - 1) * 8), Row(at + appended.Length, 0, pages, 0));
        output.Write(table);
        index.CopyTo(file, (int)dataStart);
        output.Write(file, (int)dataStart, (int)(dataEnd - dataStart));
        output.Write(appended.ToArray());
        return output.ToArray();
    }

    /// <param name="room">Bytes between the table and the data: with too few the data moves down.</param>
    /// <param name="after">Bytes after the data's end, which don't go into the new file.</param>
    [Theory]
    [InlineData(3, 1, 4096, 0)]
    [InlineData(3, 60, 0, 0)]
    [InlineData(40, 7, 256, 300)]
    [InlineData(400, 33, 0, 5000)]
    [InlineData(12, 0, 0, 17)]
    // Data of more than one piece of the copy.
    [InlineData(700, 5, 512, 0)]
    public void TheFileIsTheSameAsWrittenFromMemory(int dataBlocks, int added, int room, int after)
    {
        var random = new Random(dataBlocks * 100 + added);
        byte[] Bytes(int length)
        {
            var bytes = new byte[length];
            random.NextBytes(bytes);
            return bytes;
        }
        // An index of two pages stored as it is, then blocks of any size.
        long start = (16 + (dataBlocks + 2) * 8 + 16 + 255) / 256 * 256 + room, at = start, page = 2;
        var rows = new List<ulong> { Row(at, 0, 0, 0) };
        at += 2 * PageSize;
        for (int i = 0; i < dataBlocks; i++)
        {
            int stored = random.Next(1, 20_000), padding = (256 - stored % 256) % 256;
            rows.Add(Row(at, 0x20, page, padding));
            at += stored + padding;
            page += random.Next(1, 9);
        }
        rows.Add(Row(at, 0, page, 0));
        var file = Bytes((int)at + after);
        for (int i = 0; i < rows.Count; i++)
            BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(16 + i * 8), rows[i]);
        var blocks = new List<(byte[], long)>();
        // (Lengths that need no padding, all but one byte of it, and any.)
        for (int i = 0; i < added; i++, page += 3)
            blocks.Add((Bytes(i % 3 == 0 ? 512 : i % 3 == 1 ? 257 : random.Next(1, 70_000)), page));
        var index = Bytes(2 * PageSize);

        string folder = Directory.CreateTempSubdirectory("opensix-ttpf").FullName, path = Path.Combine(folder, "a.ttpf");
        try
        {
            File.WriteAllBytes(path, file);
            using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            long shift = Gta6TexturePack.WriteAdded(path, source, rows, index, blocks, page);
            Assert.True(FromMemory([.. file], rows, index, blocks, page).AsSpan().SequenceEqual(File.ReadAllBytes(path)));
            Assert.Equal((long)(BinaryPrimitives.ReadUInt64LittleEndian(File.ReadAllBytes(path).AsSpan(16)) & 0xFFFFFF) * 256 - start, shift);
            Assert.Single(Directory.GetFiles(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
