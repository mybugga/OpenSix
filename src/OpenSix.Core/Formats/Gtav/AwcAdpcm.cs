using System.Buffers.Binary;

namespace OpenSix.Core.Formats.Gtav;

internal static class AwcAdpcm
{
    internal const int FrameSize = 2048;
    const int FrameHeaderSize = 4;
    internal const int FrameSamples = 2 * (FrameSize - FrameHeaderSize);
    internal const int ChannelHeaderSize = 24;
    internal const int MaxPayneChannelHeaderSize = 16;
    const int StreamHeaderSize = 12;
    const int ChannelInfoSize = 16;

    static readonly int[] IndexChange = [-1, -1, -1, -1, 2, 4, 6, 8];
    static readonly int[] StepSize =
    [
        7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31,
        34, 37, 41, 45, 50, 55, 60, 66, 73, 80, 88, 97, 107, 118, 130, 143,
        157, 173, 190, 209, 230, 253, 279, 307, 337, 371, 408, 449, 494, 544, 598, 658,
        724, 796, 876, 963, 1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066, 2272, 2499, 2749, 3024,
        3327, 3660, 4026, 4428, 4871, 5358, 5894, 6484, 7132, 7845, 8630, 9493, 10442, 11487, 12635, 13899,
        15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767,
    ];

    internal readonly record struct Segment(int Offset, int Samples);

    internal static bool IsStream(ReadOnlySpan<byte> header) =>
        header.Length >= StreamHeaderSize + ChannelInfoSize && header[StreamHeaderSize + 12] == (byte)AwcCodec.ImaAdpcm;

    internal static IReadOnlyList<AwcTrack> ReadStreamTracks(ReadOnlySpan<byte> header, ReadOnlyMemory<byte> audio,
        ReadOnlySpan<byte> key, bool maxPayne3 = false, bool bigEndian = false)
    {
        // Xbox 360 and PS3 use the V0 channel row, as does Max Payne 3.
        int rowSize = maxPayne3 || bigEndian ? MaxPayneChannelHeaderSize : ChannelHeaderSize;
        if (header.Length < StreamHeaderSize)
            throw new InvalidDataException("The AWC stream header is truncated.");
        int blockCount = ReadInt32(header, 0);
        int blockSize = ReadInt32(header, 4);
        int channelCount = ReadInt32(header, 8);
        if (channelCount <= 0 || channelCount > (header.Length - StreamHeaderSize) / ChannelInfoSize ||
            blockCount <= 0 || blockSize <= 0 || (long)(blockCount - 1) * blockSize >= audio.Length ||
            (long)blockCount * blockSize < audio.Length || channelCount > Math.Min(blockSize, audio.Length) / rowSize)
            throw new InvalidDataException("The AWC stream geometry is invalid.");

        var byChannel = new List<Segment>[channelCount];
        for (int c = 0; c < byChannel.Length; c++)
        {
            byChannel[c] = [];
            byte codec = header[StreamHeaderSize + c * ChannelInfoSize + 12];
            if (codec != (byte)AwcCodec.ImaAdpcm)
                throw new NotSupportedException($"AWC stream codec {codec} is not supported.");
        }

        byte[]? decoded = key.IsEmpty ? null : audio.ToArray();
        if (decoded != null)
            audio = decoded;
        int blockHeaderSize = checked(channelCount * rowSize);
        for (int b = 0; b < blockCount; b++)
        {
            int offset = b * blockSize;
            int length = Math.Min(blockSize, audio.Length - offset);
            if (decoded != null)
                AwcCipher.Decrypt(decoded.AsSpan(offset, length), key);
            var block = audio.Span.Slice(offset, length);
            if (block.Length < blockHeaderSize)
                throw new InvalidDataException("An AWC block has a truncated channel table.");

            long frames = 0;
            for (int c = 0; c < channelCount; c++)
            {
                int frameCount = ReadInt32(block, c * rowSize + 4);
                if (frameCount < 0)
                    throw new InvalidDataException("An AWC channel has an invalid frame count.");
                frames += frameCount;
            }
            if (frames > block.Length / FrameSize)
                throw new InvalidDataException("AWC ADPCM frames extend past the end of a stream block.");
            long payloadStart = ((blockHeaderSize + 4 * frames + FrameSize - 1) / FrameSize) * FrameSize;
            if (payloadStart + frames * FrameSize > block.Length)
                throw new InvalidDataException("AWC ADPCM frames extend past the end of a stream block.");

            int start = (int)payloadStart;
            for (int c = 0; c < channelCount; c++)
            {
                int channelHeader = c * rowSize;
                int frameCount = ReadInt32(block, channelHeader + 4);
                int repeatedFrame = ReadInt32(block, channelHeader + 8) > 0 ? 1 : 0;
                int samples = ReadInt32(block, channelHeader + 12);
                if (samples < 0 || frameCount < repeatedFrame || (samples & ~1) > (long)(frameCount - repeatedFrame) * FrameSamples)
                    throw new InvalidDataException("An AWC channel sample count exceeds its ADPCM frames.");
                // Each encoded byte produces two samples. The last nibble can be padding.
                byChannel[c].Add(new Segment(offset + start + repeatedFrame * FrameSize, samples & ~1));
                start += frameCount * FrameSize;
            }
        }

        var tracks = new AwcTrack[channelCount];
        for (int c = 0; c < tracks.Length; c++)
        {
            var channel = header.Slice(StreamHeaderSize + c * ChannelInfoSize, ChannelInfoSize);
            uint id = (uint)ReadInt32(channel, 0) & 0x1FFFFFFF;
            int rate = bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(channel[10..]) : BinaryPrimitives.ReadUInt16LittleEndian(channel[10..]);
            tracks[c] = new AwcTrack(id, rate, ReadInt32(channel, 4), AwcCodec.ImaAdpcm, audio, byChannel[c].ToArray());
        }
        return Array.AsReadOnly(tracks);

        int ReadInt32(ReadOnlySpan<byte> bytes, int offset) => bigEndian
            ? BinaryPrimitives.ReadInt32BigEndian(bytes[offset..]) : BinaryPrimitives.ReadInt32LittleEndian(bytes[offset..]);
    }

