using System.Buffers.Binary;

namespace OpenSix.Core.Formats.Gtav;

/// <summary>Prepares Xbox AWC tracks for an XMA2 decoder.</summary>
public static class AwcXma
{
    public const int PacketSize = 2048;
    public const int MaxPayloadSize = 64 * 1024 * 1024;
    const int StreamHeaderSize = 12;
    const int TrackHeaderSize = 16;
    const int BlockTrackSize = 16;

    internal static bool IsStream(ReadOnlySpan<byte> header) =>
        header.Length >= StreamHeaderSize + TrackHeaderSize && header[StreamHeaderSize + 12] == (byte)AwcCodec.Xma;

    internal static IReadOnlyList<AwcTrack> ReadStreamTracks(ReadOnlySpan<byte> header, ReadOnlyMemory<byte> audio,
        AwcContainer.Table table, Func<ReadOnlyMemory<byte>, int, int, short[]>? decode)
    {
        int blockCount = ReadInt(header);
        int blockSize = ReadInt(header[4..]);
        int trackCount = ReadInt(header[8..]);
        if (trackCount <= 0 || trackCount > (header.Length - StreamHeaderSize) / TrackHeaderSize ||
            blockCount <= 0 || blockSize <= 0 || (long)(blockCount - 1) * blockSize >= audio.Length ||
            (long)blockCount * blockSize < audio.Length || trackCount > Math.Min(blockSize, audio.Length) / BlockTrackSize)
            throw new InvalidDataException("The AWC XMA stream geometry is invalid.");

        var packetsByTrack = new List<ReadOnlyMemory<byte>>[trackCount];
        var tracks = new AwcTrack[trackCount];
        for (int i = 0; i < trackCount; i++)
        {
            var info = header[(StreamHeaderSize + i * TrackHeaderSize)..];
            if (info[12] != (byte)AwcCodec.Xma)
                throw new NotSupportedException("An AWC XMA stream requires XMA audio in every channel.");
            var packets = new List<ReadOnlyMemory<byte>>();
            packetsByTrack[i] = packets;
            uint id = table.ReadWord(info) & 0x1FFFFFFF;
            int samples = ReadInt(info[4..]);
            int rate = table.ReadHalf(info[10..]);
            tracks[i] = new AwcTrack(id, rate, samples, AwcCodec.Xma, default,
                decode: decode == null ? null : () => DecodeTrack(packets, rate, samples, decode));
        }

        int tableBytes = trackCount * BlockTrackSize;
        for (int i = 0; i < blockCount; i++)
        {
            int blockOffset = i * blockSize;
            var blockData = audio.Slice(blockOffset, Math.Min(blockSize, audio.Length - blockOffset));
            var block = blockData.Span;
            if (block.Length < tableBytes)
                throw new InvalidDataException("An AWC XMA block has a truncated channel table.");

            long packetCount = 0;
            for (int channel = 0; channel < trackCount; channel++)
            {
                int packets = ReadInt(block[(channel * BlockTrackSize + 4)..]);
                if (packets < 0)
                    throw new InvalidDataException("An AWC XMA channel has a negative packet count.");
                packetCount += packets;
            }

            if (packetCount > block.Length / PacketSize)
                throw new InvalidDataException("AWC XMA packets extend past the end of a stream block.");

            // V0 blocks store a seek word for each packet between the channel table and aligned payload.
            long payloadStart = (tableBytes + sizeof(uint) * packetCount + PacketSize - 1) & ~(PacketSize - 1L);
            if (payloadStart + packetCount * PacketSize > block.Length)
                throw new InvalidDataException("AWC XMA packets extend past the end of a stream block.");

            int offset = (int)payloadStart;
            for (int channel = 0; channel < trackCount; channel++)
            {
                int row = channel * BlockTrackSize;
                int bytes = ReadInt(block[(row + 4)..]) * PacketSize;
                // A positive overlap field means the channel starts with one repeated preroll packet.
                int overlap = ReadInt(block[(row + 8)..]) > 0 ? PacketSize : 0;
                if (overlap > bytes)
                    throw new InvalidDataException("An AWC XMA channel reports overlap without a packet.");
                if (bytes > overlap)
                    packetsByTrack[channel].Add(blockData.Slice(offset + overlap, bytes - overlap));
                offset += bytes;
            }
        }
        return Array.AsReadOnly(tracks);

        int ReadInt(ReadOnlySpan<byte> data) => unchecked((int)table.ReadWord(data));
    }

    static short[] DecodeTrack(List<ReadOnlyMemory<byte>> packets, int rate, int samples,
        Func<ReadOnlyMemory<byte>, int, int, short[]> decode)
    {
        if (packets.Count == 1)
            return decode(packets[0], rate, samples);
        int length = packets.Sum(chunk => chunk.Length);
        if (length is 0 or > MaxPayloadSize)
            throw new InvalidDataException("The XMA stream channel is empty or exceeds the supported decoding size.");

        byte[] data = GC.AllocateUninitializedArray<byte>(length);
        int offset = 0;
        foreach (var packet in packets)
        {
            packet.Span.CopyTo(data.AsSpan(offset));
            offset += packet.Length;
        }
        return decode(data, rate, samples);
    }

    public static byte[] CreateMonoRiffHeader(int audioBytes, int sampleRate)
    {
        if (audioBytes <= 0 || audioBytes % PacketSize != 0 || sampleRate is <= 0 or > ushort.MaxValue)
            throw new InvalidDataException("Invalid XMA packet length or sample rate.");

        // AWC stores raw packets. XMA2WAVEFORMATEX provides their mono stream format to the decoder.
        byte[] header = new byte[80];
        "RIFF"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), (uint)audioBytes + 72);
        "WAVEfmt "u8.CopyTo(header.AsSpan(8));
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16), 52);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(20), 0x0166);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(22), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(24), (uint)sampleRate);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(28), (uint)sampleRate * 2);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(32), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(34), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(36), 34);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(38), 1);
        "data"u8.CopyTo(header.AsSpan(72));
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(76), (uint)audioBytes);
        return header;
    }
}
