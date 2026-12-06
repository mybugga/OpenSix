using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gtav;

/// <summary>GTA V Legacy PC audio containers and their native OAC plus WAV openFormats bundles.</summary>
public static partial class AwcOpenFormats
{
    const string Version = "Version 1 11";
    const string MaxPayneVersion = "Version 1 2";
    const uint Magic = 0x54414441;
    const uint IdMask = 0x1FFFFFFF;
    const int MaxChunkSize = 0x0FFFFFFF;
    const int PeakSampleCount = 4088;
    const byte DataKind = 0x55;
    const byte FormatKind = 0xFA;
    const byte PeakKind = 0x36;
    const byte ClipKind = 0x5C;
    const byte MidiKind = 0x68;
    const byte EventsKind = 0xBD;
    const byte MaxPayneAnimationKind = 0x41;
    const byte MaxPayneMarkerKind = 0x3E;

    const byte Metadata2BKind = 0x2B;
    const byte Metadata5AKind = 0x5A;
    const byte MetadataD9Kind = 0xD9;
    const string Metadata2BProperty = "UNKNOWN_23097A2B";
    const string Metadata5AProperty = "UNKNOWN_E787895A";
    const string MetadataD9Property = "UNKNOWN_252C20D9";

    sealed record Playback(short Headroom, int LoopPoint, ushort LoopBegin, ushort LoopEnd, byte PlayBegin, ushort PlayEnd);
    sealed record Wave(ushort Rate, ReadOnlyMemory<byte> Samples);
    abstract record BankEntry(uint Id);
    sealed record BankMetadata(ReadOnlyMemory<byte>? Items2B, ReadOnlyMemory<byte>? Items5A, ReadOnlyMemory<byte>? ItemsD9);
    sealed record BankTrack(uint Id, Playback Playback, AwcCodec Codec, Wave Wave, ReadOnlyMemory<byte>? Clip, ReadOnlyMemory<byte>? Events,
        bool MaxPayneMarker, BankMetadata? Metadata) : BankEntry(Id);
    sealed record BankMidi(uint Id, ReadOnlyMemory<byte> Midi) : BankEntry(Id);

    public static void Export(string descriptorPath, byte[] awc, ReadOnlySpan<byte> key = default, Func<uint, string?>? resolveTrackName = null) =>
        Export(descriptorPath, awc, key, resolveTrackName, maxPayne3: false);

    public static void ExportMaxPayne3(string descriptorPath, byte[] awc, Func<uint, string?>? resolveTrackName = null) =>
        Export(descriptorPath, awc, default, resolveTrackName, maxPayne3: true);

