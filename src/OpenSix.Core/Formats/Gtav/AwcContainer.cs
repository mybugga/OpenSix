using System.Buffers.Binary;
using System.Runtime.ExceptionServices;

namespace OpenSix.Core.Formats.Gtav;

public enum AwcCodec : byte
{
    Pcm16 = 0,
    Pcm16BigEndian = 1,
    ImaAdpcm = 4,
    Xma = 5,
    MpegLayer3 = 7,
    Vorbis = 8,
    /// <summary>GTA VI (Xbox Series): raw Opus packets in 2048-byte units, decoded with Concentus.</summary>
    Opus = 11,
    Unsupported = 255,
}

public enum AwcPlaybackMode
{
    Mono,
    Stereo,
    Multichannel,
}

/// <summary>A bank entry or an individual channel of an AWC stream.</summary>
public sealed class AwcTrack
{
    readonly ReadOnlyMemory<byte> data;
    readonly AwcAdpcm.Segment[]? segments;
    readonly Func<short[]>? decode;

    internal AwcTrack(uint id, int sampleRate, int sampleCount, AwcCodec codec, ReadOnlyMemory<byte> data,
        AwcAdpcm.Segment[]? segments = null, Func<short[]>? decode = null)
    {
        if (sampleRate <= 0 || sampleCount < 0)
            throw new InvalidDataException("An AWC track has invalid sample metadata.");
        Id = id;
        SampleRate = sampleRate;
        SampleCount = sampleCount;
        Codec = codec;
        this.data = data;
        this.segments = segments;
        this.decode = decode;
    }

    public uint Id { get; }
    public int SampleRate { get; }
    /// <summary>The sample count advertised by the track header. ADPCM framing can add a final padding sample.</summary>
    public int SampleCount { get; }
    public AwcCodec Codec { get; }
    public bool CanDecode => decode != null || Codec is AwcCodec.Pcm16 or AwcCodec.Pcm16BigEndian or AwcCodec.ImaAdpcm;

    public short[] Decode()
    {
        if (decode != null)
            return decode();
        return Codec switch
        {
            AwcCodec.Pcm16 or AwcCodec.Pcm16BigEndian => DecodePcm16(),
            AwcCodec.ImaAdpcm => segments == null ? AwcAdpcm.DecodeBank(data.Span) : AwcAdpcm.DecodeStream(data.Span, segments),
            _ => throw new NotSupportedException($"AWC codec {(byte)Codec} is not supported."),
        };
    }

    short[] DecodePcm16()
    {
        if ((data.Length & 1) != 0)
            throw new InvalidDataException("An AWC PCM payload ends in a partial sample.");
        var pcm = new short[data.Length / 2];
        var bytes = data.Span;
        if (Codec == AwcCodec.Pcm16BigEndian)
        {
            for (int i = 0; i < pcm.Length; i++)
                pcm[i] = BinaryPrimitives.ReadInt16BigEndian(bytes[(2 * i)..]);
        }
        else
        {
            for (int i = 0; i < pcm.Length; i++)
                pcm[i] = BinaryPrimitives.ReadInt16LittleEndian(bytes[(2 * i)..]);
        }
        return pcm;
    }
}

/// <summary>A Standard MIDI File stored as an entry in an AWC bank.</summary>
public sealed record AwcMidiTrack(uint Id, int TrackCount, ReadOnlyMemory<byte> Data);

/// <summary>A RAGE audio wave container.</summary>
public sealed class AwcContainer
{
    const uint Magic = 0x54414441; // ADAT
    const uint BigEndianMagic = 0x41444154;
    internal const uint WithIndices = 0x00010000;
    internal const uint DescriptorsInOrder = 0x00020000;
    internal const uint StreamFlag = 0x00040000;
    internal const uint EncryptedPayloads = 0x00080000;
    const byte BlockHeaderKind = 0x48;
    const byte WaveInfoKind = 0xFA;
    const byte Rdr2WaveInfoKind = 0x76;
    const byte VorbisHeaderKind = 0x7F;
    const byte MidiDataKind = 0x68;
    const byte AudioDataKind = 0x55;

    internal readonly record struct Entry(uint Id, ReadOnlyMemory<byte>? StreamInfo, ReadOnlyMemory<byte>? WaveInfo,
        ReadOnlyMemory<byte>? AudioData, ReadOnlyMemory<byte>? Rdr2WaveInfo, ReadOnlyMemory<byte>? VorbisHeader, ReadOnlyMemory<byte>? MidiData);

