using System.Buffers.Binary;

namespace OpenSix.Core.Formats.Gtav;

/// <summary>
/// Plays a GTA V sound (<c>.dat54.rel</c>) once, offline, into one mono buffer at <paramref name="rate"/>: what one
/// trigger of it sounds like, with the volumes (hundredths of a dB), pitches (cents), predelays (ms) and envelopes its
/// sounds set. A multitrack mixes its sounds, a sequence plays them one after another, a randomized sound plays its first
/// variation, a retriggered sound its start sound, a crossfade its near sound, a switch and an if their first; wrappers,
/// loops and the parameter sounds play their child. Synthesized, streamed and speech sounds play nothing. Sounds are
/// looked up in <paramref name="sounds"/> in order, waves through <paramref name="wave"/> (container joaat, wave ID).
/// </summary>
public sealed class GtavSoundRenderer(IReadOnlyList<GtavAudioRel> sounds, Func<uint, uint, (short[] Samples, int Rate)?> wave, int rate)
{
    const byte Looping = 1, Envelope = 2, OnStop = 5, Wrapper = 6, Sequential = 7, Retriggered = 9, Crossfade = 10,
        CollapsingStereo = 11, Simple = 12, Multitrack = 13, Randomized = 14, SequentialOverlap = 17, Directional = 20,
        Kinetic = 21, Switch = 22, VariableCurve = 23, VariableBlock = 25, If = 26, MathOperation = 27, ParameterTransform = 28,
        Fluctuator = 29;
    const uint NullSound = 0xE38FCF16;
    const int MaxDepth = 32;
    // The header's optional fields by flag bit: their sizes (bit 31 is never set in stock sounds).
    static readonly int[] FieldSizes = [4, 2, 2, 2, 2, 2, 2, 2, 2, 2, 4, 4, 2, 2, 2, 4, 2, 2, 2, 2, 4, 2, 1, 1, 1, 4, 4, 2, 2, 2, 2, 0];
    const int VolumeBit = 2, PitchBit = 4, PredelayBit = 8;

    /// <summary>The waves the sound played.</summary>
    public int Waves { get; private set; }

    /// <summary>The {container, wave} pairs it named that <see cref="wave"/> did not give.</summary>
    public HashSet<(uint Container, uint Wave)> Missing { get; } = [];

    /// <summary>The sound <paramref name="name"/> played once; empty when nothing of it plays.</summary>
    public float[] Render(uint name) => Play(name, 1, 0, []);

