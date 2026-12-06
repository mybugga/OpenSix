using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// The decoded channels of a GTA VI animation. Sequences are packed as GTA V's (kinds 0-5 and 7 read the same and share
/// <see cref="YcdMotion"/>'s readers), with eleven channel kinds: kind 8 marks a quaternion whose four components are all
/// stored and which the game normalizes, and kinds 9 and 10 are lane-coded floats (4 and 8 lanes).
/// </summary>
public sealed class Gta6AnimationMotion
{
    const int ChannelKinds = 11;

    readonly Gta6Animation animation;
    readonly Sequence[] sequences;
    readonly int[] starts;

    internal Gta6AnimationMotion(Gta6Animation animation, (byte[] Data, SequenceHeader Header)[] data)
    {
        this.animation = animation;
        if (data.Length == 0 || animation.FrameCount == 0)
            throw new InvalidDataException("The GTA VI animation has no playable frame sequence.");
        sequences = new Sequence[data.Length];
        starts = new int[data.Length];
        // Consecutive sequences share their boundary frame, which is read from the earlier one.
        int frames = 0;
        for (int i = 0; i < data.Length; i++)
        {
            sequences[i] = new Sequence(data[i].Data, data[i].Header, animation.Tracks);
            starts[i] = i == 0 ? 0 : frames - 1;
            frames = starts[i] + data[i].Header.FrameCount;
        }
        if (frames != animation.FrameCount)
            throw new InvalidDataException($"The GTA VI animation's sequences hold {frames} frames, but its header says {animation.FrameCount}.");
    }

    public IReadOnlyList<Gta6AnimationTrack> Tracks => animation.Tracks;
    public int FrameCount => animation.FrameCount;

    /// <summary>
    /// A stored frame's value: a quaternion as (x, y, z, w), a vector or a float in the first components, the rest zero.
    /// </summary>
    public Vector4 ReadFrame(int track, int frame)
    {
        if ((uint)track >= (uint)Tracks.Count)
            throw new ArgumentOutOfRangeException(nameof(track));
        frame = Math.Clamp(frame, 0, FrameCount - 1);
        int index = 0;
        while (index < sequences.Length - 1 && frame >= starts[index] + sequences[index].FrameCount)
            index++;
        return sequences[index].Read(track, frame - starts[index]);
    }

    /// <summary>Interpolates the track in animation time, clamped to the playable range; quaternions are slerped.</summary>
    public Vector4 Sample(int track, float time)
    {
        if (!float.IsFinite(time))
            throw new ArgumentOutOfRangeException(nameof(time));
        float frame = animation.Duration > 0 ? Math.Clamp(time / animation.Duration, 0, 1) * (FrameCount - 1) : 0;
        int first = (int)frame;
        Vector4 a = ReadFrame(track, first), b = ReadFrame(track, Math.Min(first + 1, FrameCount - 1));
        float ratio = frame - first;
        if (Tracks[track].Format != Gta6AnimationTrack.QuaternionFormat)
            return Vector4.Lerp(a, b, ratio);
        var value = Quaternion.Slerp(ToQuaternion(a), ToQuaternion(b), ratio);
        return new Vector4(value.X, value.Y, value.Z, value.W);
    }

    static Quaternion ToQuaternion(Vector4 value)
    {
        float magnitude = value.LengthSquared();
        return magnitude > 1e-10f && float.IsFinite(magnitude)
            ? Quaternion.Normalize(new Quaternion(value.X, value.Y, value.Z, value.W)) : Quaternion.Identity;
    }

    /// <summary>
    /// A sequence's 0x20-byte header: +04 data length, +0C frame offset (the parameter block's size), +10 end of the
    /// channel table from the header's start, +16 frames, +18 frame size, +1C kind-4 bits per frame, +1E channel kinds.
    /// </summary>
    internal readonly struct SequenceHeader
    {
        public SequenceHeader(ReadOnlySpan<byte> header)
        {
            DataLength = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(header[4..]), int.MaxValue);
            FrameOffset = BinaryPrimitives.ReadUInt32LittleEndian(header[0xC..]);
            TableEnd = BinaryPrimitives.ReadUInt32LittleEndian(header[0x10..]);
            FrameCount = BinaryPrimitives.ReadUInt16LittleEndian(header[0x16..]);
            FrameSize = BinaryPrimitives.ReadUInt16LittleEndian(header[0x18..]);
            QuantizedBits = BinaryPrimitives.ReadUInt16LittleEndian(header[0x1C..]);
            Kinds = header[0x1E];
        }

