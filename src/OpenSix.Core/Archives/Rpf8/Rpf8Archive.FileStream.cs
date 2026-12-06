using System.Buffers.Binary;
using System.IO.Compression;

namespace OpenSix.Core.Archives.Rpf8;

public sealed partial class Rpf8Archive
{
    internal const int FileBackedDecodeThreshold = 64 * 1024 * 1024;

    /// <summary>Opens an exported file. Keep the archive open while consuming the stream.</summary>
    public Stream OpenFile(Rpf8Entry entry) => OpenFile(entry, null);

    internal Stream OpenFile(Rpf8Entry entry, Action? closeArchives)
    {
        if (entry.IsResource)
        {
            byte[] header = new byte[16];
            WriteResourceHeader(header, entry);
            return new ArchiveEntryStream(Read, entry.Offset, entry.StoredSize, header, closeArchives);
        }
        if (entry.Compression == 0 && !entry.IsEncrypted)
            return new ArchiveEntryStream(Read, entry.Offset, entry.Size, [], closeArchives);

        if (entry.Compression is 0 or 1 or 2 && (entry.Size >= FileBackedDecodeThreshold || entry.StoredSize >= FileBackedDecodeThreshold))
        {
            var decoded = OpenFileBackedPayload(entry);
            try
            {
                closeArchives?.Invoke();
                return new ReadOnlyPayloadFile(decoded);
            }
            catch
            {
                decoded.Dispose();
                throw;
            }
        }

        byte[] data = Extract(entry);
        closeArchives?.Invoke();
        return new MemoryStream(data, 0, data.Length, writable: false, publiclyVisible: true);
    }

    FileStream OpenFileBackedPayload(Rpf8Entry entry)
    {
        long storedLength = entry.StoredSize - (entry.IsSigned ? 256 : 0);
        if (storedLength < 0)
            throw new InvalidDataException("The RPF8 payload is truncated.");
        using var encoded = new ArchiveEntryStream(Read, entry.Offset, storedLength, [], null);
        using var payload = Rpf8Keys.OpenPayload(encoded, storedLength, entry.IsEncrypted ? RequireKeys() : null,
            entry.IsEncrypted ? entry.KeyId : -1, entry.EncryptionConfig);
        if (entry.Compression == 2)
            return Rpf8Oodle.OpenDecodedFile(oodleLibrary, payload, entry.Size);

        using var decoded = entry.Compression == 1 ? new DeflateStream(payload, CompressionMode.Decompress, leaveOpen: true) : null;
        Stream source = decoded ?? payload;
        var output = CreateTemporaryPayload();
        try
        {
            byte[] buffer = new byte[64 * 1024];
            for (long bytesLeft = entry.Size; bytesLeft > 0;)
            {
                var chunk = buffer.AsSpan(0, (int)Math.Min(buffer.Length, bytesLeft));
                source.ReadExactly(chunk);
                output.Write(chunk);
                bytesLeft -= chunk.Length;
            }
            if (decoded != null && decoded.ReadByte() != -1)
                throw new InvalidDataException("The RPF8 payload expands beyond its declared size.");
            output.Position = 0;
            return output;
        }
        catch
        {
            output.Dispose();
            throw;
        }
    }

    internal static FileStream CreateTemporaryPayload() => new(Path.Combine(Path.GetTempPath(), $"opensix-rpf8-{Guid.NewGuid():N}.tmp"),
        FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, bufferSize: 64 * 1024,
        FileOptions.DeleteOnClose | FileOptions.SequentialScan);

    sealed class ReadOnlyPayloadFile(FileStream file) : Stream
    {
        public override bool CanRead => file.CanRead;
        public override bool CanSeek => file.CanSeek;
        public override bool CanWrite => false;
        public override long Length => file.Length;
        public override long Position { get => file.Position; set => file.Position = value; }
        public override int Read(byte[] buffer, int offset, int count) => file.Read(buffer, offset, count);
        public override int Read(Span<byte> buffer) => file.Read(buffer);
        public override long Seek(long offset, SeekOrigin origin) => file.Seek(offset, origin);
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                file.Dispose();
            base.Dispose(disposing);
        }
    }

    static void WriteResourceHeader(Span<byte> header, Rpf8Entry entry)
    {
        uint version = (uint)((entry.SizeOrFlags & 0xF) << 4 | ((entry.SizeOrFlags >> 32) & 0xF));
        uint flags = version | (uint)(((entry.Compression - 1) & 0x1F) << 8) |
            (entry.IsSigned ? 1U << 15 : 0) | ((uint)(byte)(entry.KeyId + 1) << 16) | ((uint)entry.EncryptionConfig << 24);
        BinaryPrimitives.WriteUInt32LittleEndian(header, 0x38435352);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], flags);
        BinaryPrimitives.WriteUInt64LittleEndian(header[8..], entry.SizeOrFlags);
    }
}