    internal static short[] DecodeBank(ReadOnlySpan<byte> data)
    {
        int tail = data.Length % FrameSize;
        if (tail is > 0 and < FrameHeaderSize)
            throw new InvalidDataException("An AWC ADPCM frame header is truncated.");
        var samples = AllocateSamples((long)(data.Length / FrameSize) * FrameSamples + 2 * Math.Max(0, tail - FrameHeaderSize));
        int output = 0;
        for (int offset = 0; offset < data.Length;)
        {
            int frameLength = Math.Min(FrameSize, data.Length - offset);
            int sampleCount = 2 * (frameLength - FrameHeaderSize);
            DecodeFrame(data.Slice(offset, frameLength), samples.AsSpan(output, sampleCount));
            offset += frameLength;
            output += sampleCount;
        }
        return samples;
    }

    internal static byte[] EncodeBank(ReadOnlySpan<byte> pcm16, out int sampleCount)
    {
        if (pcm16.Length < sizeof(short) * 2 || (pcm16.Length & 1) != 0)
            throw new InvalidDataException("An AWC ADPCM bank needs at least two complete PCM samples.");

        int inputSamples = pcm16.Length / sizeof(short);
        sampleCount = inputSamples & ~1;
        int frames = (inputSamples + FrameSamples - 1) / FrameSamples;
        var output = new byte[checked(frames * FrameHeaderSize + sampleCount / 2)];
        int predictor = 0, index = 0;
        int position = 0;
        for (int frame = 0; frame < frames; frame++)
        {
            int sampleOffset = frame * FrameSamples;
            int count = Math.Min(FrameSamples, sampleCount - sampleOffset);
            var target = output.AsSpan(position, FrameHeaderSize + count / 2);
            EncodeFrame(pcm16.Slice(sampleOffset * sizeof(short), count * sizeof(short)), target, ref predictor, ref index);
            position += target.Length;
        }
        return output;
    }