    internal readonly record struct Chunk(int Offset, int Length);

    internal readonly record struct EntryDescriptor(uint Id, Chunk? StreamInfo, Chunk? WaveInfo,
        Chunk? AudioData, Chunk? Rdr2WaveInfo, Chunk? VorbisHeader, Chunk? MidiData);

    internal readonly record struct Table(uint Flags, int EntryCount, int EntryStart, int HeaderSize, bool BigEndian)
    {
        public bool Indexed => (Flags & WithIndices) != 0;
        public int DescriptorStart => EntryStart + 4 * EntryCount;
        public int DescriptorCount => (HeaderSize - DescriptorStart) / 8;
        public ushort ReadHalf(ReadOnlySpan<byte> bytes) => BigEndian
            ? BinaryPrimitives.ReadUInt16BigEndian(bytes) : BinaryPrimitives.ReadUInt16LittleEndian(bytes);
        public uint ReadWord(ReadOnlySpan<byte> bytes) => BigEndian
            ? BinaryPrimitives.ReadUInt32BigEndian(bytes) : BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        public ulong ReadLong(ReadOnlySpan<byte> bytes) => BigEndian
            ? BinaryPrimitives.ReadUInt64BigEndian(bytes) : BinaryPrimitives.ReadUInt64LittleEndian(bytes);
    }

    readonly Func<string, uint, string?>? trackName;
    readonly int maxCombinedChannels;

    internal AwcContainer(bool isStream, IReadOnlyList<AwcTrack> tracks, Func<string, uint, string?>? trackName = null,
        int maxCombinedChannels = 5, IReadOnlyList<AwcMidiTrack>? midiTracks = null)
    {
        IsStream = isStream;
        Tracks = tracks;
        this.trackName = trackName;
        this.maxCombinedChannels = maxCombinedChannels;
        MidiTracks = midiTracks ?? [];
    }

    public bool IsStream { get; }
    public IReadOnlyList<AwcTrack> Tracks { get; }
    public IReadOnlyList<AwcMidiTrack> MidiTracks { get; }
    public bool CanPlayCombined => IsStream && Tracks.Count >= 2 && Tracks.Count <= maxCombinedChannels &&
        Tracks.All(track => track.CanDecode && track.SampleRate == Tracks[0].SampleRate);

    /// <summary>Resolves the container's own name and known channel suffixes against a track's ID.</summary>
    public string? TrackName(string fileName, int trackIndex) => ResolveTrackName(fileName, Tracks[trackIndex].Id);

    /// <summary>The same container with an extra name source tried before the built-in stem and channel names.</summary>
    public AwcContainer WithTrackNames(Func<string, uint, string?> resolve) =>
        new(IsStream, Tracks, (fileName, id) => resolve(fileName, id) ?? ResolveTrackName(fileName, id), maxCombinedChannels, MidiTracks);

    public string? MidiTrackName(string fileName, int trackIndex) => ResolveTrackName(fileName, MidiTracks[trackIndex].Id);

    string? ResolveTrackName(string fileName, uint id) => trackName == null
        ? AwcWaveWriter.ResolveTrackName(fileName, id)
        : trackName(fileName, id);

    public static AwcContainer Load(byte[] file) => Load(file, default);

    public static AwcContainer Load(byte[] file, ReadOnlySpan<byte> key) => Load(file, key, maxPayne3: false);

    public static AwcContainer LoadMaxPayne3(byte[] file) => Load(file, default, maxPayne3: true);

    public static AwcContainer LoadConsole(byte[] file, ReadOnlySpan<byte> key,
        Func<ReadOnlyMemory<byte>, int, int, short[]>? decodeXma = null) => Load(file, key, maxPayne3: false, console: true, decodeXma);

    /// <summary>Checks for the visible big-endian signature used by console banks.</summary>
    public static bool HasBigEndianHeader(ReadOnlySpan<byte> bytes) => bytes.StartsWith("TADA"u8);

