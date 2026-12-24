using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>A clip to write: its frames at a fixed rate, one value per frame for each track.</summary>
public sealed record Gta6ClipSource(string Name, float FramesPerSecond, IReadOnlyList<Gta6AnimationTrack> Tracks, IReadOnlyList<Vector4[]> Values)
{
    public int FrameCount => Values.Count == 0 ? 0 : Values[0].Length;

    /// <summary>Where the feet come down, written as the clip's foot tags.</summary>
    public IReadOnlyList<Gta6FootStep> Steps { get; init; } = [];
}

/// <summary>
/// Writes a GTA VI clip dictionary (<c>.zcd</c>, resource kind 67) of layered clips that each play one animation of their
/// own, laid out as the dictionaries the game plays from OpenSix's mods folder: the root, its inline animation dictionary,
/// the page map, the clip and animation maps and the animation key set, a pool of tag and property containers, then
/// each clip with its layer, reference and animation (see <see cref="Gta6ClipDictionary"/> for the structures).
/// </summary>
internal static class Gta6ClipDictionaryWriter
{
    internal const uint MoverTranslation = 0x7E58C0A0, MoverRotation = 0x103CA38A;
    const ulong FlagsVersion = 1UL << 32, SystemPageFlag = 4;
    const uint AnimationFlags = 0x150;
    static readonly int[] BucketCounts = [11, 31, 67, 131, 257, 521, 1031, 2053, 4099];

