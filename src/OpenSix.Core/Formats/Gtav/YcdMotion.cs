using System.Numerics;

namespace OpenSix.Core.Formats.Gtav;

/// <summary>Samples the packed animation channels of a GTA V PC clip dictionary.</summary>
public sealed class YcdMotion
{
    readonly YcdAnimation animation;
    readonly Sequence[] sequences;
    readonly int frameStride;

    internal YcdMotion(YcdAnimation animation, Resources.Rsc7Resource resource, ulong pointer, int frameStride)
    {
        this.animation = animation;
        this.frameStride = frameStride;
        if (animation.SequenceCount == 0 || animation.FrameCount == 0 || (frameStride == 0 && animation.SequenceCount > 1))
            throw new InvalidDataException("The YCD animation has no playable frame sequence.");
        var table = resource.Resolve(pointer, animation.SequenceCount * 8);
        sequences = new Sequence[animation.SequenceCount];
        for (int i = 0; i < sequences.Length; i++)
        {
            ulong address = YcdFile.Pointer(table[(i * 8)..]);
            var header = resource.Resolve(address, 0x20);
            uint dataLength = YcdFile.U32(header[4..]);
            uint frameOffset = YcdFile.U32(header[0xC..]);
            int frameCount = YcdFile.U16(header[0x16..]);
            int frameSize = YcdFile.U16(header[0x18..]);
            if (dataLength > int.MaxValue / 8 || frameOffset > dataLength || frameCount == 0)
                throw new InvalidDataException("A YCD sequence has an invalid header.");
            var data = resource.Resolve(address + 0x20, (int)dataLength).ToArray();
            sequences[i] = new Sequence(data, (int)frameOffset, frameSize, frameCount, animation.Tracks.Count);
        }
    }

    public IReadOnlyList<YcdBoneTrack> Tracks => animation.Tracks;

    /// <summary>Interpolates the track in animation time, clamped to the playable range.</summary>
    public Vector4 Sample(int track, float time)
    {
        if ((uint)track >= (uint)Tracks.Count)
            throw new ArgumentOutOfRangeException(nameof(track));
        if (!float.IsFinite(time))
            throw new ArgumentOutOfRangeException(nameof(time));
        float frame = animation.Duration > 0 ? Math.Clamp(time / animation.Duration, 0, 1) * (animation.FrameCount - 1) : 0;
        int firstFrame = (int)frame;
        Vector4 first = ReadFrame(track, firstFrame);
        Vector4 second = ReadFrame(track, Math.Min(firstFrame + 1, animation.FrameCount - 1));
        float ratio = frame - firstFrame;
        if (Tracks[track].Track != 1)
            return Vector4.Lerp(first, second, ratio);
        var a = ToQuaternion(first);
        var b = ToQuaternion(second);
        var value = Quaternion.Slerp(a, b, ratio);
        return new Vector4(value.X, value.Y, value.Z, value.W);
    }

    Vector4 ReadFrame(int track, int frame)
    {
        int index = frameStride == 0 ? 0 : Math.Min(frame / frameStride, sequences.Length - 1);
        return sequences[index].Sample(track, frame - index * frameStride);
    }

    static Quaternion ToQuaternion(Vector4 value)
    {
        float magnitude = value.LengthSquared();
        return magnitude > 1e-10f && float.IsFinite(magnitude)
            ? Quaternion.Normalize(new Quaternion(value.X, value.Y, value.Z, value.W)) : Quaternion.Identity;
    }

    sealed class Sequence
    {
        readonly byte[] data;
        readonly int frameOffset, frameSize, frameCount;
        readonly Channel?[,] channels;
        readonly int[] derived;

