using System.Buffers.Binary;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.GtaIv;

/// <summary>Reads PC GTA IV and EFLC RAGE wave containers and sound banks.</summary>
public static class GtaIvAudio
{
    const int BankHeaderSize = 0x1C;
    const int StreamHeaderSize = 0x30;
    const int TableRowSize = 0x10;
    const int TrackSize = 0x20;
    const int StateHeaderSize = 0x38;
    const int Alignment = 0x800;
    const uint Pcm = 1;
    const uint Ima = 0x400;
    static readonly string[] ChannelSuffixes = ["_L", "_R", "_C", "_LEFT", "_RIGHT", "_CENTER", ".L", ".R", ".C"];

    readonly record struct Header(bool IsStream, int DataOffset, int Blocks, int BlockSize, Track[] Tracks);
    readonly record struct Track(uint Id, uint Codec, int Rate, int Samples, int Size, long Offset, long Info, int InfoSize);
    readonly record struct Segment(int Offset, int ByteCount, int StateIndex);

    public static bool IsAudioName(string name) => Path.GetExtension(name).ToLowerInvariant() is
        ".ivaud" or ".rage_audio_file" or ".rage_sound_bank";

    /// <summary>Archived IV audio normally has no extension. The header must still validate.</summary>
    public static bool IsArchiveAudioCandidate(string name) => Path.GetExtension(name).Length == 0 || IsAudioName(name);

    public static AwcContainer Load(byte[] bytes, IReadOnlyDictionary<uint, string>? names = null)
    {
        var header = ReadHeader(bytes.Length, (offset, count) => bytes.AsMemory((int)offset, count));
        var segments = header.IsStream ? ReadBlocks(bytes, header) : null;
        var tracks = new AwcTrack[header.Tracks.Length];
        for (int index = 0; index < tracks.Length; index++)
        {
            var track = header.Tracks[index];
            var codec = track.Codec switch { Pcm => AwcCodec.Pcm16, Ima => AwcCodec.ImaAdpcm, _ => AwcCodec.Unsupported };
            ReadOnlyMemory<byte> data = default;
            Func<short[]>? decode = null;
            if (header.IsStream && codec != AwcCodec.Unsupported)
            {
                var channel = segments![index];
                decode = () => DecodeStream(bytes, track, channel);
            }
            else if (!header.IsStream && codec != AwcCodec.Unsupported)
            {
                int size = codec == AwcCodec.Pcm16 ? checked(track.Samples * 2) : (int)((track.Samples + 1L) / 2);
                if (size > track.Size)
                    throw new InvalidDataException("A GTA IV bank track is shorter than its sample count.");
                data = bytes.AsMemory(checked(header.DataOffset + (int)track.Offset), size);
                if (codec == AwcCodec.ImaAdpcm)
                {
                    var audio = data;
                    decode = () => DecodeBankIma(audio.Span, track.Samples);
                }
            }
            tracks[index] = new AwcTrack(track.Id, track.Rate, track.Samples, codec, data, decode: decode);
        }
        return new AwcContainer(header.IsStream, Array.AsReadOnly(tracks), (name, id) => ResolveName(name, id, names));
    }

    internal static IEnumerable<uint> ReadTrackIds(long size, Func<long, int, ReadOnlyMemory<byte>> read) =>
        ReadHeader(size, read).Tracks.Select(track => track.Id).Where(id => id != 0);

    internal static string? ResolveName(string fileName, uint id, IReadOnlyDictionary<uint, string>? names)
    {
        string stem = Path.GetFileNameWithoutExtension(fileName);
        if (GtaIvAudioNames.Resolve(names, stem, id) is { } known)
            return known;
        if (GtaHash.JoaatUtf16(stem) == id)
            return stem;
        foreach (string suffix in ChannelSuffixes)
        {
            string candidate = stem + suffix;
            if (GtaHash.JoaatUtf16(candidate) == id)
                return candidate;
        }
        return null;
    }