    static void Export(string descriptorPath, byte[] awc, ReadOnlySpan<byte> key, Func<uint, string?>? resolveTrackName, bool maxPayne3)
    {
        descriptorPath = DescriptorPath(descriptorPath);
        string stem = Path.GetFileNameWithoutExtension(descriptorPath);
        OtdFile.ValidateExportName(stem);
        var (table, entries, encrypted) = ReadContainer(awc, key);
        if ((table.Flags & AwcContainer.StreamFlag) != 0)
        {
            var channels = ReadStream(entries, encrypted ? key : default, maxPayne3);
            ExportStream(descriptorPath, stem, channels, resolveTrackName, maxPayne3);
            return;
        }
        bool inOrder = (table.Flags & AwcContainer.DescriptorsInOrder) != 0;
        var tracks = ReadBank(entries, encrypted ? key : default, maxPayne3);
        var contents = new StringBuilder(maxPayne3 ? MaxPayneVersion : Version).Append("\r\n{\r\n\tIsStream false\r\n\tDescriptorsInOrder ")
            .Append(inOrder ? "true" : "false").Append("\r\n\tEntries\r\n\t{\r\n");
        var files = new List<BundleFile>();
        foreach (var entry in tracks)
        {
            string name = ExportName(stem, entry.Id, resolveTrackName);
            if (entry is BankMidi midi)
            {
                string filename = name + ".midi";
                contents.Append(CultureInfo.InvariantCulture, $"\t\tMidiTrack {name}\r\n\t\t{{\r\n\t\t\tMidi {stem}\\{filename}\r\n\t\t}}\r\n");
                files.Add(new BundleFile(filename, Bytes: midi.Midi));
                continue;
            }
            var track = (BankTrack)entry;
            var playback = track.Playback;
            string compression = track.Codec == AwcCodec.ImaAdpcm ? "ADPCM" : "PCM";
            contents.Append(CultureInfo.InvariantCulture, $"\t\tWaveTrack {name}\r\n\t\t{{\r\n\t\t\tCompression {compression}\r\n")
                .Append(CultureInfo.InvariantCulture, $"\t\t\tHeadroom {playback.Headroom}\r\n\t\t\tLoopPoint {playback.LoopPoint}\r\n")
                .Append(CultureInfo.InvariantCulture, $"\t\t\tLoopBegin {playback.LoopBegin}\r\n\t\t\tLoopEnd {playback.LoopEnd}\r\n")
                .Append(CultureInfo.InvariantCulture, $"\t\t\tPlayBegin {playback.PlayBegin}\r\n\t\t\tPlayEnd {playback.PlayEnd}\r\n")
                .Append(CultureInfo.InvariantCulture, $"\t\t\tWave {stem}\\{name}.wav\r\n");
            files.Add(new BundleFile(name + ".wav", track.Wave));
            string clipProperty = maxPayne3 ? "Anim" : "AnimClip";
            if (track.Clip is { } clip)
            {
                string filename = name + (maxPayne3 ? ".wan" : ".yclip");
                contents.Append("\t\t\t").Append(clipProperty).Append(' ').Append(stem).Append('\\').Append(filename).Append("\r\n");
                files.Add(new BundleFile(filename, Bytes: clip));
            }
            else
                contents.Append("\t\t\t").Append(clipProperty).Append(" null\r\n");
            WriteEvents(contents, track.Events);
            if (maxPayne3)
                contents.Append("\t\t\tUnknownData_3E ").Append(track.MaxPayneMarker ? "true" : "null").Append("\r\n");
            else
            {
                WriteMetadata2B(contents, track.Metadata?.Items2B);
                WriteMetadata5A(contents, track.Metadata?.Items5A);
                WriteMetadataD9(contents, track.Metadata?.ItemsD9);
            }
            contents.Append("\t\t}\r\n");
        }
        contents.Append("\t}\r\n}\r\n");
        WriteBundle(descriptorPath, stem, contents.ToString(), files);
    }

    static (AwcContainer.Table Table, RawEntry[] Entries, bool Encrypted) ReadContainer(byte[] awc, ReadOnlySpan<byte> key)
    {
        if (awc.Length < 16)
            throw new InvalidDataException("The AWC header is truncated.");
        uint magic = Word(awc, 0);
        bool encryptedFile = magic is not (Magic or 0x41444154);
        if (encryptedFile)
        {
            if (key.IsEmpty)
                throw new InvalidDataException("The file has no readable AWC header. Whole-file encrypted audio requires the GTA V AWC key.");
            awc = (byte[])awc.Clone();
            AwcCipher.Decrypt(awc, key);
        }
        var table = AwcContainer.ReadTable(awc, awc.Length);
        if ((table.Flags & 0x00F00000) != 0)
            throw new NotSupportedException($"OAC conversion cannot preserve AWC flag bits 0x{table.Flags & 0x00F00000:X8}.");
        if (table.EntryCount == 0)
            throw new InvalidDataException("An OAC audio container requires at least one entry.");
        bool encrypted = !encryptedFile && (table.Flags & AwcContainer.EncryptedPayloads) != 0;
        if (encrypted && key.IsEmpty)
            throw new NotSupportedException("Encrypted AWC payloads require the GTA V AWC key.");

        var entries = new RawEntry[table.EntryCount];
        var ids = new HashSet<uint>();
        int nextDescriptor = 0;
        for (int i = 0; i < entries.Length; i++)
        {
            uint entry = Word(awc, table.EntryStart + i * 4);
            uint id = entry & IdMask;
            int count = (int)(entry >> 29);
            int first = table.Indexed ? Half(awc, 16 + i * 2) : nextDescriptor;
            if (first > table.DescriptorCount - count)
                throw new InvalidDataException("An AWC entry refers to descriptors outside the table.");
            if (!ids.Add(id))
                throw new InvalidDataException($"The AWC repeats entry ID 0x{id:X8}.");
            nextDescriptor = first + count;
            var chunks = new Dictionary<byte, ReadOnlyMemory<byte>>(count);
            for (int j = 0; j < count; j++)
            {
                ulong packed = BinaryPrimitives.ReadUInt64LittleEndian(awc.AsSpan(table.DescriptorStart + (first + j) * 8));
                byte kind = (byte)(packed >> 56);
                int offset = (int)(packed & MaxChunkSize);
                int size = (int)(packed >> 28) & MaxChunkSize;
                if (offset < table.HeaderSize || size > awc.Length - offset)
                    throw new InvalidDataException($"AWC track 0x{id:X8} has a chunk outside its payload.");
                if (!chunks.TryAdd(kind, awc.AsMemory(offset, size)))
                    throw new InvalidDataException($"AWC track 0x{id:X8} repeats descriptor 0x{kind:X2}.");
            }
            entries[i] = new RawEntry(id, chunks);
        }
        return (table, entries, encrypted);
    }