        public int DataLength { get; }
        public uint FrameOffset { get; }
        public uint TableEnd { get; }
        public int FrameCount { get; }
        public int FrameSize { get; }
        public int QuantizedBits { get; }
        public int Kinds { get; }
    }

    // Data: [channel parameters][frames: count × frame size][channel table: 11 u16 counts, then each kind's u16 keys
    // (track << 2 | component), padded to 4][root-motion references, not read].
    sealed class Sequence
    {
        readonly byte[] data;
        readonly int frameOffset, frameSize;
        readonly IReadOnlyList<Gta6AnimationTrack> tracks;
        readonly YcdMotion.Channel?[,] channels;
        readonly (int Kind, int Component)[] derived;

        public int FrameCount { get; }

        public Sequence(byte[] data, SequenceHeader header, IReadOnlyList<Gta6AnimationTrack> tracks)
        {
            this.data = data;
            this.tracks = tracks;
            frameOffset = (int)Math.Min(header.FrameOffset, int.MaxValue);
            frameSize = header.FrameSize;
            FrameCount = header.FrameCount;
            if (header.Kinds != ChannelKinds)
                throw new InvalidDataException($"A GTA VI animation sequence has {header.Kinds} channel kinds instead of {ChannelKinds}.");
            long tablePosition = frameOffset + (long)frameSize * FrameCount;
            if (FrameCount == 0 || frameOffset > data.Length || tablePosition + ChannelKinds * 2 > data.Length)
                throw new InvalidDataException("A GTA VI animation sequence has an invalid header.");
            int table = (int)tablePosition;
            int item = table + ChannelKinds * 2;
            int frameBit = 0, quantizedBits = 0;
            var parameters = new YcdMotion.Parameters(data.AsSpan(0, frameOffset));
            channels = new YcdMotion.Channel?[tracks.Count, 4];
            derived = new (int, int)[tracks.Count];
            Array.Fill(derived, (-1, -1));
            for (int kind = 0; kind < ChannelKinds; kind++)
            {
                int count = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(table + kind * 2));
                if ((long)item + count * 2 > data.Length)
                    throw new InvalidDataException("A GTA VI animation channel table is truncated.");
                for (int i = 0; i < count; i++)
                {
                    int key = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(item + i * 2));
                    int track = key >> 2, component = key & 3;
                    if (track >= tracks.Count)
                        throw new InvalidDataException("A GTA VI animation channel refers to an unknown track.");
                    if (kind is 7 or 8)
                    {
                        derived[track] = (kind, component);
                        continue;
                    }
                    var channel = kind is 9 or 10 ? ReadLaneChannel(kind, ref parameters) : YcdMotion.ReadChannel(kind, frameBit, FrameCount, ref parameters);
                    frameBit += channel.Width;
                    if (kind == 4)
                        quantizedBits += channel.Width;
                    channels[track, component] = channel;
                }
                item += ((count + 3) & ~3) * 2;
            }
            if (parameters.Position != frameOffset)
                throw new InvalidDataException("A GTA VI animation sequence's channel parameters do not fill their block.");
            // The header's bits per frame count the quantized (kind 4) channels only.
            if (quantizedBits != header.QuantizedBits || frameBit > frameSize * 8)
                throw new InvalidDataException("A packed GTA VI animation frame does not match its channels.");
            if (item + 0x20 != header.TableEnd)
                throw new InvalidDataException("A GTA VI animation channel table does not end where its header says.");
        }

        // Kinds 9 and 10: u32 words (with this 4-word header), u32 widths, f32 scale, f32 bias, then the coded stream.
        YcdMotion.Channel ReadLaneChannel(int kind, ref YcdMotion.Parameters parameters)
        {
            uint size = parameters.UInt();
            uint widths = parameters.UInt();
            float scale = parameters.Float(), bias = parameters.Float();
            if (size < 4)
                throw new InvalidDataException("A GTA VI lane-coded channel is shorter than its header.");
            var values = ReadLanes(parameters.ReadWords(size - 4), FrameCount, widths, kind == 10 ? 8 : 4);
            var decoded = new float[values.Length];
            for (int i = 0; i < values.Length; i++)
                decoded[i] = (float)(values[i] * (double)scale + bias);
            return new YcdMotion.Channel(kind, 0, 0, LinearValues: decoded);
        }

        public Vector4 Read(int track, int frame)
        {
            frame = Math.Clamp(frame, 0, FrameCount - 1);
            if (channels[track, 0] is { Kind: 0 or 1 } constant)
                return constant.Constant;
            int start = (frameOffset + frameSize * frame) * 8;
            Span<float> values = stackalloc float[4];
            Span<bool> stored = stackalloc bool[4];
            for (int i = 0; i < 4; i++)
                if (channels[track, i] is { } channel)
                {
                    values[i] = channel.Read(data, start, frame);
                    stored[i] = true;
                }

            var (kind, missing) = derived[track];
            if (kind == 8 && stored[0] && stored[1] && stored[2] && stored[3])
            {
                // Kind 8: all four components are stored and the game normalizes the quaternion.
                var value = new Vector4(values[0], values[1], values[2], values[3]);
                float length = value.Length();
                return length > 0 ? value / length : new Vector4(0, 0, 0, 1);
            }
            if (kind >= 0)
            {
                // Kind 7 (and a kind-8 track missing a component): three stored components, the fourth derived as
                // √(1 - |v|²) ≥ 0 at the marked index; a vector longer than 1 is normalized first.
                Span<float> three = stackalloc float[3];
                for (int i = 0, j = 0; i < 4 && j < 3; i++)
                    if (kind == 7 || i != missing)
                        three[j++] = values[i];
                float squared = three[0] * three[0] + three[1] * three[1] + three[2] * three[2];
                if (squared > 1)
                {
                    float scale = 1 / MathF.Sqrt(squared);
                    for (int i = 0; i < 3; i++)
                        three[i] *= scale;
                    squared = 1;
                }
                Span<float> result = stackalloc float[4];
                for (int i = 0, j = 0; i < 4; i++)
                    result[i] = i == missing ? MathF.Sqrt(1 - squared) : three[j++];
                return new Vector4(result[0], result[1], result[2], result[3]);
            }

            int components = tracks[track].ComponentCount;
            if (components == 4 && !stored[3])
                values[3] = 1;
            for (int i = components; i < 4; i++)
                values[i] = 0;
            return new Vector4(values[0], values[1], values[2], values[3]);
        }
    }

    /// <summary>
    /// Decodes a lane-coded channel (kind 10 with 8 lanes, kind 9 with 4) to its integer values. Frames are coded in chunks
    /// of 64 as second differences: after the chunks' bit offsets and start values come unary width codes, one per group of
    /// <paramref name="lanes"/> frames, and the stream ends with a table of rows × lanes u32, lane j's bits being u32 j of
    /// every row. Each lane gives one frame of the group as a zig-zag number of the group's width.
    /// </summary>
    internal static long[] ReadLanes(ReadOnlySpan<byte> data, int frames, uint widths, int lanes)
    {
        int offsetWidth = YcdMotion.Width(widths & 0xFF), startWidth = YcdMotion.Width((widths >> 8) & 0xFF);
        int rows = (int)(widths >> 16);
        int chunks = (frames + 63) / 64;
        long table = data.Length - 4L * lanes * rows;
        if (table < 0)
            throw new InvalidDataException("A GTA VI lane table is larger than its channel.");
        var laneBits = new byte[lanes][];
        for (int lane = 0; lane < lanes; lane++)
        {
            laneBits[lane] = new byte[4 * rows];
            for (int row = 0; row < rows; row++)
                data.Slice((int)table + 4 * (lanes * row + lane), 4).CopyTo(laneBits[lane].AsSpan(4 * row));
        }
        var offsets = new int[chunks];
        var initial = new long[chunks];
        for (int chunk = 0; chunk < chunks; chunk++)
        {
            offsets[chunk] = (int)YcdMotion.Bits(data, chunk * offsetWidth, offsetWidth);
            initial[chunk] = YcdMotion.Bits(data, chunks * offsetWidth + chunk * startWidth, startWidth);
        }

        int codes = chunks * (offsetWidth + startWidth);
        int groupsPerChunk = 64 / lanes;
        var values = new long[frames];
        int output = 0;
        for (int chunk = 0; chunk < chunks; chunk++)
        {
            int count = Math.Min(64, frames - 64 * chunk);
            long value = initial[chunk];
            values[output++] = value;
            // A chunk taking no bits (its offset equal to the next chunk's) holds its start value throughout.
            if (chunk != chunks - 1 && offsets[chunk + 1] == offsets[chunk])
            {
                for (int i = 1; i < count; i++)
                    values[output++] = value;
                continue;
            }
            int code = codes + offsets[chunk] + groupsPerChunk * chunk;
            int cursor = offsets[chunk];
            long velocity = 0;
            for (int step = 0; step < count - 1;)
            {
                int width = 0;
                while (true)
                {
                    if (code + width >= table * 8)
                        throw new InvalidDataException("A GTA VI lane width code runs past its stream.");
                    if (((data[(code + width) >> 3] >> ((code + width) & 7)) & 1) != 0)
                        break;
                    width++;
                }
                code += width + 1;
                if (width > 32)
                    throw new InvalidDataException("A GTA VI lane value exceeds 32 bits.");
                for (int lane = 0; lane < lanes; lane++)
                {
                    long x = width == 0 ? 0 : YcdMotion.Bits(laneBits[lane], cursor, width);
                    velocity += (x >> 1) ^ -(x & 1);
                    value += velocity;
                    if (++step <= count - 1)
                        values[output++] = value;
                }
                cursor += width;
            }
            if (chunk != chunks - 1 && cursor != offsets[chunk + 1])
                throw new InvalidDataException("A GTA VI lane-coded chunk does not end where the next one starts.");
        }
        return values;
    }
}

