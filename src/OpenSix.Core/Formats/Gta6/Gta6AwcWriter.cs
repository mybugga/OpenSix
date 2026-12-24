using System.Buffers.Binary;
using Concentus;
using Concentus.Enums;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>A sound to put in a GTA VI AWC: interleaved 16-bit samples at a rate, with their channel count.</summary>
public sealed record Gta6Sound(short[] Samples, int Rate, int Channels)
{
    public int Frames => Samples.Length / Math.Max(1, Channels);

    /// <summary>
    /// A WAV file's sound: PCM of 8, 16, 24 or 32 bits or 32-bit float (WAVE_FORMAT_PCM, IEEE_FLOAT or EXTENSIBLE of
    /// those), any channel count.
    /// </summary>
    public static Gta6Sound ReadWave(byte[] file)
    {
        if (file.Length < 12 || BinaryPrimitives.ReadUInt32LittleEndian(file) != 0x46464952 || BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(8)) != 0x45564157)
            throw new InvalidDataException("This is not a WAV file (no RIFF/WAVE header).");
        int format = 0, channels = 0, rate = 0, bits = 0;
        ReadOnlyMemory<byte> data = default;
        for (int at = 12; at + 8 <= file.Length;)
        {
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(at));
            int length = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(at + 4)), (uint)(file.Length - at - 8));
            var chunk = file.AsMemory(at + 8, length);
            if (type == 0x20746D66 && length >= 16)
            {
                var f = chunk.Span;
                format = BinaryPrimitives.ReadUInt16LittleEndian(f);
                channels = BinaryPrimitives.ReadUInt16LittleEndian(f[2..]);
                rate = (int)BinaryPrimitives.ReadUInt32LittleEndian(f[4..]);
                bits = BinaryPrimitives.ReadUInt16LittleEndian(f[14..]);
                if (format == 0xFFFE && length >= 26)
                    format = BinaryPrimitives.ReadUInt16LittleEndian(f[24..]);
            }
            else if (type == 0x61746164)
                data = chunk;
            at += 8 + length + (length & 1);
        }
        if (channels is < 1 or > 16 || rate is < 1000 or > 384000 || data.IsEmpty)
            throw new InvalidDataException("The WAV file has no usable format or audio data.");
        if (!(format == 1 && bits is 8 or 16 or 24 or 32 || format == 3 && bits == 32))
            throw new NotSupportedException($"The WAV file's sample format (format {format}, {bits} bits) is not read; use 16-bit PCM.");
        int size = bits / 8, count = data.Length / size;
        var samples = new short[count - count % channels];
        var span = data.Span;
        for (int i = 0; i < samples.Length; i++)
        {
            var s = span[(i * size)..];
            samples[i] = format == 3 ? Clamp(BinaryPrimitives.ReadSingleLittleEndian(s) * 32767f)
                : bits switch
                {
                    8 => (short)((s[0] - 128) << 8),
                    16 => BinaryPrimitives.ReadInt16LittleEndian(s),
                    24 => (short)((s[0] | s[1] << 8 | (sbyte)s[2] << 16) >> 8),
                    _ => (short)(BinaryPrimitives.ReadInt32LittleEndian(s) >> 16),
                };
        }
        return new Gta6Sound(samples, rate, channels);
    }

    static short Clamp(float value) => (short)Math.Clamp(MathF.Round(value), short.MinValue, short.MaxValue);

    /// <summary>The sound at another rate (linear interpolation) with another channel count (mixed down, or the first channels repeated).</summary>
    public Gta6Sound Convert(int rate, int channels)
    {
        int frames = Frames;
        // Channels first: down to the average, up by repeating.
        var mixed = new short[frames * channels];
        for (int frame = 0; frame < frames; frame++)
            for (int c = 0; c < channels; c++)
            {
                if (channels < Channels && channels == 1)
                {
                    int sum = 0;
                    for (int k = 0; k < Channels; k++)
                        sum += Samples[frame * Channels + k];
                    mixed[frame] = (short)(sum / Channels);
                }
                else
                    mixed[frame * channels + c] = Samples[frame * Channels + c % Channels];
            }
        if (rate == Rate)
            return new Gta6Sound(mixed, rate, channels);
        long outFrames = Math.Max(1, (long)frames * rate / Rate);
        var resampled = new short[outFrames * channels];
        for (long i = 0; i < outFrames; i++)
        {
            double position = (double)i * Rate / rate;
            long left = (long)position;
            double t = position - left;
            long right = Math.Min(left + 1, frames - 1);
            for (int c = 0; c < channels; c++)
                resampled[i * channels + c] = (short)Math.Round(mixed[left * channels + c] * (1 - t) + mixed[right * channels + c] * t);
        }
        return new Gta6Sound(resampled, rate, channels);
    }
}