    static BankEntry[] ReadBank(RawEntry[] entries, ReadOnlySpan<byte> key, bool maxPayne3)
    {
        var tracks = new BankEntry[entries.Length];
        byte animationKind = maxPayne3 ? MaxPayneAnimationKind : ClipKind;
        for (int i = 0; i < entries.Length; i++)
        {
            var (id, chunks) = entries[i];
            if (!maxPayne3 && chunks.TryGetValue(MidiKind, out var midi))
            {
                if (chunks.Count != 1)
                    throw new NotSupportedException($"OAC export cannot preserve additional descriptors on MIDI track 0x{id:X8}.");
                tracks[i] = new BankMidi(id, midi);
                continue;
            }
            foreach (byte kind in chunks.Keys)
            {
                bool supportedExtra = maxPayne3 ? kind == MaxPayneMarkerKind : kind is PeakKind or Metadata2BKind or Metadata5AKind or MetadataD9Kind;
                if (kind is not (FormatKind or DataKind or EventsKind) && kind != animationKind &&
                    !supportedExtra)
                    throw new NotSupportedException($"OAC export cannot preserve descriptor 0x{kind:X2} on AWC track 0x{id:X8}.");
            }
            if (!chunks.TryGetValue(FormatKind, out var waveInfo) || !chunks.TryGetValue(DataKind, out var samples))
                throw new NotSupportedException($"AWC entry 0x{id:X8} is missing wave metadata or audio samples.");
            if (!key.IsEmpty)
            {
                byte[] plain = samples.ToArray();
                AwcCipher.Decrypt(plain, key);
                samples = plain;
            }
            var marker = entries[i].Get(MaxPayneMarkerKind);
            if (marker is { } value && !value.Span.SequenceEqual("1"u8))
                throw new NotSupportedException($"OAC export cannot preserve the 0x3E descriptor on track 0x{id:X8}.");
            var metadata = maxPayne3 ? null : new BankMetadata(entries[i].Get(Metadata2BKind), entries[i].Get(Metadata5AKind), entries[i].Get(MetadataD9Kind));
            tracks[i] = ReadBankTrack(id, waveInfo.Span, samples, entries[i].Get(PeakKind), entries[i].Get(animationKind), entries[i].Get(EventsKind),
                marker.HasValue, metadata, maxPayne3);
        }
        return tracks;
    }

    static BankTrack ReadBankTrack(uint id, ReadOnlySpan<byte> format, ReadOnlyMemory<byte> samples, ReadOnlyMemory<byte>? peaks,
        ReadOnlyMemory<byte>? clip, ReadOnlyMemory<byte>? events, bool marker, BankMetadata? metadata, bool maxPayne3)
    {
        if (format.Length != 20 && (maxPayne3 || format.Length != 24))
            throw new NotSupportedException($"OAC export cannot preserve a {format.Length}-byte wave descriptor on track 0x{id:X8}.");
        var codec = (AwcCodec)format[19];
        if (codec is not (AwcCodec.Pcm16 or AwcCodec.ImaAdpcm))
            throw new NotSupportedException($"OAC export of AWC codec {format[19]} is not supported yet.");
        ushort rate = Half(format, 8);
        if (codec == AwcCodec.ImaAdpcm)
            samples = PcmBytes(maxPayne3 ? AwcAdpcm.DecodeUnframed(samples.Span) : AwcAdpcm.DecodeBank(samples.Span));
        if (rate == 0 || samples.Length == 0 || (samples.Length & 1) != 0)
            throw new InvalidDataException($"AWC track 0x{id:X8} does not contain complete PCM16 audio.");
        if (codec == AwcCodec.Pcm16 && Word(format, 0) != samples.Length / 2u)
            throw new NotSupportedException($"OAC export cannot preserve the sample count of AWC track 0x{id:X8}.");

        if (format.Length == 24 && Half(format, 22) != 0)
            throw new NotSupportedException($"OAC export cannot preserve extended peak metadata on AWC track 0x{id:X8}.");
        // OAC carries the waveform and rebuilds both peak caches from the WAV on import.
        if (peaks is { } data && (data.Length & 1) != 0)
            throw new InvalidDataException($"AWC track 0x{id:X8} has a partial peak sample.");
        var playback = new Playback(unchecked((short)Half(format, 10)), unchecked((int)Word(format, 4)),
            Half(format, 12), Half(format, 14), format[18], Half(format, 16));
        return new BankTrack(id, playback, codec, new Wave(rate, samples), clip, events, marker, metadata);
    }

