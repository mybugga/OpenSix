using System.Buffers.Binary;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Formats.Rdr2;

/// <summary>Reads the PC Red Dead Redemption 2 variant of AWC audio banks and streams.</summary>
public static class Rdr2Awc
{
    const uint StreamFlag = 0x00040000;
    const int BlockAlignment = 2048;
    const int StreamFormatSize = 12;
    const int ChannelFormatSize = 16;
    readonly record struct Channel(uint Id, int SampleRate, int Samples, AwcCodec Codec, ReadOnlyMemory<byte> Headers);
    readonly record struct Segment(ReadOnlyMemory<byte> Data, int Samples, int Skip);

    public static AwcContainer Load(byte[] file) => Load(file, null);

    public static AwcContainer Load(byte[] file, Rdr2AudioTrackNames? names)
    {
        var table = AwcContainer.ReadTable(file, file.Length);
        var entries = AwcContainer.ReadEntries(file, table);
        if ((table.Flags & StreamFlag) != 0 || entries.Any(entry => entry.StreamInfo.HasValue))
        {
            var sources = entries.Where(entry => entry.StreamInfo.HasValue && entry.AudioData.HasValue).ToArray();
            if (sources.Length != 1)
                throw new InvalidDataException("The RDR2 AWC stream has no unique stream header and data pair.");
            var source = sources[0];
            return new AwcContainer(true, ReadStream(source.StreamInfo!.Value.Span, source.AudioData!.Value, entries),
                ResolveName, maxCombinedChannels: 6);
        }
        var tracks = new List<AwcTrack>();
        var midiTracks = new List<AwcMidiTrack>();
        foreach (var entry in entries)
        {
            if (entry.MidiData is { } midi)
            {
                int count = ReadMidiTrackCount(midi.Length, (offset, length) => midi.Slice(offset, length));
                if (count > 0)
                    midiTracks.Add(new AwcMidiTrack(entry.Id, count, midi));
            }
            if (entry.AudioData is not { } data || (entry.Rdr2WaveInfo ?? entry.WaveInfo) is not { } info)
                continue;
            var (format, inlineHeaders) = ReadBankChannel(info.Span, entry.Id, entry.Rdr2WaveInfo.HasValue, info.Length);
            var headers = inlineHeaders > 0 ? info.Slice(32, inlineHeaders) : entry.VorbisHeader.GetValueOrDefault();
            var channel = format with { Headers = headers };
            tracks.Add(CreateTrack(channel, () => Limit(Decode(channel, data), channel.Samples)));
        }
        return new AwcContainer(false, tracks.AsReadOnly(), ResolveName, midiTracks: midiTracks.AsReadOnly());

        string? ResolveName(string bank, uint id) => names?.Resolve(bank, id) ?? AwcWaveWriter.ResolveTrackName(bank, id);
    }

    /// <summary>Finds supported sampled audio and MIDI tracks using descriptors and small format headers.</summary>
    internal static uint[] ReadSearchTrackIds(long length, Func<int, int, ReadOnlyMemory<byte>> read)
    {
        var table = AwcContainer.ReadTable(read(0, 16).Span, length);
        var entries = AwcContainer.ReadEntryDescriptors(read(0, table.HeaderSize).Span, table, length);
        var result = new List<uint>();
        if ((table.Flags & StreamFlag) != 0 || entries.Any(entry => entry.StreamInfo.HasValue))
        {
            var sources = entries.Where(entry => entry.StreamInfo.HasValue && entry.AudioData is { Length: > 0 }).ToArray();
            if (sources.Length != 1)
                return [];

            var streamInfo = sources[0].StreamInfo!.Value;
            var format = read(streamInfo.Offset, Math.Min(streamInfo.Length, StreamFormatSize + 64 * ChannelFormatSize)).Span;
            int channels = ReadStreamChannelCount(format);
            var headers = entries.Where(entry => entry.VorbisHeader is { Length: > 0 }).Select(entry => entry.Id).ToHashSet();
            for (int i = 0; i < channels; i++)
            {
                var channel = ReadStreamChannel(format, i);
                if (IsPlayableForSearch(channel, headers.Contains(channel.Id)))
                    result.Add(channel.Id);
            }
        }
        else
        {
            foreach (var entry in entries)
            {
                if (entry.MidiData is { } midi &&
                    ReadMidiTrackCount(midi.Length, (offset, count) => read(midi.Offset + offset, count)) > 0)
                    result.Add(entry.Id);
                if (entry.AudioData is not { Length: > 0 } || (entry.Rdr2WaveInfo ?? entry.WaveInfo) is not { } chunk)
                    continue;
                bool rdr2Format = entry.Rdr2WaveInfo.HasValue;
                var format = read(chunk.Offset, Math.Min(chunk.Length, rdr2Format ? 32 : 20)).Span;
                var (channel, inlineHeaders) = ReadBankChannel(format, entry.Id, rdr2Format, chunk.Length);
                if (IsPlayableForSearch(channel, inlineHeaders > 0 || entry.VorbisHeader is { Length: > 0 }))
                    result.Add(channel.Id);
            }
        }
        return result.Distinct().ToArray();
    }