    /// <summary>The resource (system page only) and its page flags.</summary>
    public static (byte[] Data, ulong Flags) Write(string name, IReadOnlyList<Gta6ClipSource> clips, float translationTolerance = 5e-4f,
        float rotationTolerance = 1e-3f)
    {
        ValidateName(name, "dictionary");
        if (clips.Count == 0)
            throw new ArgumentException("A clip dictionary needs at least one clip.", nameof(clips));
        foreach (var clip in clips)
        {
            ValidateName(clip.Name, "clip");
            if (clip.FrameCount < 2 || clip.FrameCount > ushort.MaxValue || clip.FramesPerSecond <= 0)
                throw new InvalidDataException($"The clip '{clip.Name}' needs 2 to {ushort.MaxValue} frames at a positive rate.");
            if (clip.Tracks.Count != clip.Values.Count || clip.Values.Any(v => v.Length != clip.FrameCount))
                throw new InvalidDataException($"The clip '{clip.Name}' needs a value for every frame of every track.");
        }
        if (clips.Select(clip => GtaHash.Joaat(clip.Name)).Distinct().Count() != clips.Count)
            throw new InvalidDataException("Two clips have the same name (or the same name hash).");

        var w = new Layout();
        uint dictionaryHash = GtaHash.Joaat(name);
        string animationDictionaryName = name + "-0";
        int buckets = BucketCounts.FirstOrDefault(count => count >= 2 * clips.Count, BucketCounts[^1]);
        int root = w.Alloc(0xB0), animationDictionary = w.Alloc(0x70), pageMap = w.Alloc(0x40), dictionaries = w.Alloc(0x10);
        int clipBuckets = w.Alloc(8 * buckets), animationBuckets = w.Alloc(8 * buckets), keyBuckets = w.Alloc(8 * buckets);
        int poolSize = clips.Sum(clip => ContainersSize + clip.Steps.Count * StepSize);
        int pool = w.Alloc(poolSize), containers = pool;
        int nameText = w.Text(name), animationDictionaryText = w.Text(animationDictionaryName);

        w.Pointer(root + 0x08, pageMap);
        w.AtString(root + 0x38, nameText, name);
        w.U32(root + 0x44, 1);
        w.Map(root + 0x48, clipBuckets, buckets, clips.Count);
        w.U32(root + 0x68, dictionaryHash);
        w.U32(root + 0x6C, 2);
        w.Pointer(root + 0x70, dictionaries);
        w.U16(root + 0x78, 1);
        w.U16(root + 0x7A, 1);
        w.Map(root + 0x80, keyBuckets, buckets, clips.Count);
        w.Pointer(root + 0xA0, pool);
        w.U32(root + 0xA8, (uint)poolSize);
        w.Bytes[pageMap + 8] = 1;
        w.Pointer(dictionaries, animationDictionary);
        w.U32(dictionaries + 8, GtaHash.Joaat(animationDictionaryName));
        w.U32(dictionaries + 12, 1);
        w.U32(animationDictionary + 0x10, 0x10);
        w.AtString(animationDictionary + 0x38, animationDictionaryText, animationDictionaryName);
        w.U32(animationDictionary + 0x44, 1);
        w.Map(animationDictionary + 0x48, animationBuckets, buckets, clips.Count);
        w.U32(animationDictionary + 0x68, GtaHash.Joaat(animationDictionaryName));

        for (int i = 0; i < clips.Count; i++)
        {
            var source = Sorted(clips[i]);
            int frames = source.FrameCount;
            float duration = (frames - 1) / source.FramesPerSecond;
            uint clipHash = GtaHash.Joaat(source.Name);
            ulong clipKey = (ulong)dictionaryHash << 32 | clipHash;
            string animationName = $"{name}/{source.Name}_0";
            uint animationKey = GtaHash.Joaat(animationName);

            int clip = w.Alloc(0x90), layer = w.Alloc(0x18), reference = w.Alloc(0x38), animation = w.Alloc(0x70);
            int tags = containers, properties = tags + 0x30;
            containers += ContainersSize + source.Steps.Count * StepSize;
            string clipName = $"pack:/{source.Name}.clip";
            w.U32(clip + 0x10, 1);
            w.Pointer(clip + 0x18, root);
            w.U32(clip + 0x20, Gta6ClipDictionary.LayeredClip);
            w.AtString(clip + 0x28, w.Text(clipName), clipName);
            w.U32(clip + 0x34, 1);
            w.U32(clip + 0x38, clipHash);
            w.Pointer(clip + 0x40, tags);
            w.Pointer(clip + 0x48, properties);
            w.U64(clip + 0x58, clipKey);
            w.Pointer(clip + 0x68, layer);
            w.U16(clip + 0x70, 1);
            w.U16(clip + 0x72, 1);
            w.F32(clip + 0x78, duration);
            foreach (int container in (int[])[tags, properties])
            {
                w.Pointer(container + 0x10, clip);
                w.U32(container + 0x20, 0x30);
            }
            WriteSteps(w, tags, source.Steps, duration);
            w.Pointer(layer, reference);
            w.U16(layer + 8, 1);
            w.U16(layer + 10, 1);
            w.F32(layer + 0x10, duration);
            w.Pointer(reference, animation);
            w.U32(reference + 8, animationKey);
            w.F32(reference + 0x2C, duration);
            w.F32(reference + 0x30, 1);
            w.Insert(clipBuckets, buckets, clipKey, clip, hasValue: true);
            w.Insert(animationBuckets, buckets, animationKey, animation, hasValue: true);
            w.Insert(keyBuckets, buckets, animationKey, 0, hasValue: false);

            int moverTranslation = Index(source.Tracks, MoverTranslation), moverRotation = Index(source.Tracks, MoverRotation);
            byte[] sequence = Gta6AnimationEncoder.Encode(source.Tracks, source.Values, frames, GtaHash.Joaat(animationName + "#0"),
                translationTolerance, rotationTolerance, moverTranslation >= 0 && moverRotation >= 0 ? (moverTranslation, moverRotation) : null);
            int tracks = w.Alloc(12 * source.Tracks.Count), sequences = w.Alloc(8), animationText = w.Text($"pack:/{animationName}.anim");
            for (int t = 0; t < source.Tracks.Count; t++)
            {
                w.U32(tracks + 12 * t, source.Tracks[t].BoneId);
                w.U32(tracks + 12 * t + 4, source.Tracks[t].Type);
                w.U32(tracks + 12 * t + 8, (uint)source.Tracks[t].Format);
            }
            int block = w.Alloc(sequence.Length);
            sequence.CopyTo(w.Bytes, block);
            w.Pointer(sequences, block);
            w.U32(animation + 0x10, 2);
            w.Pointer(animation + 0x18, animationDictionary);
            w.U32(animation + 0x20, AnimationFlags);
            w.U16(animation + 0x24, (ushort)frames);
            w.U16(animation + 0x26, (ushort)Math.Min(ushort.MaxValue, (frames + 15) / 16 * 16 - 1));
            w.F32(animation + 0x28, duration);
            w.U32(animation + 0x2C, animationKey);
            w.Pointer(animation + 0x30, animationText);
            w.U32(animation + 0x48, (uint)sequence.Length);
            w.Pointer(animation + 0x50, sequences);
            w.U16(animation + 0x58, 1);
            w.U16(animation + 0x5A, 1);
            w.Pointer(animation + 0x60, tracks);
            w.U16(animation + 0x68, (ushort)source.Tracks.Count);
            w.U16(animation + 0x6A, (ushort)source.Tracks.Count);
        }
        byte[] data = w.Finish();
        return (data, FlagsVersion | (ulong)data.Length | SystemPageFlag);
    }

    // A clip's tag and property containers, and a foot tag with its two attributes, in the pool.
    const int ContainersSize = 0x60, StepSize = 0x50 + 0x20;