    float[] Play(uint name, double pitch, int depth, HashSet<uint> path)
    {
        if (name is 0 or NullSound || depth > MaxDepth || !path.Add(name) || Find(name) is not { } found)
            return [];
        try
        {
            byte[] data = found.ToArray();
            if (data.Length < 5)
                return [];
            var (body, volume, cents, predelay) = Header(data);
            pitch *= Math.Pow(2, cents / 1200.0);
            uint At(int offset) => body + offset + 4 <= data.Length ? BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(body + offset)) : 0;
            byte ByteAt(int offset) => body + offset < data.Length ? data[body + offset] : (byte)0;
            float[] Child(int offset) => Play(At(offset), pitch, depth + 1, path);
            float[] sound = data[0] switch
            {
                Simple => Wave(At(0), At(4), pitch),
                Multitrack => Mix([.. Enumerable.Range(0, ByteAt(0)).Select(i => (Child(1 + 4 * i), 0, 1f))]),
                Sequential => Sequence(Enumerable.Range(0, ByteAt(0)).Select(i => Child(1 + 4 * i))),
                SequentialOverlap => Mix([.. Enumerable.Range(0, ByteAt(10)).Select(i =>
                    (Child(11 + 4 * i), Frames(i * BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(body))), 1f))]),
                // History bytes (their count at +1), the variation count, then {sound, weight} per variation.
                Randomized => ByteAt(2 + ByteAt(1)) > 0 ? Child(3 + ByteAt(1)) : [],
                Envelope => data.Length - body >= 20 ? Shape(Child(56), data.AsSpan(body)) : Child(56),
                Retriggered => Child(16),
                Looping => Child(6),
                Switch => Child(5),
                CollapsingStereo => Mix([(Child(0), 0, 0.5f), (Child(4), 0, 0.5f)]),
                Crossfade or If or OnStop or Wrapper or Directional or Kinetic or VariableCurve or VariableBlock or MathOperation
                    or ParameterTransform or Fluctuator => Child(0),
                _ => [],
            };
            if (sound.Length == 0)
                return [];
            float gain = (float)Math.Pow(10, volume / 2000.0);
            int delay = Frames(predelay);
            var result = new float[delay + sound.Length];
            for (int i = 0; i < sound.Length; i++)
                result[delay + i] = sound[i] * gain;
            return result;
        }
        finally
        {
            path.Remove(name);
        }
    }

    ReadOnlyMemory<byte>? Find(uint name)
    {
        foreach (var rel in sounds)
            if (rel.Object(name) is { } found)
                return found;
        return null;
    }

    // The header: kind, flags (each byte of 0xAA a group without fields), then the fields the flags select. Gives where
    // the kind's own fields start, and the volume, pitch and predelay.
    static (int Body, short Volume, short Cents, int Predelay) Header(byte[] data)
    {
        if (data.Length < 5)
            return (data.Length, 0, 0, 0);
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(1));
        int at = 5;
        short volume = 0, cents = 0;
        int predelay = 0;
        if (flags == 0xAAAAAAAA)
            return (at, 0, 0, 0);
        for (int bit = 0; bit < 32; bit++)
        {
            if (((flags >> (bit & ~7)) & 0xFF) == 0xAA || (flags & (1u << bit)) == 0)
                continue;
            if (at + FieldSizes[bit] > data.Length)
                return (data.Length, volume, cents, predelay);
            switch (bit)
            {
                case VolumeBit: volume = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(at)); break;
                case PitchBit: cents = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(at)); break;
                case PredelayBit: predelay = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at)); break;
            }
            at += FieldSizes[bit];
        }
        return (at, volume, cents, predelay);
    }

    // A wave, mixed to mono and resampled for the output rate and pitch (linear interpolation).
    float[] Wave(uint container, uint id, double pitch)
    {
        id &= 0x1FFFFFFF;
        if (wave(container, id) is not { } found)
        {
            Missing.Add((container, id));
            return [];
        }
        Waves++;
        double step = found.Rate * pitch / rate;
        int length = (int)(found.Samples.Length / step);
        var output = new float[Math.Max(0, length)];
        for (int i = 0; i < output.Length; i++)
        {
            double at = i * step;
            int left = (int)at;
            if (left >= found.Samples.Length)
                return output[..i];
            float right = left + 1 < found.Samples.Length ? found.Samples[left + 1] : found.Samples[left];
            output[i] = (float)((found.Samples[left] + (right - found.Samples[left]) * (at - left)) / 32768.0);
        }
        return output;
    }

    // An envelope's shape over its child: attack (ms) to full, decay (ms) to the sustain level (percent), held for the
    // hold time (ms; -1 until the sound ends), then released (ms) to silence.
    float[] Shape(float[] sound, ReadOnlySpan<byte> fields)
    {
        int attack = Frames(BinaryPrimitives.ReadUInt16LittleEndian(fields)), decay = Frames(BinaryPrimitives.ReadUInt16LittleEndian(fields[4..]));
        float sustain = Math.Min(fields[8], (byte)100) / 100f;
        int hold = BinaryPrimitives.ReadInt32LittleEndian(fields[10..]), release = BinaryPrimitives.ReadInt32LittleEndian(fields[16..]);
        int end = hold < 0 ? sound.Length : Math.Min(sound.Length, attack + decay + Frames(hold) + Math.Max(0, Frames(release)));
        int releaseAt = hold < 0 ? int.MaxValue : attack + decay + Frames(hold);
        var shaped = new float[end];
        for (int i = 0; i < end; i++)
        {
            float level = i < attack ? (float)i / attack
                : i < attack + decay ? 1 - (1 - sustain) * (i - attack) / decay
                : sustain;
            if (i >= releaseAt)
                level *= release > 0 ? Math.Max(0, 1 - (float)(i - releaseAt) / Frames(release)) : 0;
            shaped[i] = sound[i] * level;
        }
        return shaped;
    }

    static float[] Mix(IReadOnlyList<(float[] Sound, int Delay, float Gain)> parts)
    {
        var result = new float[parts.Select(part => part.Sound.Length == 0 ? 0 : part.Delay + part.Sound.Length).DefaultIfEmpty().Max()];
        foreach (var (sound, delay, gain) in parts)
            for (int i = 0; i < sound.Length; i++)
                result[delay + i] += sound[i] * gain;
        return result;
    }

    static float[] Sequence(IEnumerable<float[]> parts) => [.. parts.SelectMany(part => part)];

    int Frames(int milliseconds) => (int)((long)milliseconds * rate / 1000);
}
