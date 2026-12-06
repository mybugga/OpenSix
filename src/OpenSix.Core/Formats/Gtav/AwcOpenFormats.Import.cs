using System.Buffers.Binary;
using System.Globalization;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gtav;

public static partial class AwcOpenFormats
{
    public static byte[] Import(string descriptorPath) => Import(descriptorPath, maxPayne3: false);

    public static byte[] ImportMaxPayne3(string descriptorPath) => Import(descriptorPath, maxPayne3: true);

    static byte[] Import(string descriptorPath, bool maxPayne3)
    {
        descriptorPath = DescriptorPath(descriptorPath);
        var lines = OtdFile.ReadBlock(descriptorPath, maxPayne3 ? MaxPayneVersion : Version);
        int index = 0;
        var properties = Properties(ReadNodes(lines, ref index, 0), "IsStream", "DescriptorsInOrder", "Entries", "Stream");
        if (Boolean(properties, "IsStream"))
            return ImportStream(descriptorPath, properties, maxPayne3);
        if (properties.ContainsKey("Stream"))
            throw new InvalidDataException("An OAC audio bank cannot contain a Stream block.");
        bool inOrder = Boolean(properties, "DescriptorsInOrder");
        if (!properties.TryGetValue("Entries", out var entries) || entries.Fields.Length != 1 || entries.Children is not { Length: > 0 } tracks)
            throw new InvalidDataException("An OAC audio bank requires an Entries block with at least one track.");
        var output = new List<BankEntry>(tracks.Length);
        var ids = new HashSet<uint>();
        string folder = Path.GetDirectoryName(descriptorPath)!;
        string[] variantFields = maxPayne3 ? ["Anim", "UnknownData_3E"] : ["AnimClip", Metadata2BProperty, Metadata5AProperty, MetadataD9Property];
        foreach (var track in tracks)
        {
            if (track.Fields.Length != 2 || track.Children == null)
                throw new InvalidDataException("Each OAC bank track must have a name and a property block.");
            uint id = TrackId(track.Fields[1]);
            if (!ids.Add(id))
                throw new InvalidDataException($"The OAC repeats track ID 0x{id:X8}.");
            if (!maxPayne3 && track.Fields[0].Equals("MidiTrack", StringComparison.OrdinalIgnoreCase))
            {
                var midi = Properties(track.Children, "Midi");
                string path = OtdFile.ResolveSibling(folder, Value(midi, "Midi"), ".midi");
                output.Add(new BankMidi(id, File.ReadAllBytes(path)));
                continue;
            }
            if (!track.Fields[0].Equals("WaveTrack", StringComparison.OrdinalIgnoreCase))
                throw new NotSupportedException($"OAC import does not support '{track.Fields[0]}' entries on this game profile.");
            var fields = Properties(track.Children, ["Compression", "Headroom", "LoopPoint", "LoopBegin", "LoopEnd", "PlayBegin", "PlayEnd",
                "Wave", "Events", .. variantFields]);
            var codec = Value(fields, "Compression").ToUpperInvariant() switch
            {
                "PCM" => AwcCodec.Pcm16,
                "ADPCM" => AwcCodec.ImaAdpcm,
                string other => throw new NotSupportedException($"OAC import does not support the '{other}' audio compression."),
            };
            string wavePath = OtdFile.ResolveSibling(folder, Value(fields, "Wave"), ".wav");
            var playback = new Playback((short)Integer(fields, "Headroom", short.MinValue, short.MaxValue),
                Integer(fields, "LoopPoint", int.MinValue, int.MaxValue), (ushort)Integer(fields, "LoopBegin", 0, ushort.MaxValue),
                (ushort)Integer(fields, "LoopEnd", 0, ushort.MaxValue), (byte)Integer(fields, "PlayBegin", 0, byte.MaxValue),
                (ushort)Integer(fields, "PlayEnd", 0, ushort.MaxValue));
            bool marker = maxPayne3 && ReadMaxPayneMarker(fields);
            var metadata = maxPayne3 ? null : new BankMetadata(ReadMetadata2B(fields), ReadMetadata5A(fields), ReadMetadataD9(fields));
            output.Add(new BankTrack(id, playback, codec, ReadWave(wavePath), ReadClip(fields, folder, maxPayne3), ReadEvents(fields), marker, metadata));
        }
        return WriteBank(inOrder, output, maxPayne3);
    }