        public Sequence(byte[] data, int frameOffset, int frameSize, int frameCount, int tracks)
        {
            this.data = data;
            this.frameOffset = frameOffset;
            this.frameSize = frameSize;
            this.frameCount = frameCount;
            const int kinds = 9;
            long tablePosition = frameOffset + (long)frameSize * frameCount;
            if (tablePosition + kinds * 2 > data.Length)
                throw new InvalidDataException("The YCD channel table lies outside its frame sequence.");
            int table = (int)tablePosition;
            int item = table + kinds * 2;
            int frameBit = 0;
            var parameters = new Parameters(data.AsSpan(0, frameOffset));
            channels = new Channel?[tracks, 4];
            derived = new int[tracks];
            Array.Fill(derived, -1);
            for (int kind = 0; kind < kinds; kind++)
            {
                int count = YcdFile.U16(data.AsSpan(table + kind * 2));
                if ((long)item + count * 2 > data.Length)
                    throw new InvalidDataException("The YCD channel table is truncated.");
                for (int i = 0; i < count; i++)
                {
                    int itemKey = YcdFile.U16(data.AsSpan(item + i * 2));
                    int track = itemKey >> 2;
                    int slot = itemKey & 3;
                    if (track >= tracks)
                        throw new InvalidDataException("A YCD channel refers to an unknown bone track.");
                    if (kind >= 7)
                    {
                        derived[track] = slot;
                        continue;
                    }
                    var channel = ReadChannel(kind, frameBit, frameCount, ref parameters);
                    frameBit += channel.Width;
                    channels[track, slot] = channel;
                }
                item += ((count + 3) & ~3) * 2;
            }
            if (frameBit > frameSize * 8)
                throw new InvalidDataException("A packed YCD frame is shorter than its channels.");
        }

        public Vector4 Sample(int track, int frame)
        {
            frame = Math.Clamp(frame, 0, frameCount - 1);
            int start = (frameOffset + frameSize * frame) * 8;
            Span<float> components = stackalloc float[4] { 0, 0, 0, 1 };
            for (int i = 0; i < 4; i++)
            {
                if (channels[track, i] is not { } channel)
                    continue;
                if (channel.Kind is 0 or 1)
                    return channel.Constant;
                components[i] = channel.Read(data, start, frame);
            }
            int missing = derived[track];
            if (missing >= 0 && channels[track, 3] == null)
            {
                float length = components[0] * components[0] + components[1] * components[1] + components[2] * components[2];
                for (int i = 3; i > missing; i--)
                    components[i] = components[i - 1];
                components[missing] = MathF.Sqrt(Math.Max(0, 1 - length));
            }
            return new Vector4(components[0], components[1], components[2], components[3]);
        }
    }

    // The channel readers below are shared with GTA VI clip dictionaries (Gta6AnimationMotion), whose kinds 0-6 match.
    internal sealed record Channel(int Kind, int Start, int Width, Vector4 Constant = default, float Scale = 0, float Bias = 0,
        int TableBits = 0, int TableStart = 0, int TableLength = 0, float[]? LinearValues = null)
    {
        public float Read(byte[] data, int frameStart, int frame)
        {
            switch (Kind)
            {
                case 2:
                    return Constant.X;
                case 3:
                    return BitConverter.UInt32BitsToSingle(Bits(data, frameStart + Start, Width));
                case 4:
                    return Bits(data, frameStart + Start, Width) * Scale + Bias;
                case 5:
                    uint index = Bits(data, frameStart + Start, Width);
                    if (index >= TableLength)
                        throw new InvalidDataException("A YCD quantization index points past its value table.");
                    return Bits(data, TableStart + (int)index * TableBits, TableBits) * Scale + Bias;
                case 6 or 9 or 10:
                    return LinearValues![frame];
                default:
                    throw new InvalidDataException("The YCD contains an unexpected scalar channel.");
            }
        }
    }