    static AwcContainer Load(byte[] file, ReadOnlySpan<byte> key, bool maxPayne3, bool console = false,
        Func<ReadOnlyMemory<byte>, int, int, short[]>? decodeXma = null)
    {
        if (file.Length < 16)
            throw new InvalidDataException("The AWC header is truncated.");
        bool wholeFileEncrypted = !HasSignature(file);
        if (wholeFileEncrypted)
        {
            CheckWholeFile(file.Length, key);
            file = DecryptWholeFile(file, key);
        }

        var bytes = file.AsSpan();
        var table = ReadTable(bytes, file.Length, allowBigEndian: !maxPayne3);
        if (table.BigEndian && (wholeFileEncrypted || (table.Flags & EncryptedPayloads) != 0))
            throw new NotSupportedException("Encrypted big-endian AWC audio is not supported.");
        var entries = ReadEntries(file, table);

        if ((table.Flags & StreamFlag) != 0 || entries.Any(entry => entry.StreamInfo.HasValue))
        {
            if (table.BigEndian && !console)
                throw new NotSupportedException("Big-endian AWC streams are not supported.");
            // A channel entry can repeat the stream header without owning the audio blocks.
            var sources = entries.Where(entry => entry.StreamInfo.HasValue && entry.AudioData.HasValue).ToArray();
            if (sources.Length != 1)
                throw new InvalidDataException("An AWC stream must contain one entry with a stream header and an audio payload.");
            var source = sources[0];
            var header = source.StreamInfo!.Value.Span;
            var audio = source.AudioData!.Value;
            if (console && AwcXma.IsStream(header))
            {
                if (wholeFileEncrypted || (table.Flags & EncryptedPayloads) != 0)
                    throw new NotSupportedException("Encrypted XMA streams are not supported.");
                return new AwcContainer(true, AwcXma.ReadStreamTracks(header, audio, table, decodeXma));
            }
            if (table.BigEndian && !AwcAdpcm.IsStream(header))
                throw new NotSupportedException("This big-endian AWC stream codec is not supported.");
            var streamKey = wholeFileEncrypted ? default : PayloadKey(table.Flags, key, "streams");
            var channels = AwcMpeg.IsMpegStream(header) ? AwcMpeg.ReadStreamTracks(header, audio, streamKey) :
                AwcAdpcm.ReadStreamTracks(header, audio, streamKey, maxPayne3, table.BigEndian);
            return new AwcContainer(true, channels);
        }

        var bankKey = wholeFileEncrypted ? default : PayloadKey(table.Flags, key, "banks");
        var tracks = new List<AwcTrack>();
        foreach (var entry in entries)
        {
            if (entry.WaveInfo is not { } wave || entry.AudioData is not { } audio)
                continue;
            if (wave.Length < 20)
                throw new InvalidDataException("An AWC wave info chunk is truncated.");
            if (!bankKey.IsEmpty)
            {
                var decoded = audio.ToArray();
                AwcCipher.Decrypt(decoded, bankKey);
                audio = decoded;
            }
            var info = wave.Span;
            var codec = (AwcCodec)info[19];
            int rate = table.ReadHalf(info[8..]);
            int samples = unchecked((int)table.ReadWord(info));
            Func<short[]>? decode = codec switch
            {
                AwcCodec.Xma when decodeXma != null => () => decodeXma(audio, rate, samples),
                AwcCodec.MpegLayer3 => () => AwcMpeg.Decode(audio, rate, samples),
                AwcCodec.ImaAdpcm when maxPayne3 || table.BigEndian => () => AwcAdpcm.DecodeUnframed(audio.Span),
                _ => null,
            };
            tracks.Add(new AwcTrack(entry.Id, rate, samples, codec, audio, decode: decode));
        }
        return new AwcContainer(false, tracks.AsReadOnly());
    }

    internal static Entry[] ReadEntries(byte[] file, Table table) => ReadEntryDescriptors(file, table, file.Length)
        .Select(entry => new Entry(entry.Id, SliceChunk(file, entry.StreamInfo), SliceChunk(file, entry.WaveInfo),
            SliceChunk(file, entry.AudioData), SliceChunk(file, entry.Rdr2WaveInfo), SliceChunk(file, entry.VorbisHeader),
            SliceChunk(file, entry.MidiData))).ToArray();

    static ReadOnlyMemory<byte>? SliceChunk(byte[] file, Chunk? chunk)
    {
        if (chunk is not { } item)
            return null;
        return file.AsMemory(item.Offset, item.Length);
    }