    static uint TrackId(string name)
    {
        if (!name.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return GtaHash.JoaatUtf16(name) & IdMask;
        if (uint.TryParse(name.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint hash))
            return hash & IdMask;
        throw new InvalidDataException($"Invalid OAC wave track ID '{name}'.");
    }

    static byte[] WriteBank(bool inOrder, List<BankEntry> tracks, bool maxPayne3)
    {
        var entries = tracks.OrderBy(track => track.Id).Select(track => new OutputEntry(track.Id, track is BankMidi midi ?
            [new OutputChunk(MidiKind, midi.Midi)] : WriteBankTrack((BankTrack)track, maxPayne3))).ToArray();
        var storedChunks = entries.SelectMany(entry => entry.Chunks);
        if (!inOrder && maxPayne3)
            storedChunks = storedChunks.OrderBy(chunk => chunk.Kind is DataKind or MaxPayneAnimationKind);
        else if (!inOrder)
            storedChunks = storedChunks.OrderBy(chunk => chunk.Kind switch
            {
                PeakKind => 0,
                DataKind => 1,
                Metadata5AKind => 2,
                MetadataD9Kind => 3,
                FormatKind => 4,
                MidiKind => 5,
                EventsKind => 6,
                ClipKind => 7,
                _ => 8,
            });
        return WriteContainer(entries, storedChunks, inOrder ? AwcContainer.DescriptorsInOrder : 0);
    }

    static byte[] WriteContainer(OutputEntry[] entries, IEnumerable<OutputChunk> storedChunks, uint flags, bool indexed = true)
    {
        int descriptorCount = entries.Sum(entry => entry.Chunks.Length);
        if (indexed && descriptorCount > ushort.MaxValue)
            throw new InvalidDataException("The OAC has too many indexed AWC descriptors.");
        int entryStart = checked(16 + (indexed ? 2 * entries.Length : 0));
        int descriptorStart = checked(entryStart + 4 * entries.Length);
        int dataStart = checked(descriptorStart + 8 * descriptorCount);
        int end = dataStart;
        foreach (var chunk in storedChunks)
        {
            if (chunk.Kind == DataKind)
                end = checked((end + 15) & ~15);
            chunk.Offset = end;
            end = checked(end + chunk.Data.Length);
            if (chunk.Offset > MaxChunkSize || chunk.Data.Length > MaxChunkSize)
                throw new InvalidDataException("The converted AWC exceeds its 28-bit descriptor range.");
        }

        var file = new byte[end];
        PutWord(file, 0, Magic);
        PutWord(file, 4, 0xFF000001 | (indexed ? AwcContainer.WithIndices : 0) | flags);
        PutWord(file, 8, (uint)entries.Length);
        PutWord(file, 12, (uint)dataStart);
        int descriptor = 0;
        for (int i = 0; i < entries.Length; i++)
        {
            var (id, chunks) = entries[i];
            if (chunks.Length > 7)
                throw new InvalidDataException($"OAC track 0x{id:X8} exceeds the AWC chunk count limit.");
            if (indexed)
                PutHalf(file, 16 + 2 * i, (ushort)descriptor);
            PutWord(file, entryStart + 4 * i, id | ((uint)chunks.Length << 29));
            foreach (var chunk in chunks)
            {
                ulong value = ((ulong)chunk.Kind << 56) | ((ulong)chunk.Data.Length << 28) | (uint)chunk.Offset;
                BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(descriptorStart + 8 * descriptor), value);
                chunk.Data.Span.CopyTo(file.AsSpan(chunk.Offset));
                descriptor++;
            }
        }
        return file;
    }

