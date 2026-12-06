using System.Buffers.Binary;
using Concentus;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// Reads GTA VI (Xbox Series) AWC audio banks and streams. The container is RAGE's ADAT AWC with RDR2's 32-byte format
/// chunk and 24-byte stream block rows, two new header blocks (flag 0x40, a split offset; flag 0x20, a tag and a second
/// hash per entry), and almost all audio in Opus: raw single-frame packets packed into 2048-byte units as
/// <c>u16 length + packet</c>, encoded from the source PCM unresampled, so the decoded samples play at the format's
/// rate. Each channel is a track, as for other AWC files.
/// </summary>
public static class Gta6Awc
{
    const uint Magic = 0x54414441; // "ADAT"
    const int UnitSize = 2048;
    const int OpusPreSkip = 312;
    const int OpusFrame = 960;
    const byte DataChunk = 0x55, FormatChunk = 0x76, StreamFormatChunk = 0x48;
    const ushort WithIndices = 0x01, Stream = 0x04, Encrypted = 0x08, WithHashes = 0x20, WithSplit = 0x40;

    readonly record struct Chunks(ReadOnlyMemory<byte>? Data, ReadOnlyMemory<byte>? Format, ReadOnlyMemory<byte>? StreamFormat);

    /// <summary>True for an AWC with GTA VI's header, which <see cref="Load"/> reads.</summary>
    public static bool IsGta6(ReadOnlySpan<byte> file) =>
        file.Length >= 16 && BinaryPrimitives.ReadUInt32LittleEndian(file) == Magic && BinaryPrimitives.ReadUInt16LittleEndian(file[4..]) == 1;

    /// <param name="decodeXma">Decodes raw XMA2 packets (data, rate, samples); the few XMA2 sounds stay unplayable without it.</param>
    public static AwcContainer Load(byte[] file, Func<ReadOnlyMemory<byte>, int, int, short[]>? decodeXma = null)
    {
        var (flags, entries) = ReadEntries(file);
        if ((flags & Stream) != 0 || entries.Any(entry => entry.Chunks.StreamFormat.HasValue))
        {
            var stream = entries.FirstOrDefault(entry => entry.Chunks.StreamFormat.HasValue && entry.Chunks.Data.HasValue);
            if (stream.Chunks.StreamFormat is not { } header || stream.Chunks.Data is not { } data)
                throw new InvalidDataException("The GTA VI AWC stream has no stream header and data.");
            return new AwcContainer(true, ReadStream(header.Span, data), maxCombinedChannels: 16);
        }
        var tracks = new List<AwcTrack>();
        foreach (var (id, chunks) in entries)
        {
            if (chunks.Format is not { } format || chunks.Data is not { } audio || format.Length < 32)
                continue;
            var f = format.Span;
            int rate = BinaryPrimitives.ReadUInt16LittleEndian(f[8..]);
            int frames = BinaryPrimitives.ReadInt32LittleEndian(f[12..]);
            byte codec = f[28];
            int channels = Math.Max(1, (int)f[29]);
            if (rate <= 0 || frames < 0)
                continue;
            switch (codec)
            {
                case (byte)AwcCodec.Opus:
                    tracks.AddRange(Channels(id, rate, frames, channels, AwcCodec.Opus,
                        () => DecodeOpus(UnitPackets(audio), channels, frames)));
                    break;
                case (byte)AwcCodec.Pcm16:
                    tracks.AddRange(Channels(id, rate, frames, channels, AwcCodec.Pcm16, () => DecodePcm(audio.Span, channels, frames)));
                    break;
                case (byte)AwcCodec.Xma when channels == 1:
                    tracks.Add(new AwcTrack(id, rate, frames, AwcCodec.Xma, default,
                        decode: decodeXma == null ? null : () => Fit(decodeXma(audio, rate, frames), frames)));
                    break;
                default:
                    // Codec 2 holds spectral (impulse response) data, not audio; others are not used by GTA VI.
                    tracks.Add(new AwcTrack(id, rate, frames, Enum.IsDefined(typeof(AwcCodec), codec) ? (AwcCodec)codec : AwcCodec.Unsupported, default));
                    break;
            }
        }
        return new AwcContainer(false, tracks.AsReadOnly());
    }