/// <summary>
/// Replaces sounds of GTA VI AWC banks (not streams). The new sound is encoded as the bank's own: Opus (raw 960-frame
/// packets in 2048-byte units as <c>u16 length + packet</c>, fed at the sound's rate as if it were 48 kHz, with the 312
/// frames of lookahead the game skips) or 16-bit PCM, and written over the old sound's data, unit table (0xA3: the 48 kHz
/// frame each unit starts at, then the total) and peaks; the format chunk gets the new length. Peaks: per 4096-frame block,
/// twice the largest sample magnitude; the first block's in the format chunk (+26), the following ones but the last in
/// chunk 0x36 (sounds of three or more blocks).
/// </summary>
public static class Gta6AwcWriter
{
    const uint Magic = 0x54414441;
    const int UnitSize = 2048, OpusFrame = 960, OpusPreSkip = 312, PeakBlock = 4096;
    const byte PeakChunk = 0x36, DataChunk = 0x55, FormatChunk = 0x76, UnitTableChunk = 0xA3;
    const ushort WithIndices = 0x01, Stream = 0x04, Encrypted = 0x08, WithHashes = 0x20, WithSplit = 0x40;
    const byte Opus = 11, Pcm16 = 0;

    /// <summary>The sound <paramref name="id"/>'s rate and channels, for converting a new sound to them.</summary>
    public static (int Rate, int Channels) FormatOf(byte[] file, uint id)
    {
        var sound = Find(file, id);
        var f = file.AsSpan(sound.Format.Offset, sound.Format.Size);
        return (BinaryPrimitives.ReadUInt16LittleEndian(f[8..]), Math.Max(1, (int)f[29]));
    }

    /// <summary>
    /// The bank with sound <paramref name="id"/> replaced by <paramref name="sound"/> (already at its rate and channels), the
    /// bank's size unchanged: the game loads a bank into memory of the bank's size (a bank that grew is not loaded at all, seen
    /// 2026-12-10 with audio.rpf's alarms.awc), so the new sound goes in the old one's chunks, at a lower bitrate when it
    /// needs one to fit. A sound too long for them throws <see cref="Gta6SoundTooLongException"/> (saying how long fits), or
    /// with <paramref name="trim"/> is cut to that length.
    /// </summary>
    public static byte[] ReplaceSound(byte[] file, uint id, Gta6Sound sound, bool trim = false)
    {
        var found = Find(file, id);
        var f = file.AsSpan(found.Format.Offset, found.Format.Size);
        int rate = BinaryPrimitives.ReadUInt16LittleEndian(f[8..]), channels = Math.Max(1, (int)f[29]);
        byte codec = f[28];
        if (sound.Rate != rate || sound.Channels != channels)
            throw new ArgumentException($"The sound is {sound.Rate} Hz, {sound.Channels} channel(s); the bank's is {rate} Hz, {channels}.");
        if (codec is not (Opus or Pcm16))
            throw new NotSupportedException($"The sound is in codec {codec}; only Opus and PCM sounds are replaced.");
        // Bitrate like the bank's own sound: its data per frame, as the encoder counts time (48 kHz). Short sounds fill out a
        // whole unit, so the estimate is kept to what the long ones use; lower ones are tried when the sound doesn't fit.
        int oldFrames = BinaryPrimitives.ReadInt32LittleEndian(f[12..]);
        int bitrate = (int)Math.Clamp(oldFrames > 0 ? (long)found.Data.Size * 8 * 48000 / oldFrames : 64000, 32000 * channels, 96000 * channels);
        int lowest = 12000 * channels;
        if (Encode(found, codec, sound, bitrate, lowest) is not { } encoded)
        {
            // The longest start of the sound that fits, at the lowest bitrate.
            int low = 0, high = sound.Frames;
            while (low < high)
            {
                int middle = (low + high + 1) / 2;
                if (Encode(found, codec, Take(sound, middle), lowest, lowest) != null)
                    low = middle;
                else
                    high = middle - 1;
            }
            if (!trim)
                throw new Gta6SoundTooLongException((double)sound.Frames / rate, (double)low / rate);
            sound = Take(sound, low);
            encoded = Encode(found, codec, sound, lowest, lowest)!.Value;
        }
        var (data, table, peaks) = encoded;

        var result = (byte[])file.Clone();
        WriteChunk(result, found, found.Data, data);
        if (found.Table.Index >= 0)
            WriteChunk(result, found, found.Table, table ?? []);
        if (found.Peak.Index >= 0)
            WriteChunk(result, found, found.Peak, peaks.Later);
        SetLength(result.AsSpan(found.Format.Offset, found.Format.Size), sound.Frames, peaks.First);
        return result;
    }