    static int ReadMidiTrackCount(int length, Func<int, int, ReadOnlyMemory<byte>> read)
    {
        const int chunkHeaderSize = 8;
        const int midiHeaderSize = chunkHeaderSize + 6;
        if (length < midiHeaderSize + chunkHeaderSize)
            return 0;
        var header = read(0, midiHeaderSize).Span;
        if (!header.StartsWith("MThd"u8))
            return 0;
        uint headerLength = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
        int format = BinaryPrimitives.ReadUInt16BigEndian(header[8..]);
        int trackCount = BinaryPrimitives.ReadUInt16BigEndian(header[10..]);
        if (headerLength < 6 || headerLength > length - chunkHeaderSize || format > 2 ||
            trackCount == 0 || (format == 0 && trackCount != 1) || BinaryPrimitives.ReadUInt16BigEndian(header[12..]) == 0)
            return 0;

        int count = 0;
        int position = chunkHeaderSize + (int)headerLength;
        while (position <= length - chunkHeaderSize)
        {
            var chunk = read(position, chunkHeaderSize).Span;
            uint size = BinaryPrimitives.ReadUInt32BigEndian(chunk[4..]);
            position += chunkHeaderSize;
            if (size > length - position)
                return 0;
            if (chunk.StartsWith("MTrk"u8))
                count++;
            position += (int)size;
        }
        return position == length && count == trackCount ? count : 0;
    }

    static (Channel Format, int InlineHeaders) ReadBankChannel(ReadOnlySpan<byte> format, uint id, bool rdr2, int chunkLength)
    {
        int headerSize = rdr2 ? 32 : 20;
        if (format.Length < headerSize)
            throw new InvalidDataException("An RDR2 AWC format chunk is truncated.");
        int inlineHeaders = rdr2 ? ReadUShort(format, 30) : 0;
        if (inlineHeaders > chunkLength - headerSize)
            throw new InvalidDataException("An RDR2 AWC Vorbis header extends outside its chunk.");
        return (new Channel(id, ReadUShort(format, 8), ReadInt(format, 0), (AwcCodec)format[rdr2 ? 28 : 19], default), inlineHeaders);
    }

    static int ReadStreamChannelCount(ReadOnlySpan<byte> format)
    {
        if (format.Length < StreamFormatSize)
            throw new InvalidDataException("The RDR2 AWC stream metadata is truncated.");
        int count = ReadInt(format, 8);
        if (count is < 1 or > 64 || count > (format.Length - StreamFormatSize) / ChannelFormatSize)
            throw new InvalidDataException("The RDR2 AWC stream channel table is invalid.");
        return count;
    }

    static Channel ReadStreamChannel(ReadOnlySpan<byte> format, int index)
    {
        var row = format.Slice(StreamFormatSize + index * ChannelFormatSize, ChannelFormatSize);
        uint id = BinaryPrimitives.ReadUInt32LittleEndian(row) & 0x1FFFFFFF;
        return new Channel(id, ReadUShort(row, 10), ReadInt(row, 4), (AwcCodec)row[12], default);
    }

    static IReadOnlyList<AwcTrack> ReadStream(ReadOnlySpan<byte> format, ReadOnlyMemory<byte> data, AwcContainer.Entry[] entries)
    {
        int channelCount = ReadStreamChannelCount(format);
        int blockCount = ReadInt(format, 0), blockSize = ReadInt(format, 4);
        if (blockCount <= 0 || blockSize <= 0 || (long)blockCount * blockSize < data.Length ||
            (long)(blockCount - 1) * blockSize >= data.Length)
            throw new InvalidDataException("The RDR2 AWC stream block geometry is invalid.");

        var headers = new Dictionary<uint, ReadOnlyMemory<byte>>();
        foreach (var entry in entries)
            if (entry.VorbisHeader is { } header)
                headers.TryAdd(entry.Id, header);
        var channels = new Channel[channelCount];
        for (int i = 0; i < channels.Length; i++)
        {
            var channel = ReadStreamChannel(format, i);
            channels[i] = channel with { Headers = headers.GetValueOrDefault(channel.Id) };
        }

        // The 24-byte block row adds two fields to the compact 16-byte PCM/ADPCM row. The table that matches
        // the stream's advertised sample totals also handles banks where both widths fit in the first block.
        var extended = TryReadSegments(data, blockCount, blockSize, channels.Length, 24);
        var compact = TryReadSegments(data, blockCount, blockSize, channels.Length, 16);
        var segments = extended != null && (compact == null || Distance(extended) <= Distance(compact)) ? extended : compact;
        if (segments == null)
            throw new InvalidDataException("The RDR2 AWC stream channel blocks are invalid.");
        return Array.AsReadOnly(channels.Select((channel, i) => CreateTrack(channel, () => DecodeStream(channel, segments[i]))).ToArray());

        long Distance(List<Segment>[] candidate) => candidate.Select((blocks, i) =>
            Math.Abs(blocks.Sum(segment => (long)segment.Samples - segment.Skip) - channels[i].Samples)).Sum();
    }