    /// <summary>
    /// The header: magic, version 1, flags (0xFF00 and low bits), entry count, header size, then the split offset (0x40),
    /// each entry's first descriptor (0x01), a tag and a second hash per entry (0x20), the entries (id in bits 0–28,
    /// chunk count in 29–31) and the chunk descriptors (type in the top byte, size, then absolute offset in 28 bits each).
    /// </summary>
    static (ushort Flags, (uint Id, Chunks Chunks)[] Entries) ReadEntries(byte[] file)
    {
        if (!IsGta6(file))
            throw new InvalidDataException("This is not a GTA VI AWC file.");
        var span = file.AsSpan();
        ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(span[6..]);
        int count = BinaryPrimitives.ReadInt32LittleEndian(span[8..]);
        int headerSize = BinaryPrimitives.ReadInt32LittleEndian(span[12..]);
        if ((flags & Encrypted) != 0)
            throw new InvalidDataException("Encrypted GTA VI AWC payloads are not supported.");
        int at = 16 + ((flags & WithSplit) != 0 ? 4 : 0);
        int indices = at;
        if ((flags & WithIndices) != 0)
            at += 2 * count;
        if ((flags & WithHashes) != 0)
            at += 4 + 4 * count;
        int entryStart = at, descriptorStart = at + 4 * count;
        if (count < 0 || headerSize > file.Length || descriptorStart > headerSize)
            throw new InvalidDataException("The GTA VI AWC header is truncated.");
        int descriptorCount = (headerSize - descriptorStart) / 8;
        var entries = new (uint, Chunks)[count];
        int next = 0;
        for (int i = 0; i < count; i++)
        {
            uint word = BinaryPrimitives.ReadUInt32LittleEndian(span[(entryStart + 4 * i)..]);
            int chunks = (int)(word >> 29);
            int first = (flags & WithIndices) != 0 ? BinaryPrimitives.ReadUInt16LittleEndian(span[(indices + 2 * i)..]) : next;
            if (first + chunks > descriptorCount)
                throw new InvalidDataException("A GTA VI AWC entry names a missing chunk.");
            ReadOnlyMemory<byte>? data = null, format = null, streamFormat = null;
            for (int c = 0; c < chunks; c++)
            {
                ulong descriptor = BinaryPrimitives.ReadUInt64LittleEndian(span[(descriptorStart + 8 * (first + c))..]);
                int offset = (int)(descriptor & 0x0FFFFFFF), size = (int)((descriptor >> 28) & 0x0FFFFFFF);
                if (offset > file.Length - size)
                    throw new InvalidDataException("A GTA VI AWC chunk extends outside the file.");
                var chunk = file.AsMemory(offset, size);
                switch ((byte)(descriptor >> 56))
                {
                    case DataChunk: data = chunk; break;
                    case FormatChunk: format = chunk; break;
                    case StreamFormatChunk: streamFormat = chunk; break;
                }
            }
            next = first + chunks;
            entries[i] = (word & 0x1FFFFFFF, new Chunks(data, format, streamFormat));
        }
        return (flags, entries);
    }