    /// <summary>
    /// A new bank like <paramref name="template"/>, a bank of one Opus or PCM sound (its header, sound ID and names kept),
    /// holding <paramref name="sound"/> (at the template sound's rate and channels), played once, at the template's bitrate, its chunks
    /// as large as the sound needs: for a bank of its own, which is registered with its own size. The chunks keep the
    /// template's order, packed after the header, with the sound data on 128 bytes as the template's.
    /// <paramref name="headroom"/> is what the game takes off the sound's volume, in hundredths of a dB.
    /// </summary>
    public static byte[] SingleSoundBank(byte[] template, Gta6Sound sound, short headroom)
    {
        if (template.Length < 16 || BinaryPrimitives.ReadInt32LittleEndian(template.AsSpan(8)) != 1)
            throw new ArgumentException("The template bank must hold exactly one sound.", nameof(template));
        var found = Find(template, null);
        var f = template.AsSpan(found.Format.Offset, found.Format.Size);
        int rate = BinaryPrimitives.ReadUInt16LittleEndian(f[8..]), channels = Math.Max(1, (int)f[29]);
        byte codec = f[28];
        if (sound.Rate != rate || sound.Channels != channels)
            throw new ArgumentException($"The sound is {sound.Rate} Hz, {sound.Channels} channel(s); the template's is {rate} Hz, {channels}.");
        if (codec is not (Opus or Pcm16) || found.Peak.Index < 0)
            throw new NotSupportedException("The template's sound must be Opus or PCM with a peaks chunk.");
        int oldFrames = BinaryPrimitives.ReadInt32LittleEndian(f[12..]);
        int bitrate = (int)Math.Clamp(oldFrames > 0 ? (long)found.Data.Size * 8 * 48000 / oldFrames : 64000, 32000 * channels, 96000 * channels);
        static Chunk Unlimited(Chunk chunk) => chunk.Index < 0 ? chunk : chunk with { Size = int.MaxValue };
        var room = found with { Peak = Unlimited(found.Peak), Data = Unlimited(found.Data), Table = Unlimited(found.Table) };
        var (data, table, peaks) = Encode(room, codec, sound, bitrate, bitrate)!.Value;
        byte[] format = f.ToArray();
        SetLength(format, sound.Frames, peaks.First);
        // No loop, whatever the template's sound does: the loop start (+4) and its block (+22) as one-shot sounds have them.
        BinaryPrimitives.WriteInt32LittleEndian(format.AsSpan(4), -1);
        BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(22), ushort.MaxValue);
        BinaryPrimitives.WriteInt16LittleEndian(format.AsSpan(10), headroom);