/// <summary>A track of a clip: the animation (part) that holds it and the track's index there.</summary>
public readonly record struct Gta6ClipTrack(Gta6AnimationTrack Track, int Part, int Index);

/// <summary>
/// A clip's animations decoded together. Each animation holds its own tracks, so the clip's tracks are theirs merged; each
/// track is sampled from its animation at the animation's own time. When the clip plays layers one after another (a
/// cutscene take's camera cuts), a track is sampled from the part of the layer playing at the time.
/// </summary>
public sealed class Gta6ClipMotion
{
    readonly Gta6Clip clip;
    readonly Gta6AnimationMotion?[] motions;
    // Per layer: its start and, for each clip track, the part and track index it is read from in that layer.
    readonly (float Start, (int Part, int Index)[] Tracks)[] layers;

    internal Gta6ClipMotion(Gta6Clip clip)
    {
        this.clip = clip;
        motions = new Gta6AnimationMotion?[clip.Parts.Count];
        var decoded = new Dictionary<Gta6Animation, Gta6AnimationMotion>();
        var tracks = new List<Gta6ClipTrack>();
        var indices = new Dictionary<(uint, uint), int>();
        for (int part = 0; part < clip.Parts.Count; part++)
        {
            if (clip.Parts[part].Animation is not { } animation)
                continue;
            if (!decoded.TryGetValue(animation, out var motion))
                decoded.Add(animation, motion = animation.DecodeMotion());
            motions[part] = motion;
            for (int i = 0; i < animation.Tracks.Count; i++)
                if (indices.TryAdd((animation.Tracks[i].BoneId, animation.Tracks[i].Type), tracks.Count))
                    tracks.Add(new Gta6ClipTrack(animation.Tracks[i], part, i));
        }
        Tracks = tracks.AsReadOnly();

        layers = new (float, (int, int)[])[clip.LayerCount];
        for (int layer = 0; layer < layers.Length; layer++)
        {
            // A track the layer's animations lack is read from the part that first holds it.
            var map = tracks.Select(track => (track.Part, track.Index)).ToArray();
            float start = float.PositiveInfinity;
            for (int part = 0; part < clip.Parts.Count; part++)
            {
                if (clip.Parts[part].Layer != layer)
                    continue;
                start = Math.Min(start, clip.Parts[part].ClipStart);
                if (clip.Parts[part].Animation is not { } animation)
                    continue;
                for (int i = 0; i < animation.Tracks.Count; i++)
                    if (indices.TryGetValue((animation.Tracks[i].BoneId, animation.Tracks[i].Type), out int track) &&
                        clip.Parts[map[track].Part].Layer != layer)
                        map[track] = (part, i);
            }
            layers[layer] = (float.IsFinite(start) ? start : 0, map);
        }
    }

    public Gta6Clip Clip => clip;
    public IReadOnlyList<Gta6ClipTrack> Tracks { get; }

    /// <summary>The track's value at a clip time, in seconds from the clip's start.</summary>
    public Vector4 Sample(int track, float clipTime)
    {
        clipTime = Math.Clamp(clipTime, 0, clip.Duration);
        var (part, index) = (Tracks[track].Part, Tracks[track].Index);
        if (layers.Length > 1)
        {
            int layer = layers.Length - 1;
            while (layer > 0 && clipTime < layers[layer].Start)
                layer--;
            (part, index) = layers[layer].Tracks[track];
        }
        return motions[part]!.Sample(index, clip.Parts[part].AnimationTime(clipTime));
    }
}
