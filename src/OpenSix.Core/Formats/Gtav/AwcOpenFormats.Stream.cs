using System.Globalization;
using System.Text;

namespace OpenSix.Core.Formats.Gtav;

public static partial class AwcOpenFormats
{
    const byte StreamHeaderKind = 0x48;
    const byte SeekMapKind = 0xA3;
    const int StreamBlockSize = 0x80000;
    const int StreamHeaderSize = 12;
    const int StreamChannelSize = 16;

    sealed record StreamChannel(uint Id, short Headroom, Wave Wave, ReadOnlyMemory<byte>? Events);

    static StreamChannel[] ReadStream(RawEntry[] entries, ReadOnlySpan<byte> key, bool maxPayne3)
    {
        var source = entries.FirstOrDefault(entry => entry.Id == 0);
        if (source?.Get(StreamHeaderKind) is not { } header || source.Get(DataKind) is not { } audio)
            throw new InvalidDataException("An AWC stream requires a channel header and audio payload on its zero-ID entry.");
        foreach (var entry in entries)
        {
            foreach (byte kind in entry.Chunks.Keys)
                if (entry.Id == 0 ? kind is not (StreamHeaderKind or DataKind or SeekMapKind) : kind is not (StreamHeaderKind or EventsKind))
                    throw new NotSupportedException($"OAC export cannot preserve descriptor 0x{kind:X2} on stream entry 0x{entry.Id:X8}.");
            if (entry.Id != 0 && entry.Get(StreamHeaderKind) is { } copy && !copy.Span.SequenceEqual(header.Span))
                throw new NotSupportedException("OAC export cannot preserve a separate channel stream header.");
        }
        var tracks = AwcAdpcm.ReadStreamTracks(header.Span, audio, key, maxPayne3);
        if (header.Length != StreamHeaderSize + tracks.Count * StreamChannelSize)
            throw new NotSupportedException("OAC export cannot preserve extended stream channel metadata.");
        var byId = entries.ToDictionary(entry => entry.Id);
        var ids = new HashSet<uint>();
        var channels = new StreamChannel[tracks.Count];
        for (int i = 0; i < tracks.Count; i++)
        {
            var track = tracks[i];
            int row = StreamHeaderSize + i * StreamChannelSize;
            if (Word(header.Span, row) != track.Id || track.Id == 0 || !ids.Add(track.Id))
                throw new NotSupportedException("OAC streams require distinct nonzero 29-bit channel IDs.");
            if ((Word(header.Span, row + 12) >> 8) != 0)
                throw new NotSupportedException("OAC export cannot preserve extended stream channel metadata.");
            var wave = new Wave((ushort)track.SampleRate, PcmBytes(track.Decode()));
            if (wave.Samples.Length < 4)
                throw new NotSupportedException($"OAC stream channel 0x{track.Id:X8} has fewer than two samples.");
            channels[i] = new StreamChannel(track.Id, unchecked((short)Half(header.Span, row + 8)), wave, byId.GetValueOrDefault(track.Id)?.Get(EventsKind));
        }
        if (entries.Any(entry => entry.Id != 0 && !ids.Contains(entry.Id)))
            throw new NotSupportedException("OAC export cannot preserve entries without a matching stream channel.");
        return channels;
    }

    static void ExportStream(string descriptor, string stem, StreamChannel[] channels, Func<uint, string?>? resolveTrackName, bool maxPayne3)
    {
        var text = new StringBuilder(maxPayne3 ? MaxPayneVersion : Version).Append("\r\n{\r\n\tIsStream true\r\n\tStream\r\n\t{\r\n");
        var files = new List<BundleFile>(channels.Length);
        foreach (var channel in channels)
        {
            string name = ExportName(stem, channel.Id, resolveTrackName);
            text.Append(CultureInfo.InvariantCulture, $"\t\tChannel {name}\r\n\t\t{{\r\n\t\t\tHeadroom {channel.Headroom}\r\n")
                .Append(CultureInfo.InvariantCulture, $"\t\t\tWave {stem}\\{name}.wav\r\n");
            WriteEvents(text, channel.Events);
            text.Append("\t\t}\r\n");
            files.Add(new BundleFile(name + ".wav", channel.Wave));
        }
        text.Append("\t}\r\n}\r\n");
        WriteBundle(descriptor, stem, text.ToString(), files);
    }