    static void EncodeFrame(ReadOnlySpan<byte> pcm16, Span<byte> frame, ref int predictor, ref int index)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(frame, (ushort)index);
        BinaryPrimitives.WriteInt16LittleEndian(frame[2..], (short)predictor);
        EncodePairs(pcm16, frame[FrameHeaderSize..], ref predictor, ref index);
    }

    internal static byte[] EncodeUnframed(ReadOnlySpan<byte> pcm16, out int sampleCount)
    {
        sampleCount = (pcm16.Length / sizeof(short)) & ~1;
        if (sampleCount == 0 || (pcm16.Length & 1) != 0)
            throw new InvalidDataException("An AWC ADPCM bank needs at least two complete PCM samples.");
        var bytes = new byte[sampleCount / 2];
        int predictor = 0, index = 0;
        EncodePairs(pcm16[..(sampleCount * sizeof(short))], bytes, ref predictor, ref index);
        return bytes;
    }

    internal static short[] DecodeUnframed(ReadOnlySpan<byte> bytes)
    {
        var samples = AllocateSamples(bytes.Length * 2L);
        DecodeRaw(bytes, samples);
        return samples;
    }

    static void EncodePairs(ReadOnlySpan<byte> pcm16, Span<byte> output, ref int predictor, ref int index)
    {
        for (int offset = 0; offset < pcm16.Length; offset += 4)
        {
            int low = EncodeNibble(BinaryPrimitives.ReadInt16LittleEndian(pcm16[offset..]), ref predictor, ref index);
            int high = EncodeNibble(BinaryPrimitives.ReadInt16LittleEndian(pcm16[(offset + 2)..]), ref predictor, ref index);
            output[offset / 4] = (byte)(low | (high << 4));
        }
    }

    static int EncodeNibble(short sample, ref int predictor, ref int index)
    {
        int difference = sample - predictor;
        int nibble = difference < 0 ? 8 : 0;
        int magnitude = Math.Abs(difference);
        int step = StepSize[index];
        for (int bit = 4; bit != 0; bit >>= 1, step >>= 1)
        {
            if (magnitude < step)
                continue;
            nibble |= bit;
            magnitude -= step;
        }
        DecodeNibble(nibble, ref predictor, ref index);
        return nibble;
    }

    internal static short[] DecodeStream(ReadOnlySpan<byte> data, IReadOnlyList<Segment> segments)
    {
        var samples = AllocateSamples(segments.Sum(segment => (long)segment.Samples));
        int output = 0;
        foreach (var segment in segments)
        {
            int offset = segment.Offset;
            for (int remaining = segment.Samples; remaining > 0; offset += FrameSize)
            {
                int count = Math.Min(remaining, FrameSamples);
                DecodeFrame(data.Slice(offset, FrameHeaderSize + count / 2), samples.AsSpan(output, count));
                remaining -= count;
                output += count;
            }
        }
        return samples;
    }

    static short[] AllocateSamples(long count) => count <= Array.MaxLength
        ? new short[(int)count]
        : throw new InvalidDataException("The decoded AWC track exceeds the sample buffer limit.");

    static void DecodeFrame(ReadOnlySpan<byte> frame, Span<short> samples)
    {
        // The first byte is the step index. The following predictor is little-endian on every platform.
        int index = frame[0];
        int predictor = BinaryPrimitives.ReadInt16LittleEndian(frame[2..]);
        if (index >= StepSize.Length)
            throw new InvalidDataException("An AWC ADPCM frame contains an invalid step index.");
        int output = 0;
        foreach (byte packed in frame[FrameHeaderSize..])
        {
            samples[output++] = DecodeNibble(packed & 0xF, ref predictor, ref index);
            samples[output++] = DecodeNibble(packed >> 4, ref predictor, ref index);
        }
    }

    internal static void DecodeRaw(ReadOnlySpan<byte> source, Span<short> output, int predictor = 0, int index = 0)
    {
        if ((uint)index >= StepSize.Length || output.Length > 2L * source.Length)
            throw new InvalidDataException("The IMA ADPCM frame has invalid sample data.");
        for (int sample = 0; sample < output.Length; sample++)
        {
            int packed = source[sample / 2];
            int nibble = (sample & 1) == 0 ? packed & 0xF : packed >> 4;
            output[sample] = DecodeNibble(nibble, ref predictor, ref index);
        }
    }

    static short DecodeNibble(int nibble, ref int predictor, ref int index)
    {
        int step = StepSize[index];
        int difference = step >> 3;
        if ((nibble & 4) != 0)
            difference += step;
        if ((nibble & 2) != 0)
            difference += step >> 1;
        if ((nibble & 1) != 0)
            difference += step >> 2;
        predictor = Math.Clamp(predictor + ((nibble & 8) != 0 ? -difference : difference), short.MinValue, short.MaxValue);
        index = Math.Clamp(index + IndexChange[nibble & 7], 0, StepSize.Length - 1);
        return (short)predictor;
    }
}