    internal static EntryDescriptor[] ReadEntryDescriptors(ReadOnlySpan<byte> bytes, Table table, long fileLength)
    {
        if (bytes.Length < table.HeaderSize)
            throw new InvalidDataException("The AWC descriptor table is truncated.");
        var entries = new EntryDescriptor[table.EntryCount];
        int descriptorIndex = 0;
        for (int i = 0; i < entries.Length; i++)
        {
            uint packed = table.ReadWord(bytes[(table.EntryStart + 4 * i)..]);
            int chunks = (int)(packed >> 29);
            if (table.Indexed)
                descriptorIndex = table.ReadHalf(bytes[(16 + 2 * i)..]);
            if (descriptorIndex > table.DescriptorCount - chunks)
                throw new InvalidDataException("An AWC entry refers to a descriptor outside the table.");

            Chunk? stream = null, wave = null, audio = null, rdr2Wave = null, vorbis = null, midi = null;
            for (int j = 0; j < chunks; j++, descriptorIndex++)
            {
                ulong descriptor = table.ReadLong(bytes[(table.DescriptorStart + 8 * descriptorIndex)..]);
                int offset = (int)(descriptor & 0x0FFFFFFF);
                int length = (int)((descriptor >> 28) & 0x0FFFFFFF);
                if ((length != 0 && offset < table.HeaderSize) || length > fileLength - offset)
                    throw new InvalidDataException("An AWC chunk extends outside its payload.");
                var contents = new Chunk(offset, length);
                switch (descriptor >> 56)
                {
                    case BlockHeaderKind:
                        stream = contents;
                        break;
                    case WaveInfoKind:
                        wave = contents;
                        break;
                    case AudioDataKind:
                        audio = contents;
                        break;
                    case Rdr2WaveInfoKind:
                        rdr2Wave = contents;
                        break;
                    case VorbisHeaderKind:
                        vorbis = contents;
                        break;
                    case MidiDataKind:
                        midi = contents;
                        break;
                }
            }
            entries[i] = new EntryDescriptor(packed & 0x1FFFFFFF, stream, wave, audio, rdr2Wave, vorbis, midi);
        }
        return entries;
    }

    // With a visible header, the entry table is independent of any encrypted audio payloads.
    internal static uint[] ReadTrackIds(long length, Func<int, int, ReadOnlyMemory<byte>> read, ReadOnlySpan<byte> key = default)
    {
        if (length < 16)
            throw new InvalidDataException("The AWC header is truncated.");
        var header = read(0, 16).Span;
        if (!HasSignature(header))
        {
            CheckWholeFile(length, key);
            var decoded = DecryptWholeFile(read(0, (int)length).Span, key);
            var decryptedTable = ReadTable(decoded, length, allowBigEndian: true);
            return ReadIds(decoded.AsSpan(decryptedTable.EntryStart, 4 * decryptedTable.EntryCount), decryptedTable);
        }

        var table = ReadTable(header, length, allowBigEndian: true);
        return ReadIds(read(table.EntryStart, 4 * table.EntryCount).Span, table);
    }

    static uint[] ReadIds(ReadOnlySpan<byte> entries, Table table)
    {
        var ids = new List<uint>(entries.Length / 4);
        for (int offset = 0; offset < entries.Length; offset += 4)
        {
            uint id = table.ReadWord(entries[offset..]) & 0x1FFFFFFF;
            if (id != 0)
                ids.Add(id);
        }
        return ids.ToArray();
    }

    static ReadOnlySpan<byte> PayloadKey(uint flags, ReadOnlySpan<byte> key, string kind)
    {
        if ((flags & EncryptedPayloads) == 0)
            return default;
        if (key.IsEmpty)
            throw new NotSupportedException($"Encrypted AWC {kind} require the imported GTA V AWC key.");
        return key;
    }

    static bool HasSignature(ReadOnlySpan<byte> bytes) => ReadUInt32(bytes, 0) is Magic or BigEndianMagic;

    static void CheckWholeFile(long length, ReadOnlySpan<byte> key)
    {
        if (key.IsEmpty)
            throw new InvalidDataException("The file has no readable AWC header. Whole-file encrypted audio requires the imported GTA V AWC key.");
        if (key.Length != Crypto.GtaVKeys.AwcKeyLength)
            throw new InvalidDataException("The GTA V AWC key must be 16 bytes.");
        if (length > Array.MaxLength || length % 4 != 0)
            throw new InvalidDataException("The file has no readable AWC header and its size is invalid for whole-file encryption.");
    }

    static byte[] DecryptWholeFile(ReadOnlySpan<byte> file, ReadOnlySpan<byte> key)
    {
        byte[] decoded = file.ToArray();
        AwcCipher.Decrypt(decoded, key);
        return decoded;
    }