        int headerSize = BinaryPrimitives.ReadInt32LittleEndian(template.AsSpan(12));
        var output = new List<byte>(template.AsSpan(0, headerSize).ToArray());
        var chunks = new[] { (found.Peak, peaks.Later), (found.Table, table ?? []), (found.Format, format), (found.Data, data) }
            .Where(chunk => chunk.Item1.Index >= 0).OrderBy(chunk => chunk.Item1.Offset);
        var places = new List<(Chunk Chunk, int Offset, int Size)>();
        foreach (var (chunk, contents) in chunks)
        {
            if (chunk.Index == found.Data.Index)
                output.AddRange(new byte[(128 - output.Count % 128) % 128]);
            places.Add((chunk, output.Count, contents.Length));
            output.AddRange(contents);
        }
        byte[] result = [.. output];
        foreach (var (chunk, offset, size) in places)
            SetDescriptor(result, found.Descriptors + 8 * chunk.Index, offset, size);
        return result;
    }

    // The format chunk's lengths (frames +0 and +12, last frame +24) and the first 4096-frame block's peak (+26).
    static void SetLength(Span<byte> format, int frames, ushort firstPeak)
    {
        BinaryPrimitives.WriteInt32LittleEndian(format, frames);
        BinaryPrimitives.WriteInt32LittleEndian(format[12..], frames);
        BinaryPrimitives.WriteUInt16LittleEndian(format[24..], (ushort)Math.Max(0, frames - 1));
        BinaryPrimitives.WriteUInt16LittleEndian(format[26..], firstPeak);
    }

    static Gta6Sound Take(Gta6Sound sound, int frames) => sound with { Samples = sound.Samples[..(frames * sound.Channels)] };

    /// <summary>
    /// The sound encoded for the bank (data, unit table, peaks) at the first bitrate from <paramref name="bitrate"/> down to
    /// <paramref name="lowest"/> that fits the old sound's chunks; null when none does.
    /// </summary>
    static (byte[] Data, byte[]? Table, (ushort First, byte[] Later) Peaks)? Encode(Found found, byte codec, Gta6Sound sound, int bitrate, int lowest)
    {
        var peaks = Peaks(sound);
        var rest = new byte[2 * Math.Max(0, peaks.Length - 2)];
        for (int i = 1; i < peaks.Length - 1; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(rest.AsSpan(2 * (i - 1)), peaks[i]);
        // Sounds of three or more 4096-frame blocks keep their peaks in a chunk of their own, which a short sound has no room for.
        if (rest.Length > (found.Peak.Index >= 0 ? found.Peak.Size : 0))
            return null;
        var peakData = (peaks.Length > 0 ? peaks[0] : (ushort)0, rest);
        if (codec == Pcm16)
        {
            var pcm = new byte[sound.Samples.Length * 2];
            for (int i = 0; i < sound.Samples.Length; i++)
                BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(2 * i), sound.Samples[i]);
            return pcm.Length <= found.Data.Size ? (pcm, null, peakData) : null;
        }
        while (true)
        {
            var (data, unitStarts) = EncodeOpus(sound, bitrate);
            if (data.Length <= found.Data.Size)
            {
                byte[]? table = null;
                if (found.Table.Index >= 0)
                {
                    table = new byte[4 * unitStarts.Count];
                    for (int i = 0; i < unitStarts.Count; i++)
                        BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(4 * i), (uint)unitStarts[i]);
                    if (table.Length > found.Table.Size)
                        return null;
                }
                return (data, table, peakData);
            }
            if (bitrate <= lowest)
                return null;
            bitrate = Math.Max(lowest, bitrate * 3 / 4);
        }
    }

    // A chunk's new contents in its old place (zeros after them), its descriptor given their size.
    static void WriteChunk(byte[] file, Found found, Chunk chunk, byte[] contents)
    {
        contents.CopyTo(file, chunk.Offset);
        Array.Clear(file, chunk.Offset + contents.Length, chunk.Size - contents.Length);
        SetDescriptor(file, found.Descriptors + 8 * chunk.Index, chunk.Offset, contents.Length);
    }

    /// <summary>Per 4096-frame block, twice the largest sample magnitude of any channel (at most 65535).</summary>
    static ushort[] Peaks(Gta6Sound sound)
    {
        int frames = sound.Frames, channels = sound.Channels;
        var peaks = new ushort[(frames + PeakBlock - 1) / PeakBlock];
        for (int block = 0; block < peaks.Length; block++)
        {
            int largest = 0;
            int end = Math.Min(frames, (block + 1) * PeakBlock) * channels;
            for (int i = block * PeakBlock * channels; i < end; i++)
                largest = Math.Max(largest, Math.Abs((int)sound.Samples[i]));
            peaks[block] = (ushort)Math.Min(65535, 2 * largest);
        }
        return peaks;
    }

    static void SetDescriptor(byte[] file, int at, long offset, long size)
    {
        ulong descriptor = BinaryPrimitives.ReadUInt64LittleEndian(file.AsSpan(at));
        descriptor = (descriptor & 0xFF00_0000_0000_0000UL) | (ulong)(size & 0x0FFFFFFF) << 28 | (ulong)(offset & 0x0FFFFFFF);
        BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(at), descriptor);
    }

    // Opus packets of 960 frames (the sound's own rate fed as 48 kHz), lookahead padded to the 312 frames the game skips,
    // packed into 2048-byte units; with the 48 kHz frame each unit starts at, and the total.
    static (byte[] Data, List<long> UnitStarts) EncodeOpus(Gta6Sound sound, int bitrate)
    {
        int channels = sound.Channels;
        var encoder = OpusCodecFactory.CreateEncoder(48000, channels, OpusApplication.OPUS_APPLICATION_AUDIO);
        encoder.Bitrate = bitrate;
        encoder.UseVBR = true;
        encoder.Complexity = 10;
        int lead = Math.Max(0, OpusPreSkip - encoder.Lookahead);
        int total = lead + sound.Frames + encoder.Lookahead + OpusFrame;
        total = (total + OpusFrame - 1) / OpusFrame * OpusFrame;
        var input = new short[(long)total * channels];
        sound.Samples.CopyTo(input, lead * channels);
        var units = new MemoryStream();
        var unit = new byte[UnitSize];
        int used = 0;
        long frame = 0;
        var starts = new List<long> { 0 };
        var packet = new byte[4000];
        for (int at = 0; at < total; at += OpusFrame)
        {
            int length = encoder.Encode(input.AsSpan(at * channels, OpusFrame * channels), OpusFrame, packet, packet.Length);
            if (length <= 0 || length > UnitSize - 2)
                throw new InvalidOperationException("The Opus encoder made a packet that doesn't fit a unit.");
            if (used + 2 + length > UnitSize)
            {
                units.Write(unit);
                Array.Clear(unit);
                used = 0;
                starts.Add(frame);
            }
            BinaryPrimitives.WriteUInt16LittleEndian(unit.AsSpan(used), (ushort)length);
            packet.AsSpan(0, length).CopyTo(unit.AsSpan(used + 2));
            used += 2 + length;
            frame += OpusFrame;
        }
        units.Write(unit);
        starts.Add(frame);
        return (units.ToArray(), starts);
    }

    readonly record struct Chunk(int Index, int Offset, int Size);

    /// <summary>A sound's entry and its chunks (Index -1 when it has none); where the header's blocks start (Indices -1 without).</summary>
    readonly record struct Found(int Entry, int First, int Chunks, Chunk Peak, Chunk Data, Chunk Format, Chunk Table, int Indices, int Entries, int Descriptors);

    // The sound `id` of the bank, or its first sound for null.
    static Found Find(byte[] file, uint? id)
    {
        var span = file.AsSpan();
        if (file.Length < 16 || BinaryPrimitives.ReadUInt32LittleEndian(span) != Magic || BinaryPrimitives.ReadUInt16LittleEndian(span[4..]) != 1)
            throw new InvalidDataException("This is not a GTA VI AWC file.");
        ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(span[6..]);
        if ((flags & Encrypted) != 0)
            throw new NotSupportedException("The AWC's payload is encrypted.");
        if ((flags & Stream) != 0)
            throw new NotSupportedException("This AWC is a stream (music, long speech); only sound banks are replaced so far.");
        if ((flags & WithIndices) == 0)
            throw new NotSupportedException("The AWC has no descriptor indices.");
        int count = BinaryPrimitives.ReadInt32LittleEndian(span[8..]);
        int headerSize = BinaryPrimitives.ReadInt32LittleEndian(span[12..]);
        int at = 16 + ((flags & WithSplit) != 0 ? 4 : 0);
        int indices = at;
        at += 2 * count;
        if ((flags & WithHashes) != 0)
            at += 4 + 4 * count;
        int entries = at, descriptors = at + 4 * count;
        if (count < 0 || descriptors > headerSize || headerSize > file.Length)
            throw new InvalidDataException("The GTA VI AWC header is truncated.");
        for (int i = 0; i < count; i++)
        {
            uint word = BinaryPrimitives.ReadUInt32LittleEndian(span[(entries + 4 * i)..]);
            if (id != null && (word & 0x1FFFFFFF) != id)
                continue;
            int chunks = (int)(word >> 29);
            int first = BinaryPrimitives.ReadUInt16LittleEndian(span[(indices + 2 * i)..]);
            Chunk none = new(-1, -1, 0), peak = none, data = none, format = none, table = none;
            for (int c = 0; c < chunks; c++)
            {
                int index = first + c;
                ulong descriptor = BinaryPrimitives.ReadUInt64LittleEndian(span[(descriptors + 8 * index)..]);
                var chunk = new Chunk(index, (int)(descriptor & 0x0FFFFFFF), (int)((descriptor >> 28) & 0x0FFFFFFF));
                switch ((byte)(descriptor >> 56))
                {
                    case PeakChunk: peak = chunk; break;
                    case DataChunk: data = chunk; break;
                    case FormatChunk: format = chunk; break;
                    case UnitTableChunk: table = chunk; break;
                }
            }
            if (data.Index < 0 || format.Index < 0 || format.Size < 32)
                throw new InvalidDataException($"Sound 0x{id:X} has no data or format chunk.");
            return new Found(i, first, chunks, peak, data, format, table, indices, entries, descriptors);
        }
        throw new InvalidDataException($"The bank has no sound 0x{id:X}.");
    }
}

/// <summary>A new sound longer than the old one's place in its bank holds, even at the lowest bitrate.</summary>
public sealed class Gta6SoundTooLongException(double seconds, double fitSeconds) : InvalidOperationException(
    $"The new sound is {seconds:0.##} s; this sound's place in the bank holds {fitSeconds:0.##} s of it (the game loads a " +
    "bank into memory of the bank's own size, so a bank can't grow).")
{
    public double Seconds { get; } = seconds;
    public double FitSeconds { get; } = fitSeconds;
}