    /// <summary>
    /// A stream: <c>u32 blocks, u32 block size, u32 rows</c> and a 16-byte row per channel group (id, interleaved
    /// samples, headroom, rate, codec, channels). Each block starts with a 24-byte row header per row (-1, units, skip,
    /// samples, 0, 0) and the start of each unit, then each row's units, from the next 2048-byte boundary. A block's
    /// packets begin <c>skip</c> samples early (the previous block's tail again) and can run past <c>samples</c> (into
    /// the next block's), so only the packets in [skip, samples) of each block make up the continuous stream; the
    /// first block starts at 0 and the last keeps its tail.
    /// </summary>
    static List<AwcTrack> ReadStream(ReadOnlySpan<byte> header, ReadOnlyMemory<byte> data)
    {
        int blocks = BinaryPrimitives.ReadInt32LittleEndian(header);
        int blockSize = BinaryPrimitives.ReadInt32LittleEndian(header[4..]);
        int rows = BinaryPrimitives.ReadInt32LittleEndian(header[8..]);
        if (blocks < 0 || blockSize <= 0 || rows is < 1 or > 64 || header.Length < 12 + 16 * rows)
            throw new InvalidDataException("The GTA VI AWC stream header is invalid.");
        var formats = new (uint Id, int Samples, int Rate, byte Codec, int Channels)[rows];
        for (int r = 0; r < rows; r++)
        {
            var row = header[(12 + 16 * r)..];
            int channels = row[13] is 0 or 0x10 ? 1 : row[13];
            formats[r] = (BinaryPrimitives.ReadUInt32LittleEndian(row) & 0x1FFFFFFF, BinaryPrimitives.ReadInt32LittleEndian(row[4..]),
                BinaryPrimitives.ReadUInt16LittleEndian(row[10..]), row[12], channels);
        }
        var packets = new List<ReadOnlyMemory<byte>>[rows];
        for (int r = 0; r < rows; r++)
            packets[r] = [];
        for (int block = 0; block < blocks; block++)
        {
            int start = block * blockSize;
            if (start >= data.Length)
                break;
            var body = data[start..Math.Min(data.Length, start + blockSize)];
            var span = body.Span;
            long units = 0;
            for (int r = 0; r < rows; r++)
                units += BinaryPrimitives.ReadUInt32LittleEndian(span[(24 * r + 4)..]);
            long at = (24L * rows + 4 * units + UnitSize - 1) & ~(UnitSize - 1L);
            for (int r = 0; r < rows; r++)
            {
                var row = span[(24 * r)..];
                long length = BinaryPrimitives.ReadUInt32LittleEndian(row[4..]) * (long)UnitSize;
                int channels = formats[r].Channels;
                long low = block > 0 ? BinaryPrimitives.ReadUInt32LittleEndian(row[8..]) / channels : 0;
                long high = block < blocks - 1 ? BinaryPrimitives.ReadUInt32LittleEndian(row[12..]) / channels : long.MaxValue;
                if (at + length > body.Length)
                    throw new InvalidDataException("A GTA VI AWC stream block is truncated.");
                if (formats[r].Codec == (byte)AwcCodec.Opus)
                {
                    long position = 0;
                    foreach (var packet in UnitPackets(body.Slice((int)at, (int)length)))
                    {
                        if (position >= low && position < high)
                            packets[r].Add(packet);
                        position += PacketFrames(packet.Span);
                    }
                }
                at += length;
            }
        }
        var tracks = new List<AwcTrack>();
        for (int r = 0; r < rows; r++)
        {
            var (id, samples, rate, codec, channels) = formats[r];
            int frames = samples / channels;
            var rowPackets = packets[r];
            if (codec == (byte)AwcCodec.Opus)
                tracks.AddRange(Channels(id, rate, frames, channels, AwcCodec.Opus, () => DecodeOpus(rowPackets, channels, frames)));
            else
                tracks.Add(new AwcTrack(id, rate, frames, AwcCodec.Unsupported, default));
        }
        return tracks;
    }