    static OutputChunk[] WriteBankTrack(BankTrack track, bool maxPayne3)
    {
        var (headroom, loopPoint, loopBegin, loopEnd, playBegin, playEnd) = track.Playback;
        var samples = track.Wave.Samples;
        int sampleCount = samples.Length / sizeof(short);
        if (track.Codec == AwcCodec.ImaAdpcm)
            samples = maxPayne3 ? AwcAdpcm.EncodeUnframed(samples.Span, out sampleCount) : AwcAdpcm.EncodeBank(samples.Span, out sampleCount);
        var format = new byte[maxPayne3 ? 20 : 24];
        PutWord(format, 0, (uint)sampleCount);
        PutWord(format, 4, unchecked((uint)loopPoint));
        PutHalf(format, 8, track.Wave.Rate);
        PutHalf(format, 10, unchecked((ushort)headroom));
        PutHalf(format, 12, loopBegin);
        PutHalf(format, 14, loopEnd);
        PutHalf(format, 16, playEnd);
        format[18] = playBegin;
        format[19] = (byte)track.Codec;
        var data = new OutputChunk(DataKind, samples);
        var metadata = new OutputChunk(FormatKind, format);
        var chunks = new List<OutputChunk> { data, metadata };
        if (maxPayne3 && track.Clip is { } anim)
            chunks.Add(new OutputChunk(MaxPayneAnimationKind, anim));
        if (track.Events is { } events)
            chunks.Add(new OutputChunk(EventsKind, events));
        if (maxPayne3)
        {
            if (track.MaxPayneMarker)
                chunks.Add(new OutputChunk(MaxPayneMarkerKind, new byte[] { 0x31 }));
        }
        else
        {
            if (track.Clip is { } clip)
                chunks.Add(new OutputChunk(ClipKind, clip));
            var (firstPeak, followingPeaks) = BuildPeaks(track.Wave.Samples.Span);
            PutHalf(format, 20, firstPeak);
            if (followingPeaks.Length != 0)
                chunks.Add(new OutputChunk(PeakKind, followingPeaks));
            if (track.Metadata?.Items2B is { } metadata2B)
                chunks.Add(new OutputChunk(Metadata2BKind, metadata2B));
            if (track.Metadata?.Items5A is { } metadata5A)
                chunks.Add(new OutputChunk(Metadata5AKind, metadata5A));
            if (track.Metadata?.ItemsD9 is { } metadataD9)
                chunks.Add(new OutputChunk(MetadataD9Kind, metadataD9));
        }
        return chunks.ToArray();
    }

    static OacNode[] ReadNodes(IReadOnlyList<string> lines, ref int index, int depth)
    {
        if (depth > 6)
            throw new InvalidDataException("The OAC has too many nested blocks.");
        var nodes = new List<OacNode>();
        while (index < lines.Count)
        {
            string line = lines[index++];
            if (line == "}" && depth != 0)
                return nodes.ToArray();
            if (line is "{" or "}")
                throw new InvalidDataException("The OAC contains an unexpected brace.");
            OacNode[]? children = null;
            if (index < lines.Count && lines[index] == "{")
            {
                index++;
                children = ReadNodes(lines, ref index, depth + 1);
            }
            nodes.Add(new OacNode(line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries), children));
        }
        return depth == 0 ? nodes.ToArray() : throw new InvalidDataException("The OAC has an unclosed block.");
    }

    static Dictionary<string, OacNode> Properties(IEnumerable<OacNode> nodes, params string[] names)
    {
        var properties = new Dictionary<string, OacNode>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in nodes)
        {
            string name = node.Fields[0];
            if (!names.Contains(name, StringComparer.OrdinalIgnoreCase))
                throw new NotSupportedException($"OAC import does not support the '{name}' property.");
            if (!properties.TryAdd(name, node))
                throw new InvalidDataException($"The OAC repeats the '{name}' property.");
        }
        return properties;
    }

    static string Value(IReadOnlyDictionary<string, OacNode> nodes, string name) =>
        nodes.TryGetValue(name, out var node) && node.Children == null && node.Fields.Length == 2 ? node.Fields[1] :
        throw new InvalidDataException($"The OAC requires one value for '{name}'.");

    static bool Boolean(IReadOnlyDictionary<string, OacNode> nodes, string name) => bool.TryParse(Value(nodes, name), out bool value)
        ? value : throw new InvalidDataException($"OAC '{name}' must be true or false.");

    static int Integer(IReadOnlyDictionary<string, OacNode> nodes, string name, int minimum, int maximum) =>
        int.TryParse(Value(nodes, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) && value >= minimum && value <= maximum
            ? value : throw new InvalidDataException($"OAC '{name}' value lies outside its format range.");

    static void PutWord(Span<byte> data, int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data[offset..], value);
    static void PutHalf(Span<byte> data, int offset, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(data[offset..], value);

    sealed record OacNode(string[] Fields, OacNode[]? Children);
    sealed record OutputEntry(uint Id, OutputChunk[] Chunks);
    sealed record OutputChunk(byte Kind, ReadOnlyMemory<byte> Data)
    {
        public int Offset { get; set; }
    }
}
