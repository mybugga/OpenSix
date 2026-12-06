using System.Buffers.Binary;
using NLayer;

namespace OpenSix.Core.Formats.Gtav;

static class AwcMpeg
{
    const int StreamHeaderSize = 12;
    const int ChannelInfoSize = 16;
    const int BlockChannelSize = 24;
    const int BlockHeaderAlignment = 0x800;
    const int ChannelDataAlignment = 0x10;
    const int Mpeg1Layer3SamplesPerFrame = 1152;

    internal static bool IsMpegStream(ReadOnlySpan<byte> header) =>
        header.Length >= StreamHeaderSize + ChannelInfoSize && header[StreamHeaderSize + 12] == (byte)AwcCodec.MpegLayer3;

    internal static IReadOnlyList<AwcTrack> ReadStreamTracks(ReadOnlySpan<byte> header, ReadOnlyMemory<byte> audio, ReadOnlySpan<byte> key)
    {
        if (header.Length < StreamHeaderSize)
            throw new InvalidDataException("An AWC MPEG stream has a truncated header.");
        int blockCount = ReadInt(header, 0);
        int blockSize = ReadInt(header, 4);
        int channelCount = ReadInt(header, 8);
        if (channelCount <= 0 || channelCount > (header.Length - StreamHeaderSize) / ChannelInfoSize ||
            blockSize <= 0 || blockCount <= 0 || (long)(blockCount - 1) * blockSize >= audio.Length ||
            (long)blockCount * blockSize < audio.Length || channelCount > Math.Min(blockSize, audio.Length) / BlockChannelSize)
            throw new InvalidDataException("The AWC MPEG stream geometry is invalid.");

        var tracks = new AwcTrack[channelCount];
        var chunksByChannel = new List<ReadOnlyMemory<byte>>[channelCount];
        for (int c = 0; c < channelCount; c++)
        {
            var channel = header.Slice(StreamHeaderSize + c * ChannelInfoSize, ChannelInfoSize);
            if (channel[12] != (byte)AwcCodec.MpegLayer3)
                throw new NotSupportedException("An AWC MPEG stream requires MPEG audio in every channel.");
            uint id = BinaryPrimitives.ReadUInt32LittleEndian(channel) & 0x1FFFFFFF;
            int rate = BinaryPrimitives.ReadUInt16LittleEndian(channel[10..]);
            int samples = ReadInt(channel, 4);
            var chunks = new List<ReadOnlyMemory<byte>>();
            chunksByChannel[c] = chunks;
            tracks[c] = new AwcTrack(id, rate, samples, AwcCodec.MpegLayer3, default, decode: () => Decode(chunks, rate, samples));
        }

        byte[]? plain = key.IsEmpty ? null : audio.ToArray();
        if (plain != null)
            audio = plain;
        for (int b = 0; b < blockCount; b++)
        {
            int offset = b * blockSize;
            int length = Math.Min(blockSize, audio.Length - offset);
            if (plain != null)
                AwcCipher.Decrypt(plain.AsSpan(offset, length), key);
            ReadBlock(audio.Slice(offset, length), chunksByChannel);
        }
        return Array.AsReadOnly(tracks);
    }

    static void ReadBlock(ReadOnlyMemory<byte> data, List<ReadOnlyMemory<byte>>[] channels)
    {
        var block = data.Span;
        int tableSize = channels.Length * BlockChannelSize;
        if (block.Length < tableSize)
            throw new InvalidDataException("An AWC MPEG block has a truncated channel table.");
        long seekEntries = 0;
        for (int c = 0; c < channels.Length; c++)
        {
            int count = ReadInt(block, c * BlockChannelSize + 4);
            if (count < 0)
                throw new InvalidDataException("An AWC MPEG block has invalid channel metadata.");
            seekEntries += count;
        }
        long payloadOffset = Align(tableSize + seekEntries * sizeof(int), BlockHeaderAlignment);
        for (int c = 0; c < channels.Length; c++)
        {
            int row = c * BlockChannelSize;
            int length = ReadInt(block, row + 20);
            if (length < 0 || payloadOffset + length > block.Length)
                throw new InvalidDataException("An AWC MPEG channel extends outside its audio block.");
            var payload = data.Slice((int)payloadOffset, length);
            int overlap = OverlapLength(payload.Span, ReadInt(block, row + 8));
            if (overlap < length)
                channels[c].Add(payload[overlap..]);
            payloadOffset += Align(length, ChannelDataAlignment);
        }
    }