    static Header ReadHeader(long length, Func<long, int, ReadOnlyMemory<byte>> read)
    {
        CheckRange(0, BankHeaderSize, length);
        var initial = read(0, BankHeaderSize).Span;
        long firstTable = Long(initial, 0);
        if (firstTable is < BankHeaderSize or >= 0x80000)
            throw new InvalidDataException("The GTA IV audio table offset is invalid.");

        bool streaming = firstTable != BankHeaderSize;
        int count = Int(initial, 0x10);
        int dataOffset = Int(initial, 0x18);
        int blockCount = 0, blockSize = 0;
        long tableOffset = firstTable;
        if (streaming)
        {
            CheckRange(0, StreamHeaderSize, length);
            var header = read(0, StreamHeaderSize).Span;
            blockCount = Int(header, 8);
            blockSize = Int(header, 0x0C);
            tableOffset = Long(header, 0x14);
            count = Int(header, 0x24);
            dataOffset = Int(header, 0x2C);
            long blockTable = Long(header, 0x1C);
            if (blockCount <= 0 || blockSize < Alignment || blockSize % Alignment != 0 ||
                tableOffset < StreamHeaderSize || blockTable < StreamHeaderSize)
                throw new InvalidDataException("The GTA IV audio stream layout is invalid.");
            CheckRange(blockTable, blockCount * 8L, dataOffset);
            CheckRange(dataOffset, (long)blockCount * blockSize, length);
        }

        if (count <= 0 || dataOffset < tableOffset || dataOffset > length ||
            count > (dataOffset - tableOffset) / TableRowSize)
            throw new InvalidDataException("The GTA IV audio track table is invalid.");
        int tableSize = count * TableRowSize;
        long details = tableOffset + tableSize;
        var table = read(tableOffset, tableSize).Span;
        var tracks = new Track[count];
        for (int index = 0; index < count; index++)
        {
            var row = table[(index * TableRowSize)..];
            long relative = Long(row, 0);
            int infoSize = Int(row, 0x0C);
            CheckRange(relative, infoSize, dataOffset - details);
            if (infoSize < TrackSize)
                throw new InvalidDataException("A GTA IV audio track header is truncated.");
            long info = details + relative;
            var track = read(info, TrackSize).Span;
            int samples = Int(track, 0x10);
            int size = Int(track, 0x0C);
            int rate = BinaryPrimitives.ReadUInt16LittleEndian(track[0x18..]);
            long offset = Long(track, 0);
            if (rate == 0 || samples < 0 || size < 0)
                throw new InvalidDataException("A GTA IV audio track has invalid sample metadata.");
            if (!streaming)
                CheckRange(offset, size, length - dataOffset);
            tracks[index] = new Track(Word(track, 8), Word(track, 0x1C), rate, samples, size, offset, info, infoSize);
        }
        return new Header(streaming, dataOffset, blockCount, blockSize, tracks);
    }