    /// <summary>One track per channel, sharing one decode of the interleaved samples.</summary>
    static IEnumerable<AwcTrack> Channels(uint id, int rate, int frames, int channels, AwcCodec codec, Func<short[]> decodeInterleaved)
    {
        if (channels == 1)
        {
            yield return new AwcTrack(id, rate, frames, codec, default, decode: decodeInterleaved);
            yield break;
        }
        var decoded = new Lazy<short[]>(decodeInterleaved);
        for (int channel = 0; channel < channels; channel++)
        {
            int index = channel;
            yield return new AwcTrack(id, rate, frames, codec, default, decode: () =>
            {
                var interleaved = decoded.Value;
                var samples = new short[interleaved.Length / channels];
                for (int i = 0; i < samples.Length; i++)
                    samples[i] = interleaved[i * channels + index];
                return samples;
            });
        }
    }

    /// <summary>The Opus packets of a run of 2048-byte units: each a list of <c>u16 length + packet</c>, zero padded.</summary>
    static List<ReadOnlyMemory<byte>> UnitPackets(ReadOnlyMemory<byte> units)
    {
        var packets = new List<ReadOnlyMemory<byte>>();
        for (int unit = 0; unit < units.Length; unit += UnitSize)
        {
            var bytes = units[unit..Math.Min(units.Length, unit + UnitSize)];
            int at = 0;
            while (at + 2 <= bytes.Length)
            {
                int length = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Span[at..]);
                if (length is 0 or 0xFFFF || at + 2 + length > bytes.Length)
                    break;
                packets.Add(bytes.Slice(at + 2, length));
                at += 2 + length;
            }
        }
        return packets;
    }

    // Frame sizes at 48 kHz by TOC configuration: SILK 10/20/40/60 ms, hybrid 10/20 ms, CELT 2.5/5/10/20 ms.
    static readonly int[] SilkFrames = [480, 960, 1920, 2880], HybridFrames = [480, 960], CeltFrames = [120, 240, 480, 960];

    /// <summary>The frames (per channel, at 48 kHz) an Opus packet holds, from its TOC byte (RFC 6716 §3.1).</summary>
    static int PacketFrames(ReadOnlySpan<byte> packet)
    {
        if (packet.IsEmpty)
            return 0;
        int config = packet[0] >> 3, code = packet[0] & 3;
        int size = config < 12 ? SilkFrames[config & 3] : config < 16 ? HybridFrames[config & 1] : CeltFrames[config & 3];
        int count = code == 0 ? 1 : code is 1 or 2 ? 2 : packet.Length > 1 ? packet[1] & 0x3F : 0;
        return size * count;
    }

    /// <summary>Decodes Opus packets at 48 kHz, drops the encoder's 312-frame lookahead and keeps <paramref name="frames"/>.</summary>
    static short[] DecodeOpus(List<ReadOnlyMemory<byte>> packets, int channels, int frames)
    {
        var decoder = OpusCodecFactory.CreateDecoder(48000, channels);
        var output = new short[(long)Math.Max(0, frames) * channels];
        var buffer = new short[OpusFrame * 6 * channels];
        long skip = (long)OpusPreSkip * channels, written = 0;
        foreach (var packet in packets)
        {
            if (written >= output.Length)
                break;
            int decoded = decoder.Decode(packet.Span, buffer, OpusFrame * 6) * channels;
            int from = (int)Math.Min(skip, decoded);
            skip -= from;
            int count = (int)Math.Min(decoded - from, output.Length - written);
            buffer.AsSpan(from, count).CopyTo(output.AsSpan((int)written));
            written += count;
        }
        return output;
    }

    static short[] DecodePcm(ReadOnlySpan<byte> data, int channels, int frames)
    {
        int count = (int)Math.Min((long)frames * channels, data.Length / 2);
        var samples = new short[(long)frames * channels];
        for (int i = 0; i < count; i++)
            samples[i] = BinaryPrimitives.ReadInt16LittleEndian(data[(2 * i)..]);
        return samples;
    }

    static short[] Fit(short[] samples, int count) => samples.Length == count ? samples : samples.Length > count ? samples[..count] :
        [.. samples, .. new short[count - samples.Length]];
}