    static List<Segment>[]? TryReadSegments(ReadOnlyMemory<byte> data, int blockCount, int blockSize, int channels, int rowSize)
    {
        var result = Enumerable.Range(0, channels).Select(_ => new List<Segment>()).ToArray();
        int tableSize = channels * rowSize;
        for (int i = 0; i < blockCount; i++)
        {
            int offset = i * blockSize;
            var block = data.Slice(offset, Math.Min(blockSize, data.Length - offset));
            if (block.Length < tableSize)
                return null;
            long seekEntries = 0;
            for (int c = 0; c < channels; c++)
            {
                int count = ReadInt(block.Span, c * rowSize + 4);
                if (count < 0)
                    return null;
                seekEntries += count;
            }
            long payload = Align(tableSize + seekEntries * 4, BlockAlignment);
            for (int c = 0; c < channels; c++)
            {
                var row = block.Span.Slice(c * rowSize, rowSize);
                int samples = ReadInt(row, 12), skip = ReadInt(row, 8);
                int encodedBytes = rowSize == 24 ? ReadInt(row, 20) : 0;
                if (skip < 0 || samples < skip || encodedBytes < 0)
                    return null;
                long length = encodedBytes > 0 ? encodedBytes : (long)ReadInt(row, 4) * BlockAlignment;
                if (length == 0 && samples == skip)
                {
                    result[c].Add(new Segment(default, samples, skip));
                    continue;
                }
                if (payload > block.Length || length > block.Length - payload)
                    return null;
                result[c].Add(new Segment(block.Slice((int)payload, (int)length), samples, skip));
                payload += Align(length, 16);
            }
        }
        return result;
    }

    static AwcTrack CreateTrack(Channel channel, Func<short[]> decode)
    {
        var (id, rate, samples, codec, headers) = channel;
        bool canDecode = IsSupported(codec, !headers.IsEmpty);
        return new AwcTrack(id, rate, samples, codec, default, decode: canDecode ? decode : null);
    }

    static bool IsPlayableForSearch(Channel channel, bool headers) =>
        channel.SampleRate > 0 && channel.Samples > 0 && IsSupported(channel.Codec, headers);

    static bool IsSupported(AwcCodec codec, bool vorbisHeaders) =>
        codec is AwcCodec.Pcm16 or AwcCodec.ImaAdpcm || codec == AwcCodec.Vorbis && vorbisHeaders;

    static short[] DecodeStream(Channel channel, List<Segment> segments)
    {
        if (channel.Codec == AwcCodec.Vorbis)
        {
            // When a block advertises leading overlap it repeats the final packet unit of the previous block.
            // Remove the repeated unit and keep the decoder's overlap state across successive blocks.
            var blocks = segments.Select(segment => segment.Skip == 0 ? segment.Data : DropRepeatedUnit(segment.Data));
            return Rdr2Vorbis.Decode(channel.Headers, blocks, channel.SampleRate, channel.Samples);
        }
        var output = new List<short>();
        foreach (var segment in segments)
        {
            if (segment.Samples == segment.Skip)
                continue;
            short[] samples = Decode(channel, segment.Data);
            int start = segment.Skip;
            int count = Math.Min(Math.Min(samples.Length - start, segment.Samples - segment.Skip), channel.Samples - output.Count);
            if (count > 0)
                output.AddRange(samples.AsSpan(start, count));
        }
        return output.ToArray();
    }

    static ReadOnlyMemory<byte> DropRepeatedUnit(ReadOnlyMemory<byte> block) => block.Length >= BlockAlignment
        ? block[BlockAlignment..]
        : throw new InvalidDataException("An RDR2 AWC Vorbis block has a truncated overlap unit.");

    static short[] Decode(Channel channel, ReadOnlyMemory<byte> data) => channel.Codec switch
    {
        AwcCodec.Pcm16 => DecodePcm(data.Span),
        AwcCodec.ImaAdpcm => AwcAdpcm.DecodeBank(data.Span),
        AwcCodec.Vorbis => Rdr2Vorbis.Decode(channel.Headers, [data], channel.SampleRate, channel.Samples),
        _ => throw new NotSupportedException($"RDR2 AWC codec {(byte)channel.Codec} is not supported."),
    };

    static short[] DecodePcm(ReadOnlySpan<byte> data)
    {
        if ((data.Length & 1) != 0)
            throw new InvalidDataException("An RDR2 AWC PCM track ends in a partial sample.");
        var samples = new short[data.Length / 2];
        for (int i = 0; i < samples.Length; i++)
            samples[i] = BinaryPrimitives.ReadInt16LittleEndian(data[(i * 2)..]);
        return samples;
    }

    static short[] Limit(short[] samples, int count) => samples.Length > count ? samples[..count] : samples;
    static int ReadUShort(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
    static int ReadInt(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadInt32LittleEndian(data[offset..]);
    static long Align(long size, int boundary) => (size + boundary - 1) & ~(boundary - 1L);
}