    internal static Channel ReadChannel(int kind, int offset, int frames, ref Parameters reader)
    {
        switch (kind)
        {
            case 0:
            case 1:
                var xyz = new Vector3(reader.Float(), reader.Float(), reader.Float());
                var value = new Vector4(xyz, kind == 0 ? MathF.Sqrt(Math.Max(0, 1 - xyz.LengthSquared())) : 0);
                return new Channel(kind, offset, 0, value);
            case 2:
                return new Channel(kind, offset, 0, new Vector4(reader.Float(), 0, 0, 0));
            case 3:
                return new Channel(kind, offset, 32);
            case 4:
                return new Channel(kind, offset, Width(reader.UInt()), Scale: reader.Float(), Bias: reader.Float());
            case 5:
                int frameBits = Width(reader.UInt());
                int valueBits = Width(reader.UInt());
                uint words = reader.UInt();
                float scale = reader.Float(), bias = reader.Float();
                int position = reader.Position;
                int length = reader.ReadWords(words).Length;
                if (valueBits == 0)
                    throw new InvalidDataException("A YCD value table has zero-width entries.");
                return new Channel(kind, offset, frameBits, Scale: scale, Bias: bias,
                    TableBits: valueBits, TableStart: position * 8, TableLength: length * 8 / valueBits);
            case 6:
                uint size = reader.UInt();
                uint widths = reader.UInt();
                float unit = reader.Float(), origin = reader.Float();
                if (size < 4)
                    throw new InvalidDataException("A YCD delta channel is shorter than its header.");
                return new Channel(kind, offset, 0, LinearValues: ReadLinear(reader.ReadWords(size - 4), frames, widths, unit, origin));
            default:
                throw new InvalidDataException($"Unsupported YCD channel type {kind}.");
        }
    }

    static float[] ReadLinear(ReadOnlySpan<byte> data, int frames, uint widths, float scale, float bias)
    {
        const int chunkSize = 64;
        int chunks = (frames + chunkSize - 1) / chunkSize;
        int offsetWidth = Width(widths & 0xFF), initialWidth = Width((widths >> 8) & 0xFF), deltaWidth = Width((widths >> 16) & 0xFF);
        int values = chunks * offsetWidth;
        int deltas = values + chunks * initialWidth;
        var decoded = new float[frames];
        for (int chunk = 0; chunk < chunks; chunk++)
        {
            long start = deltas + (long)Bits(data, chunk * offsetWidth, offsetWidth);
            if (start > (long)data.Length * 8)
                throw new InvalidDataException("A YCD delta chunk points outside its channel.");
            int cursor = (int)start;
            long value = Bits(data, values + chunk * initialWidth, initialWidth);
            long step = 0;
            int first = chunk * chunkSize;
            int end = Math.Min(first + chunkSize, frames);
            decoded[first] = value * scale + bias;
            for (int frame = first + 1; frame < end; frame++)
            {
                long delta = Bits(data, cursor, deltaWidth);
                cursor += deltaWidth;
                while (Bits(data, cursor++, 1) == 0)
                    delta += 1L << deltaWidth;
                if (delta != 0 && Bits(data, cursor++, 1) != 0)
                    delta = -delta;
                step += delta;
                value += step;
                decoded[frame] = value * scale + bias;
            }
        }
        return decoded;
    }

    internal static int Width(uint value) => value <= 32 ? (int)value
        : throw new InvalidDataException("A YCD packed field exceeds 32 bits.");

    internal static uint Bits(ReadOnlySpan<byte> data, int position, int width)
    {
        if (position < 0 || (long)position + width > (long)data.Length * 8)
            throw new InvalidDataException("A YCD packed field lies outside its channel data.");
        int offset = position / 8;
        int shift = position & 7;
        int bytes = (shift + width + 7) / 8;
        ulong value = 0;
        for (int i = 0; i < bytes; i++)
            value |= (ulong)data[offset + i] << (i * 8);
        return (uint)((value >> shift) & ((1UL << width) - 1));
    }

    internal ref struct Parameters
    {
        readonly ReadOnlySpan<byte> data;
        public int Position { get; private set; }

        public Parameters(ReadOnlySpan<byte> data) => this.data = data;

        public uint UInt() => YcdFile.U32(ReadWords(1));
        public float Float() => YcdFile.Float(ReadWords(1));

        public ReadOnlySpan<byte> ReadWords(uint count)
        {
            if (count > (data.Length - Position) / 4)
                throw new InvalidDataException("The YCD channel parameters are truncated.");
            var words = data.Slice(Position, (int)count * 4);
            Position += words.Length;
            return words;
        }
    }
}