    internal static Table ReadTable(ReadOnlySpan<byte> bytes, long length, bool allowBigEndian = false)
    {
        if (bytes.Length < 16)
            throw new InvalidDataException("The AWC header is truncated.");
        uint magic = ReadUInt32(bytes, 0);
        bool bigEndian = magic == BigEndianMagic;
        if (bigEndian && !allowBigEndian)
            throw new NotSupportedException("Big-endian AWC containers are not supported.");
        if (magic != Magic && !bigEndian)
            throw new InvalidDataException("The decrypted file has no readable AWC header.");

        uint flags = ReadHeaderWord(bytes[4..]);
        if ((flags & 0xFFFF) != 1)
            throw new NotSupportedException($"AWC version {flags & 0xFFFF} is not supported.");

        int entries = unchecked((int)ReadHeaderWord(bytes[8..]));
        int headerSize = unchecked((int)ReadHeaderWord(bytes[12..]));
        bool indexed = (flags & WithIndices) != 0;
        int entryWidth = indexed ? 6 : 4;
        if (headerSize < 16 || headerSize > length || entries < 0 || entries > (headerSize - 16) / entryWidth)
            throw new InvalidDataException("The AWC entry table is out of bounds.");

        var table = new Table(flags, entries, 16 + (indexed ? 2 * entries : 0), headerSize, bigEndian);
        if ((headerSize - table.DescriptorStart) % 8 != 0)
            throw new InvalidDataException("The AWC descriptor table is truncated.");
        return table;

        uint ReadHeaderWord(ReadOnlySpan<byte> field) => bigEndian
            ? BinaryPrimitives.ReadUInt32BigEndian(field) : BinaryPrimitives.ReadUInt32LittleEndian(field);
    }

    /// <summary>
    /// Writes a selected track as mono PCM or renders a complete stream using the requested playback mode.
    /// With no track specified, a bank plays its first supported entry.
    /// </summary>
    public void WriteWave(Stream destination, string fileName, AwcPlaybackMode mode, int? trackIndex = null)
    {
        if (!Enum.IsDefined(mode))
            throw new ArgumentOutOfRangeException(nameof(mode));
        if (trackIndex is int index && (index < 0 || index >= Tracks.Count))
            throw new ArgumentOutOfRangeException(nameof(trackIndex));

        if (trackIndex != null || !IsStream || Tracks.Count == 1)
        {
            var track = trackIndex != null ? Tracks[trackIndex.Value] : Tracks.FirstOrDefault(t => t.CanDecode);
            if (track == null)
                throw new NotSupportedException("This AWC has no supported audio tracks.");
            AwcWaveWriter.Write(destination, track.SampleRate, [track.Decode()], AwcPlaybackMode.Mono);
            return;
        }

        if (Tracks.Count < 2 || Tracks.Count > maxCombinedChannels)
            throw new NotSupportedException($"Combined playback supports two to {maxCombinedChannels} channels. Select a channel for this stream.");
        int sampleRate = Tracks[0].SampleRate;
        if (Tracks.Any(t => t.SampleRate != sampleRate))
            throw new NotSupportedException("Combined playback requires channels with the same sample rate.");

        var ordered = Tracks.Count > 5 ? Tracks : AwcWaveWriter.ResolveChannelOrder(fileName, Tracks,
            trackName == null ? null : id => trackName(fileName, id));
        AwcWaveWriter.Write(destination, sampleRate, DecodeAll(ordered), mode);
    }

    /// <summary>
    /// Decodes the tracks side by side (channels decoded together are decoded once); the first failure is thrown. XMA goes
    /// through an external decoder one track at a time.
    /// </summary>
    static short[][] DecodeAll(IReadOnlyList<AwcTrack> tracks)
    {
        if (tracks.Any(track => track.Codec == AwcCodec.Xma))
            return tracks.Select(track => track.Decode()).ToArray();
        var decoding = tracks.Select(track => Task.Run(track.Decode)).ToArray();
        try
        {
            Task.WaitAll(decoding);
        }
        catch (AggregateException)
        {
            ExceptionDispatchInfo.Throw(decoding.First(task => task.IsFaulted).Exception!.InnerExceptions[0]);
        }
        return decoding.Select(task => task.Result).ToArray();
    }

    static uint ReadUInt32(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);
}