    static byte[] ImportStream(string descriptor, IReadOnlyDictionary<string, OacNode> properties, bool maxPayne3)
    {
        if (properties.ContainsKey("Entries") || properties.ContainsKey("DescriptorsInOrder") ||
            !properties.TryGetValue("Stream", out var stream) || stream.Fields.Length != 1 || stream.Children is not { Length: > 0 } nodes)
            throw new InvalidDataException("An OAC stream requires a Stream block with at least one channel.");

        string folder = Path.GetDirectoryName(descriptor)!;
        var ids = new HashSet<uint>();
        var channels = new StreamChannel[nodes.Length];
        for (int i = 0; i < nodes.Length; i++)
        {
            var node = nodes[i];
            if (node.Fields.Length != 2 || !node.Fields[0].Equals("Channel", StringComparison.OrdinalIgnoreCase) || node.Children == null)
                throw new InvalidDataException("An OAC Stream block must contain Channel blocks.");
            uint id = TrackId(node.Fields[1]);
            if (id == 0 || !ids.Add(id))
                throw new InvalidDataException("OAC streams require distinct nonzero channel IDs.");
            var fields = Properties(node.Children, "Headroom", "Wave", "Events");
            short headroom = (short)Integer(fields, "Headroom", short.MinValue, short.MaxValue);
            var wave = ReadWave(OtdFile.ResolveSibling(folder, Value(fields, "Wave"), ".wav"));
            channels[i] = new StreamChannel(id, headroom, wave, ReadEvents(fields));
        }
        return WriteStream(channels.OrderBy(channel => channel.Id).ToArray(), maxPayne3);
    }

    static byte[] WriteStream(StreamChannel[] channels, bool maxPayne3)
    {
        const int frameBytes = AwcAdpcm.FrameSize;
        const int frameSamples = AwcAdpcm.FrameSamples;
        int rowSize = maxPayne3 ? AwcAdpcm.MaxPayneChannelHeaderSize : AwcAdpcm.ChannelHeaderSize;
        int framesPerChannel = 254 / channels.Length;
        int channelTableSize = checked(channels.Length * rowSize);
        if (framesPerChannel == 0 || channelTableSize + channels.Length * framesPerChannel * sizeof(uint) > frameBytes)
            throw new NotSupportedException("The OAC has too many stream channels for an AWC block header.");

        var frames = channels.Select(channel => AwcAdpcm.EncodeBank(channel.Wave.Samples.Span, out _)).ToArray();
        int blockSamples = framesPerChannel * frameSamples;
        int blockCount = 1 + (channels.Max(channel => channel.Wave.Samples.Length / sizeof(short)) - 1) / blockSamples;
        if (blockCount > MaxChunkSize / StreamBlockSize)
            throw new InvalidDataException("The converted AWC stream exceeds its 28-bit descriptor range.");
        var audio = new byte[blockCount * StreamBlockSize];
        var seek = new byte[blockCount * sizeof(uint)];
        for (int b = 0; b < blockCount; b++)
        {
            int sampleOffset = b * blockSamples;
            int frameOffset = b * framesPerChannel * frameBytes;
            PutWord(seek, b * sizeof(uint), (uint)sampleOffset);
            var block = audio.AsSpan(b * StreamBlockSize, StreamBlockSize);
            int blockFrame = 0;
            for (int c = 0; c < channels.Length; c++)
            {
                int count = Math.Clamp(channels[c].Wave.Samples.Length / sizeof(short) - sampleOffset, 0, blockSamples);
                int frameCount = (count + frameSamples - 1) / frameSamples;
                int row = c * rowSize;
                PutWord(block, row, (uint)blockFrame);
                PutWord(block, row + 4, (uint)frameCount);
                PutWord(block, row + 12, (uint)count);
                for (int f = 0; f < frameCount; f++)
                    PutWord(block, channelTableSize + (blockFrame + f) * sizeof(uint), (uint)(sampleOffset + f * frameSamples));
                int bytes = Math.Min(frameCount * frameBytes, frames[c].Length - frameOffset);
                if (bytes > 0)
                    frames[c].AsSpan(frameOffset, bytes).CopyTo(block[((1 + blockFrame) * frameBytes)..]);
                blockFrame += frameCount;
            }
        }

        byte[] header = new byte[StreamHeaderSize + StreamChannelSize * channels.Length];
        PutWord(header, 0, (uint)blockCount);
        PutWord(header, 4, StreamBlockSize);
        PutWord(header, 8, (uint)channels.Length);
        var entries = new OutputEntry[channels.Length + 1];
        var trackChunks = new List<OutputChunk>();
        for (int c = 0; c < channels.Length; c++)
        {
            var channel = channels[c];
            int row = StreamHeaderSize + c * StreamChannelSize;
            PutWord(header, row, channel.Id);
            PutWord(header, row + 4, (uint)channel.Wave.Samples.Length / sizeof(short));
            PutHalf(header, row + 8, unchecked((ushort)channel.Headroom));
            PutHalf(header, row + 10, channel.Wave.Rate);
            header[row + 12] = (byte)AwcCodec.ImaAdpcm;
            var chunks = channel.Events is { } events ? new[] { new OutputChunk(EventsKind, events) } : [];
            entries[c + 1] = new OutputEntry(channel.Id, chunks);
            trackChunks.AddRange(chunks);
        }
        var head = new OutputChunk(StreamHeaderKind, header);
        var data = new OutputChunk(DataKind, audio);
        var seekMap = new OutputChunk(SeekMapKind, seek);
        entries[0] = new OutputEntry(0, [head, data, seekMap]);
        return WriteContainer(entries, [head, seekMap, .. trackChunks, data], AwcContainer.StreamFlag, indexed: !maxPayne3);
    }
}