    static byte[] PcmBytes(ReadOnlySpan<short> decoded)
    {
        var bytes = new byte[checked(decoded.Length * sizeof(short))];
        for (int i = 0; i < decoded.Length; i++)
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * sizeof(short)), decoded[i]);
        return bytes;
    }

    static (ushort First, byte[] Remainder) BuildPeaks(ReadOnlySpan<byte> samples)
    {
        const int bytesPerBlock = PeakSampleCount * sizeof(short);
        ushort first = Peak(samples[..Math.Min(bytesPerBlock, samples.Length)]);
        int blocks = (samples.Length + bytesPerBlock - 1) / bytesPerBlock;
        if (samples.Length / 2 < 8192 || blocks < 3)
            return (first, []);
        var rest = new byte[(blocks - 2) * 2];
        for (int block = 1; block < blocks - 1; block++)
            BinaryPrimitives.WriteUInt16LittleEndian(rest.AsSpan((block - 1) * 2), Peak(samples.Slice(block * bytesPerBlock, bytesPerBlock)));
        return (first, rest);
    }

    static ushort Peak(ReadOnlySpan<byte> samples)
    {
        int peak = 0;
        for (int i = 0; i < samples.Length; i += 2)
            peak = Math.Max(peak, Math.Abs((int)BinaryPrimitives.ReadInt16LittleEndian(samples[i..])));
        return (ushort)Math.Min(peak * 2, ushort.MaxValue);
    }

    static string ExportName(string stem, uint id, Func<uint, string?>? resolveName)
    {
        string? name = resolveName?.Invoke(id) ?? AwcWaveWriter.ResolveTrackName(stem, id);
        if (name != null && !name.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && GtaHash.AwcStreamId(name) == id)
        {
            try
            {
                OtdFile.ValidateExportName(name);
                return name;
            }
            catch (InvalidDataException) { }
        }
        return FormattableString.Invariant($"0x{id:X8}");
    }

    static void WriteBundle(string path, string stem, string contents, IReadOnlyList<BundleFile> files)
    {
        string folder = Path.Combine(Path.GetDirectoryName(path)!, stem);
        if (File.Exists(path) || files.Any(file => File.Exists(Path.Combine(folder, file.Name))))
            throw new IOException("The OAC or one of its companion files already exists. Choose an unused export path.");
        Directory.CreateDirectory(folder);
        OtdFile.RejectLink(folder);
        var created = new List<string>();
        try
        {
            foreach (var file in files)
            {
                using var destination = OpenNew(Path.Combine(folder, file.Name));
                if (file.Wave is { } wave)
                    WriteWave(destination, wave);
                else
                    destination.Write(file.Bytes.Span);
            }
            using var descriptor = OpenNew(path);
            descriptor.Write(Encoding.ASCII.GetBytes(contents));
        }
        catch
        {
            foreach (string file in created)
            {
                try { File.Delete(file); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            throw;
        }

        FileStream OpenNew(string file)
        {
            var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            created.Add(file);
            return stream;
        }
    }

    static string DescriptorPath(string path)
    {
        path = Path.GetFullPath(path);
        return Path.GetExtension(path).Equals(".oac", StringComparison.OrdinalIgnoreCase) ? path :
            throw new ArgumentException("The audio descriptor path must end in .oac.", nameof(path));
    }

    static uint Word(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);
    static ushort Half(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(bytes[offset..]);

    sealed record RawEntry(uint Id, Dictionary<byte, ReadOnlyMemory<byte>> Chunks)
    {
        public ReadOnlyMemory<byte>? Get(byte kind) => Chunks.TryGetValue(kind, out var chunk) ? chunk : (ReadOnlyMemory<byte>?)null;
    }

    sealed record BundleFile(string Name, Wave? Wave = null, ReadOnlyMemory<byte> Bytes = default);
}
