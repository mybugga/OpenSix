using System.Buffers.Binary;
using System.Numerics;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// Encodes a GTA VI animation sequence (the inverse of <see cref="Gta6AnimationMotion"/>'s reader) with only the channel
/// kinds the game's own clips of this sort use: 0 (static quaternion), 1 (static vector), 2 (static float), 4 (quantized
/// float), 7 (quaternion with a derived component) and 8 (quaternion stored whole, normalized). The packed kind 10 is not
/// written: it holds the same data, and a wrong layout of it decodes as garbage from the first 64-frame chunk on. Ported
/// from the GTA-6-Webshooters converter (encode.py, movertail.py; GPL-3.0), which plays in the game.
/// </summary>
internal static class Gta6AnimationEncoder
{
    const int Kinds = 11;
    const int StaticQuaternion = 0, StaticVector = 1, StaticFloat = 2, Quantized = 4, DerivedQuaternion = 7, StoredQuaternion = 8;

    /// <summary>
    /// One sequence holding every frame: the 0x20-byte header and its data. <paramref name="values"/> holds a track's
    /// frames (quaternions as x, y, z, w; vectors and floats in the first components). With mover tracks (the indexes of
    /// the mover's translation and rotation), the sequence ends in the root-motion refs the game reads the mover through.
    /// </summary>
    public static byte[] Encode(IReadOnlyList<Gta6AnimationTrack> tracks, IReadOnlyList<Vector4[]> values, int frames, uint hash,
        float translationTolerance, float rotationTolerance, (int Translation, int Rotation)? mover)
    {
        if (tracks.Count != values.Count || frames < 1 || values.Any(v => v.Length != frames))
            throw new ArgumentException("Give each track a value for every frame.");
        var channels = new List<Channel>[Kinds];
        for (int kind = 0; kind < Kinds; kind++)
            channels[kind] = [];
        for (int track = 0; track < tracks.Count; track++)
        {
            int slot = 4 * track;
            var v = values[track];
            switch (tracks[track].Format)
            {
                case Gta6AnimationTrack.QuaternionFormat:
                    AddQuaternion(channels, slot, v, rotationTolerance);
                    break;
                case Gta6AnimationTrack.Vector3Format:
                    if (Spread(v, 3) <= translationTolerance)
                        channels[StaticVector].Add(new Channel(slot, [v[0].X, v[0].Y, v[0].Z]));
                    else
                        for (int c = 0; c < 3; c++)
                            AddComponent(channels, slot + c, Component(v, c), translationTolerance);
                    break;
                case Gta6AnimationTrack.Vector2Format:
                    for (int c = 0; c < 2; c++)
                        AddComponent(channels, slot + c, Component(v, c), translationTolerance);
                    break;
                default:
                    AddComponent(channels, slot, Component(v, 0), translationTolerance);
                    break;
            }
        }

        using var parameters = new MemoryStream();
        using (var writer = new BinaryWriter(parameters, System.Text.Encoding.ASCII, leaveOpen: true))
        {
            foreach (int kind in (int[])[StaticQuaternion, StaticVector, StaticFloat])
                foreach (var channel in channels[kind])
                    foreach (float value in channel.Constants)
                        writer.Write(value);
            foreach (var channel in channels[Quantized])
            {
                writer.Write(channel.Bits);
                writer.Write(channel.Scale);
                writer.Write(channel.Bias);
            }
        }
        int bitsPerFrame = channels[Quantized].Sum(channel => channel.Bits);
        int stride = (bitsPerFrame + 31) / 32 * 4;
        var frameData = new byte[stride * frames];
        for (int frame = 0; frame < frames; frame++)
        {
            int bit = 0;
            foreach (var channel in channels[Quantized])
            {
                WriteBits(frameData.AsSpan(frame * stride, stride), bit, channel.Bits, channel.Codes![frame]);
                bit += channel.Bits;
            }
        }
        using var table = new MemoryStream();
        using (var writer = new BinaryWriter(table, System.Text.Encoding.ASCII, leaveOpen: true))
        {
            for (int kind = 0; kind < Kinds; kind++)
                writer.Write((ushort)channels[kind].Count);
            for (int kind = 0; kind < Kinds; kind++)
            {
                if (channels[kind].Count == 0)
                    continue;
                var keys = channels[kind].Select(channel => channel.Slot).ToList();
                while (keys.Count % 4 != 0)
                    keys.Add(4 * tracks.Count);
                foreach (int key in keys)
                    writer.Write((ushort)key);
            }
        }

        int dataLength = (int)parameters.Length;
        int tableEnd = 0x20 + dataLength + frameData.Length + (int)table.Length;
        byte[] tail = [];
        byte moverCounts = 0;
        if (mover is { } m)
        {
            tail = MoverTail(channels, m.Translation, m.Rotation, out moverCounts);
            if (moverCounts == 0)
                throw new InvalidOperationException("The mover tracks have no channels to refer to.");
        }
        var output = new byte[tableEnd + tail.Length];
        var header = output.AsSpan(0, 0x20);
        BinaryPrimitives.WriteUInt32LittleEndian(header, hash);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], (uint)(output.Length - 0x20));
        BinaryPrimitives.WriteUInt32LittleEndian(header[0xC..], (uint)dataLength);
        BinaryPrimitives.WriteUInt32LittleEndian(header[0x10..], (uint)tableEnd);
        BinaryPrimitives.WriteUInt16LittleEndian(header[0x14..], 2);
        BinaryPrimitives.WriteUInt16LittleEndian(header[0x16..], (ushort)frames);
        BinaryPrimitives.WriteUInt16LittleEndian(header[0x18..], (ushort)stride);
        BinaryPrimitives.WriteUInt16LittleEndian(header[0x1C..], (ushort)bitsPerFrame);
        header[0x1E] = Kinds;
        header[0x1F] = moverCounts;
        parameters.ToArray().CopyTo(output, 0x20);
        frameData.CopyTo(output, 0x20 + dataLength);
        table.ToArray().CopyTo(output, 0x20 + dataLength + frameData.Length);
        tail.CopyTo(output, tableEnd);
        return output;
    }

    sealed record Channel(int Slot, float[] Constants, int Bits = 0, float Scale = 0, float Bias = 0, uint[]? Codes = null);

    static void AddQuaternion(List<Channel>[] channels, int slot, Vector4[] source, float tolerance)
    {
        var v = new Vector4[source.Length];
        for (int f = 0; f < v.Length; f++)
        {
            var q = source[f];
            float length = q.Length();
            q = length > 0 ? q / length : new Vector4(0, 0, 0, 1);
            v[f] = f > 0 && Vector4.Dot(q, v[f - 1]) < 0 ? -q : q;
        }
        if (Spread(v, 4) <= tolerance)
        {
            var q = v[0].W >= 0 ? v[0] : -v[0];
            channels[StaticQuaternion].Add(new Channel(slot, [q.X, q.Y, q.Z]));
            return;
        }
        // A component that keeps its sign (and stays clear of zero) can be derived from the other three.
        int derived = -1;
        float best = 0;
        for (int c = 0; c < 4; c++)
        {
            var values = Component(v, c);
            if (!(values.All(x => x > 0) || values.All(x => x < 0)))
                continue;
            float smallest = values.Min(MathF.Abs);
            if (smallest > best)
                (derived, best) = (c, smallest);
        }
        if (derived >= 0 && best > 0.15f)
        {
            if (Component(v, derived)[0] < 0)
                for (int f = 0; f < v.Length; f++)
                    v[f] = -v[f];
            int stored = 0;
            for (int c = 0; c < 4; c++)
                if (c != derived)
                    AddComponent(channels, slot + stored++, Component(v, c), tolerance);
            channels[DerivedQuaternion].Add(new Channel(slot + derived, []));
            return;
        }
        for (int c = 0; c < 4; c++)
            AddComponent(channels, slot + c, Component(v, c), tolerance);
        channels[StoredQuaternion].Add(new Channel(slot, []));
    }

    static void AddComponent(List<Channel>[] channels, int slot, float[] values, float tolerance)
    {
        float low = values.Min(), high = values.Max();
        if (high - low <= 2 * tolerance)
        {
            channels[StaticFloat].Add(new Channel(slot, [(low + high) / 2]));
            return;
        }
        int bits = Math.Max(1, (int)Math.Ceiling(Math.Log2((high - low) / (2 * tolerance) + 1)));
        if (bits > 32)
            bits = 32;
        double step = (high - low) / (Math.Pow(2, bits) - 1);
        var codes = values.Select(x => (uint)Math.Clamp(Math.Round((x - low) / step), 0, Math.Pow(2, bits) - 1)).ToArray();
        channels[Quantized].Add(new Channel(slot, [], bits, (float)step, low, codes));
    }

    static float[] Component(Vector4[] values, int component) => values.Select(v => component switch
    {
        0 => v.X,
        1 => v.Y,
        2 => v.Z,
        _ => v.W,
    }).ToArray();

    static float Spread(Vector4[] values, int components)
    {
        float spread = 0;
        for (int c = 0; c < components; c++)
        {
            var x = Component(values, c);
            spread = MathF.Max(spread, x.Max(value => MathF.Abs(value - x[0])));
        }
        return spread;
    }

    static void WriteBits(Span<byte> row, int bit, int count, uint value)
    {
        for (int i = 0; i < count; i++, bit++)
            if ((value >> i & 1) != 0)
                row[bit >> 3] |= (byte)(1 << (bit & 7));
    }

    // The root-motion refs (decoder 0x507C200): for the mover's translation then its rotation, one 6-byte entry per stored
    // component {u8 kind, u8 component, u16 word offset of its parameters from data start, u16 bit offset in the frame}.
    static byte[] MoverTail(List<Channel>[] channels, int translation, int rotation, out byte counts)
    {
        var entries = Entries(channels);
        var output = new MemoryStream();
        int[] perTrack = new int[2];
        foreach (var (track, index) in new[] { (translation, 0), (rotation, 1) })
            foreach (var (kind, slot, word, bit) in entries.Where(e => e.Slot / 4 == track))
            {
                output.WriteByte((byte)kind);
                output.WriteByte((byte)(slot & 3));
                output.Write(BitConverter.GetBytes((ushort)word));
                output.Write(BitConverter.GetBytes((ushort)bit));
                perTrack[index]++;
            }
        counts = (byte)(perTrack[0] << 4 | perTrack[1]);
        return output.ToArray();
    }

    static List<(int Kind, int Slot, int Word, int Bit)> Entries(List<Channel>[] channels)
    {
        var entries = new List<(int, int, int, int)>();
        int word = 0, bit = 0;
        foreach (int kind in (int[])[StaticQuaternion, StaticVector, StaticFloat])
            foreach (var channel in channels[kind])
            {
                entries.Add((kind, channel.Slot, word, 0));
                word += kind == StaticFloat ? 1 : 3;
            }
        foreach (var channel in channels[Quantized])
        {
            entries.Add((Quantized, channel.Slot, word, bit));
            bit += channel.Bits;
            word += 3;
        }
        foreach (int kind in (int[])[DerivedQuaternion, StoredQuaternion])
            foreach (var channel in channels[kind])
                entries.Add((kind, channel.Slot, word, bit));
        return entries;
    }
}