    static List<Segment>[] ReadBlocks(byte[] bytes, Header header)
    {
        var channels = header.Tracks.Select(_ => new List<Segment>()).ToArray();
        int channelSize = checked(channels.Length * TableRowSize);
        for (int blockIndex = 0; blockIndex < header.Blocks; blockIndex++)
        {
            int blockOffset = header.DataOffset + blockIndex * header.BlockSize;
            var block = bytes.AsSpan(blockOffset, header.BlockSize);
            long channelTable = Long(block, 0);
            if (channelTable < 0x18)
                throw new InvalidDataException("A GTA IV audio block has an invalid channel table.");
            CheckRange(channelTable, channelSize, block.Length);
            var rows = block.Slice((int)channelTable, channelSize);
            long seekTable = channelTable + channelSize;
            long seekCount = 0;
            int pcmSamples = 0;
            for (int i = 0; i < channels.Length; i++)
            {
                var row = rows[(i * TableRowSize)..];
                seekCount = Math.Max(seekCount, (long)Word(row, 0) + Word(row, 4));
                pcmSamples = Math.Max(pcmSamples, Int(row, 0x0C));
            }
            long payload = (seekTable + seekCount * 8 + Alignment - 1) / Alignment * Alignment;
            CheckRange(payload, 0, block.Length);
            for (int i = 0; i < channels.Length; i++)
            {
                var track = header.Tracks[i];
                var row = rows[(i * TableRowSize)..];
                long first = Word(row, 0);
                long offset = payload + first * Alignment;
                if (track.Codec == Pcm)
                {
                    int size = checked(pcmSamples * 2);
                    CheckRange(offset, size, block.Length);
                    channels[i].Add(new Segment(blockOffset + (int)offset, size, 0));
                }
                else if (track.Codec == Ima)
                {
                    long end = first + Word(row, 4);
                    for (long entry = first; entry < end; entry++)
                    {
                        int at = (int)(seekTable + entry * 8);
                        uint start = Word(block, at);
                        uint stop = Word(block, at + 4);
                        long size = ((long)stop - start + 1) / 2;
                        if (stop < start || size is < 0 or > Alignment)
                            throw new InvalidDataException("A GTA IV audio seek entry has invalid sample offsets.");
                        CheckRange(offset, size, block.Length);
                        channels[i].Add(new Segment(blockOffset + (int)offset, (int)size, (int)(start / (2 * Alignment))));
                        offset += size;
                    }
                }
            }
        }
        return channels;
    }

    static short[] DecodeBankIma(ReadOnlySpan<byte> bytes, int samples)
    {
        var output = new short[samples];
        AwcAdpcm.DecodeRaw(bytes, output);
        return output;
    }

    static short[] DecodeStream(byte[] bytes, Track track, IReadOnlyList<Segment> segments)
    {
        bool ima = track.Codec == Ima;
        long available = segments.Sum(segment => (long)segment.ByteCount);
        if (track.Samples > (ima ? 2 * available : available / 2) || track.Samples > Array.MaxLength)
            throw new InvalidDataException("The GTA IV audio stream is shorter than its sample count.");
        int written = 0;
        var output = new short[track.Samples];
        int stateCount = ima && track.InfoSize >= StateHeaderSize ? Int(bytes, (int)track.Info + 0x34) : 0;
        CheckRange(StateHeaderSize, stateCount * 3L, Math.Max(track.InfoSize, StateHeaderSize));
        foreach (var segment in segments)
        {
            var source = bytes.AsSpan(segment.Offset, segment.ByteCount);
            int count = Math.Min(output.Length - written, ima ? source.Length * 2 : source.Length / 2);
            if (ima)
            {
                if (segment.StateIndex >= stateCount)
                    throw new InvalidDataException("A GTA IV audio seek entry refers to a missing ADPCM state.");
                int state = (int)track.Info + StateHeaderSize + segment.StateIndex * 3;
                int predictor = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(state));
                AwcAdpcm.DecodeRaw(source, output.AsSpan(written, count), predictor, bytes[state + 2]);
            }
            else
            {
                for (int i = 0; i < count; i++)
                    output[written + i] = BinaryPrimitives.ReadInt16LittleEndian(source[(i * 2)..]);
            }
            written += count;
            if (written == output.Length)
                return output;
        }
        if (written != output.Length)
            throw new InvalidDataException("The GTA IV audio stream is shorter than its sample count.");
        return output;
    }

    static void CheckRange(long offset, long size, long length)
    {
        if (offset < 0 || size < 0 || offset > length - size)
            throw new InvalidDataException("A GTA IV audio range lies outside its container.");
    }

    static uint Word(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);
    static int Int(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadInt32LittleEndian(bytes[offset..]);
    static long Long(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadInt64LittleEndian(bytes[offset..]);
}