    static int OverlapLength(ReadOnlySpan<byte> payload, int samples)
    {
        // Enhanced streams repeat whole MPEG-1 Layer III frames for decoder preroll when seeking.
        if (samples < 0 || samples % Mpeg1Layer3SamplesPerFrame != 0)
            throw new InvalidDataException("The AWC MPEG channel overlap is not aligned to a frame.");

        ReadOnlySpan<int> bitRates = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 0];
        ReadOnlySpan<int> sampleRates = [44100, 48000, 32000, 0];
        int offset = 0;
        for (int remaining = samples; remaining > 0; remaining -= Mpeg1Layer3SamplesPerFrame)
        {
            if (payload.Length - offset < sizeof(uint))
                throw new InvalidDataException("An AWC MPEG channel ends inside its repeated frames.");
            uint header = BinaryPrimitives.ReadUInt32BigEndian(payload[offset..]);
            int bitRate = bitRates[(int)(header >> 12 & 15)];
            int sampleRate = sampleRates[(int)(header >> 10 & 3)];
            if ((header & 0xFFFE0000) != 0xFFFA0000 || bitRate == 0 || sampleRate == 0)
                throw new InvalidDataException("An AWC MPEG channel has an invalid repeated MPEG-1 Layer III frame.");
            int length = 144000 * bitRate / sampleRate + (int)(header >> 9 & 1);
            if (length > payload.Length - offset)
                throw new InvalidDataException("An AWC MPEG channel ends inside its repeated frames.");
            offset += length;
        }
        return offset;
    }

    static long Align(long value, int alignment) => (value + alignment - 1) & ~(alignment - 1L);

    static short[] Decode(IReadOnlyList<ReadOnlyMemory<byte>> chunks, int sampleRate, int sampleCount)
    {
        if (chunks.Count == 1)
            return Decode(chunks[0], sampleRate, sampleCount);

        using var input = new MemoryStream(chunks.Sum(chunk => chunk.Length));
        foreach (var chunk in chunks)
            input.Write(chunk.Span);
        input.Position = 0;
        return Decode(input, sampleRate, sampleCount);
    }

    internal static short[] Decode(ReadOnlyMemory<byte> audio, int sampleRate, int sampleCount)
    {
        using var input = new MemoryStream(audio.ToArray(), writable: false);
        return Decode(input, sampleRate, sampleCount);
    }

    static short[] Decode(Stream input, int sampleRate, int sampleCount)
    {
        using var decoder = new MpegFile(input);
        if (decoder.Channels != 1 || decoder.SampleRate != sampleRate)
            throw new InvalidDataException("The MPEG audio does not match its mono AWC track header.");
        if (sampleCount > Array.MaxLength || decoder.Length / sizeof(float) < sampleCount)
            throw new InvalidDataException("The MPEG audio is shorter than its AWC sample count or exceeds the sample buffer limit.");

        var samples = new short[sampleCount];
        Span<float> buffer = stackalloc float[1024];
        int total = 0;
        while (total < sampleCount)
        {
            int read = decoder.ReadSamples(buffer[..Math.Min(buffer.Length, sampleCount - total)]);
            if (read == 0)
                throw new InvalidDataException("An AWC MPEG track ended before its advertised sample count.");
            for (int i = 0; i < read; i++)
                samples[total + i] = (short)Math.Clamp(MathF.Round(buffer[i] * 32768f), short.MinValue, short.MaxValue);
            total += read;
        }
        return samples;
    }

    static int ReadInt(ReadOnlySpan<byte> span, int offset) => BinaryPrimitives.ReadInt32LittleEndian(span[offset..]);
}