    // Foot tags as the game's clips hold them (see Gta6ClipTag): "Heel" and "Right" flags, in time order, each a moment of the
    // clip. The signature belongs to the pair of values.
    static void WriteSteps(Layout w, int container, IReadOnlyList<Gta6FootStep> steps, float duration)
    {
        if (steps.Count == 0)
            return;
        int items = container + ContainersSize, attributes = items + steps.Count * 0x50;
        w.U32(container + 0x18, (uint)steps.Count);
        w.U32(container + 0x1C, (uint)steps.Count);
        w.U32(container + 0x20, (uint)(items - (container + 0x20)));
        int index = 0;
        foreach (var step in steps.OrderBy(step => step.Time))
        {
            int item = items + index * 0x50, values = attributes + index * 0x20;
            w.U32(item + 0x10, 2);
            w.U32(item + 0x14, 2);
            w.U32(item + 0x18, (uint)(values - (item + 0x18)));
            w.U32(item + 0x28, 1);
            w.Pointer(item + 0x30, container);
            w.U16(item + 0x38, Gta6ClipTagList.TagKind);
            w.U16(item + 0x3A, (ushort)index);
            w.U32(item + 0x3C, step.Right ? 0x8571DE65 : 0xDC113E6A);
            w.U32(item + 0x40, Gta6FootSteps.TagName);
            float phase = Math.Clamp(step.Time / duration, 0, 1);
            w.F32(item + 0x48, phase);
            w.F32(item + 0x4C, phase);
            w.Flag(values, Gta6FootSteps.HeelName, true);
            w.Flag(values + 12, Gta6FootSteps.RightName, step.Right);
            index++;
        }
    }

    /// <summary>The clip with its tracks in the order the game keeps them: by type, then by id.</summary>
    static Gta6ClipSource Sorted(Gta6ClipSource clip)
    {
        var order = Enumerable.Range(0, clip.Tracks.Count).OrderBy(i => clip.Tracks[i].Type).ThenBy(i => clip.Tracks[i].BoneId).ToArray();
        if (order.Select(i => (clip.Tracks[i].Type, clip.Tracks[i].BoneId)).Distinct().Count() != order.Length)
            throw new InvalidDataException($"The clip '{clip.Name}' has the same track twice.");
        return clip with { Tracks = order.Select(i => clip.Tracks[i]).ToArray(), Values = order.Select(i => clip.Values[i]).ToArray() };
    }

    static int Index(IReadOnlyList<Gta6AnimationTrack> tracks, uint type)
    {
        for (int i = 0; i < tracks.Count; i++)
            if (tracks[i].BoneId == 0 && tracks[i].Type == type)
                return i;
        return -1;
    }

    static void ValidateName(string name, string what)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 200 || name.Any(c => c is < (char)0x21 or > (char)0x7E or '/' or '\\'))
            throw new InvalidDataException($"'{name}' is not a usable {what} name (printable ASCII, no spaces or slashes).");
    }

    /// <summary>The resource being laid out: 16-byte aligned objects, pointers as 0x50000000 + offset.</summary>
    sealed class Layout
    {
        byte[] bytes = new byte[0x10000];
        int length;

        public byte[] Bytes => bytes;

        public int Alloc(int size)
        {
            int at = (length + 15) & ~15;
            length = at + size;
            if (length > bytes.Length)
                Array.Resize(ref bytes, Math.Max(bytes.Length * 2, length + 0x10000));
            return at;
        }

        public int Text(string text)
        {
            byte[] value = Encoding.ASCII.GetBytes(text);
            int at = Alloc(value.Length + 1);
            value.CopyTo(bytes, at);
            return at;
        }

        public void U16(int at, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at), value);
        public void U32(int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(at), value);
        public void U64(int at, ulong value) => BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(at), value);
        public void F32(int at, float value) => BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(at), value);
        public void Pointer(int at, int target) => U64(at, 0x50000000UL | (uint)target);

        // A simple tag attribute of the bool type.
        public void Flag(int at, uint name, bool value)
        {
            U32(at, name);
            U16(at + 4, Gta6ClipAttribute.BoolType);
            U16(at + 6, 0xFFFF);
            U32(at + 8, value ? 1u : 0);
        }

        // atString in its pointer form: {char* text; u16 length; u16 length + 1}.
        public void AtString(int at, int text, string value)
        {
            Pointer(at, text);
            U16(at + 8, (ushort)value.Length);
            U16(at + 10, (ushort)(value.Length + 1));
        }

        // atMap / key set header: {Entry** buckets; u16 bucket count; ...; u16 entry count at +10; u8 1 at +17}.
        public void Map(int at, int table, int buckets, int count)
        {
            Pointer(at, table);
            U16(at + 8, (ushort)buckets);
            U16(at + 0x10, (ushort)count);
            bytes[at + 0x17] = 1;
        }

        // A map entry {u64 key; T* value; Entry* next} (0x20 apart) or a key set entry {u64 key; Entry* next}, at the head
        // of the bucket the key falls in.
        public void Insert(int table, int buckets, ulong key, int value, bool hasValue)
        {
            int entry = Alloc(hasValue ? 0x20 : 0x10);
            int slot = table + 8 * (int)(key % (ulong)buckets);
            U64(entry, key);
            if (hasValue)
                Pointer(entry + 8, value);
            ulong head = BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(slot));
            U64(entry + (hasValue ? 0x10 : 8), head);
            Pointer(slot, entry);
        }

        public byte[] Finish() => bytes.AsSpan(0, (length + 15) & ~15).ToArray();
    }
}
