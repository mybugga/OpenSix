using System.Buffers.Binary;
using System.Numerics;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// A GTA VI motion matching database dictionary (<c>.zmmd</c>, RPF9 resource type 102, <c>anim/motionmatchers/*.rpf</c>):
/// one or more motion matchers (<c>pack:/male.motionmatcher</c>, <c>pack:/tiger.motionmatcher</c>...), each a database of
/// animation frames sampled from clips of other clip dictionaries, with a feature vector per frame (bone positions and
/// velocities, trajectory) that the game searches for the frame closest to the character's current state. The clips
/// themselves are not inside: they are named by their clip dictionary key (dictionary hash, clip hash).
/// </summary>
public sealed class Gta6MotionMatcher
{
    public const uint ResourceKind = 102;

    public string Name { get; }
    public uint Hash { get; }
    /// <summary>The joaat hashes of the clip dictionaries the matchers sample, by index.</summary>
    public IReadOnlyList<uint> ClipDictionaries { get; }
    public IReadOnlyList<Gta6MotionMatcherSet> Matchers { get; }

    Gta6MotionMatcher(string name, uint hash, IReadOnlyList<uint> dictionaries, IReadOnlyList<Gta6MotionMatcherSet> matchers) =>
        (Name, Hash, ClipDictionaries, Matchers) = (name, hash, dictionaries, matchers);

    // Root (0xD0), laid out as a clip dictionary's: +00 u64 0, +08 page map, +38 atString name, +48 atMap<u64 key,
    // Matcher*>, +68 u32 joaat(name), +70 atArray of {Dictionary* (null); u32 joaat(dictionary name); u32 0} (the clip
    // dictionaries sampled), +80 key set of (index << 32 | dictionary hash), +B0 a second key set (empty in all files).
    public static Gta6MotionMatcher Load(byte[] data, ulong resourceFlags)
    {
        var resource = new Gta6Resource(data, resourceFlags);
        if (resource.U64(0) != 0)
            throw new InvalidDataException("This is not a GTA VI motion matching database.");
        var dictionaries = new List<uint>();
        int count = resource.U16(0x78);
        long items = count == 0 ? -1 : resource.PointerAt(0x70);
        for (int i = 0; i < count; i++)
            dictionaries.Add(resource.U32(items + i * 0x10L + 8));
        var matchers = resource.Map(0x48).OrderBy(entry => entry.Value)
            .Select(entry => Gta6MotionMatcherSet.Read(resource, entry.Value, entry.Key)).ToArray();
        return new Gta6MotionMatcher(resource.AtString(0x38) ?? "", resource.U32(0x68), dictionaries, matchers);
    }

    internal void Write(Gta6ResourceXml xml)
    {
        xml.Open("MotionMatcherDictionary");
        xml.Text("Name", Name);
        if (ClipDictionaries.Count == 0)
            xml.Empty("ClipDictionaries");
        else
        {
            xml.Open("ClipDictionaries");
            foreach (uint hash in ClipDictionaries)
                xml.Hash("Item", hash);
            xml.Close();
        }
        xml.Open("MotionMatchers");
        foreach (var matcher in Matchers)
            xml.Part("Item", () => matcher.Write(xml));
        xml.Close();
        xml.Close();
    }
}

/// <summary>
/// One motion matcher: the clips it samples, the time ranges of each sampled and their rates, and the database of
/// sampled frames.
/// </summary>
/// <param name="Key">The dictionary key: the joaat of the name without <c>pack:/</c> and <c>.motionmatcher</c>.</param>
/// <param name="Guid">A 16-byte id stored with the matcher (a version-1 UUID: its third group is always <c>11DD</c>).</param>
public sealed record Gta6MotionMatcherSet(ulong Key, string Name, Guid Guid, IReadOnlyList<Gta6MatcherClip> Clips,
    IReadOnlyList<Gta6MatcherRange> Ranges, IReadOnlyList<ushort> FrameCounts, IReadOnlyList<ushort> Unknown120,
    IReadOnlyList<(uint Hash, uint Value)> Tags, uint Hash, Gta6MatcherDatabase Database)
{
    // Matcher (0x1A0): +10 u32 ref count, +18 root*, +20 Database*, +28 16-byte GUID, +38 atString name, +48 an object of
    // zeros and a u32 1 [unknown], +50 {u32 count; u32 capacity; Range*} ranges (0x18 each), +60 the same of u32: each
    // range's first frame (ranges + 1, the last the frame count), +70 of u16: each clip's first range (clips + 1), +90 of
    // {u64 0; u64 clip key}: the clip of each range (only some matchers), +A0 swiss table {u64 clip key; u32 clip index;
    // u32 0} (16-byte slots), +B0 of u8: a byte per clip (0 in all files), +110 and +120 of u16 (one each: the frame count,
    // 0), +170 swiss table {u32 hash; u32 value} (8-byte slots), +188 u32 key, u32 root hash, u32 hash.
    internal static Gta6MotionMatcherSet Read(Gta6Resource resource, long offset, ulong key)
    {
        string name = resource.AtString(offset + 0x38) ?? "";
        var guid = new Guid(resource.Slice(offset + 0x28, 16));

        var clips = new List<Gta6MatcherClip>();
        foreach (long slot in resource.SwissSlots(offset + 0xA0, 0x10))
            clips.Add(new Gta6MatcherClip((int)resource.U32(slot + 8), resource.U64(slot), 0));
        clips.Sort((a, b) => a.Index.CompareTo(b.Index));
        var (flagCount, flags) = Gta6MatcherReader.Array32(resource, offset + 0xB0);
        for (int i = 0; i < clips.Count; i++)
        {
            if (clips[i].Index != i)
                throw new InvalidDataException($"Motion matcher {name} does not number its clips 0 to {clips.Count - 1}.");
            if (i < flagCount)
                clips[i] = clips[i] with { Flags = resource.U8(flags + i) };
        }

        var (rangeCount, rangeItems) = Gta6MatcherReader.Array32(resource, offset + 0x50);
        var starts = Gta6MatcherReader.U32Array(resource, offset + 0x60);
        if (starts.Length != rangeCount + 1)
            throw new InvalidDataException($"Motion matcher {name} has {rangeCount} ranges and {starts.Length} frame starts.");
        var (keyCount, keyItems) = Gta6MatcherReader.Array32(resource, offset + 0x90);
        if (keyCount != 0 && keyCount != rangeCount)
            throw new InvalidDataException($"Motion matcher {name} has {rangeCount} ranges and {keyCount} range clip keys.");
        var ranges = new Gta6MatcherRange[rangeCount];
        for (int i = 0; i < rangeCount; i++)
        {
            // Range (0x18): +00 f32 start time, +04 f32 sample rate (frames a second), +08 f32 end time (-1: the clip's
            // end), +0C u32 clip index, +10 8 bytes of 0.
            var range = resource.Slice(rangeItems + i * 0x18L, 0x18);
            int clip = (int)Gta6Resource.U32(range[0x0C..]);
            if (clip >= clips.Count)
                throw new InvalidDataException($"Range {i} of motion matcher {name} plays clip {clip} of {clips.Count}.");
            if (starts[i + 1] < starts[i])
                throw new InvalidDataException($"The frame starts of motion matcher {name} go back.");
            ranges[i] = new Gta6MatcherRange(clip, Gta6Resource.F32(range), Gta6Resource.F32(range[8..]), Gta6Resource.F32(range[4..]),
                (int)starts[i], (int)(starts[i + 1] - starts[i]), keyCount == 0 ? 0 : resource.U64(keyItems + i * 0x10L + 8));
        }

        var tags = resource.SwissSlots(offset + 0x170, 8).Select(slot => (resource.U32(slot), resource.U32(slot + 4)))
            .OrderBy(tag => tag.Item1).ToArray();
        var database = Gta6MatcherDatabase.Read(resource, resource.PointerAt(offset + 0x20), name);
        if (starts[^1] != database.FrameCount)
            throw new InvalidDataException($"Motion matcher {name}'s ranges cover {starts[^1]} frames, its database {database.FrameCount}.");
        return new Gta6MotionMatcherSet(key, name, guid, clips, ranges, Gta6MatcherReader.U16Array(resource, offset + 0x110),
            Gta6MatcherReader.U16Array(resource, offset + 0x120), tags, resource.U32(offset + 0x190), database);
    }

    internal void Write(Gta6ResourceXml xml)
    {
        xml.Open("Item");
        xml.Text("Name", Name);
        xml.Text("Guid", Guid.ToString("D").ToUpperInvariant());
        xml.HexValue("Hash", Hash);
        xml.Open("Clips");
        foreach (var clip in Clips)
            xml.Empty("Item", Gta6ResourceXml.Attr("folder", xml.HashText((uint)(clip.Key >> 32))) +
                Gta6ResourceXml.Attr("clip", xml.HashText((uint)clip.Key)) + Gta6ResourceXml.Attr("flags", clip.Flags));
        xml.Close();
        xml.Open("Ranges");
        foreach (var range in Ranges)
            xml.Empty("Item", Gta6ResourceXml.Attr("clip", range.Clip) + Gta6ResourceXml.Attr("start", range.Start) +
                Gta6ResourceXml.Attr("end", range.End) + Gta6ResourceXml.Attr("sampleRate", range.SampleRate) +
                Gta6ResourceXml.Attr("firstFrame", range.FirstFrame) + Gta6ResourceXml.Attr("frames", range.Frames) +
                (range.ClipKey == 0 ? "" : Gta6ResourceXml.Attr("clipKey", $"0x{range.ClipKey:X16}")));
        xml.Close();
        xml.Integers("FrameCounts", FrameCounts.Select(value => (long)value).ToArray());
        xml.Integers("Unknown_120", Unknown120.Select(value => (long)value).ToArray());
        if (Tags.Count == 0)
            xml.Empty("Tags");
        else
        {
            xml.Open("Tags");
            foreach (var (hash, value) in Tags)
                xml.Empty("Item", Gta6ResourceXml.Attr("hash", xml.HashText(hash)) + Gta6ResourceXml.Attr("value", value));
            xml.Close();
        }
        Database.Write(xml);
        xml.Close();
    }
}

/// <param name="Key">The clip's key in its clip dictionary, as clip dictionaries key clips: the low word is the joaat of the
/// clip name's last part, the high word of its folder (or of the dictionary name when it has none).</param>
public readonly record struct Gta6MatcherClip(int Index, ulong Key, int Flags);

/// <summary>A time range of a clip sampled into the database: frames <see cref="FirstFrame"/> on, at <see cref="SampleRate"/>.</summary>
/// <param name="End">The end time in seconds; -1 for the clip's end.</param>
public readonly record struct Gta6MatcherRange(int Clip, float Start, float End, float SampleRate, int FirstFrame, int Frames, ulong ClipKey);

/// <summary>
/// The frames of a motion matcher: the skeleton they were sampled with, the features each frame's vector is made of, the
/// per-dimension weights, the vectors themselves (half floats) and, for most databases, each frame's root transform.
/// </summary>
public sealed class Gta6MatcherDatabase
{
    /// <summary>The ways the vectors are stored (database +C8).</summary>
    public const int RowLayout = 1, TiledLayout = 3;

    public int Layout { get; private init; }
    public int FrameCount { get; private init; }
    public int Dimensions { get; private init; }
    public uint SchemaHash { get; private init; }
    public Gta6Skeleton? Skeleton { get; private init; }
    public Gta6MatcherReference? Reference { get; private init; }
    public IReadOnlyList<Gta6MatcherFeature> Features { get; private init; } = [];
    public IReadOnlyList<(uint Hash, int Count, uint Value)> Channels { get; private init; } = [];
    public IReadOnlyList<uint> FrameFlags { get; private init; } = [];
    /// <summary>Each frame's root transform: rotation, translation, scale (empty for the tiled databases).</summary>
    public IReadOnlyList<(Quaternion Rotation, Vector3 Translation, Vector3 Scale)> RootTransforms { get; private init; } = [];
    public IReadOnlyList<float> Weights { get; private init; } = [];
    public float Unknown0 { get; private init; }
    public float Unknown1 { get; private init; }
    public uint Unknown2 { get; private init; }
    public IReadOnlyList<float> DimensionOffsets { get; private init; } = [];
    /// <summary>The tiled databases' search levels: the sizes of the two arrays of 32-byte records of each, and a u32.</summary>
    public IReadOnlyList<(int First, int Second, uint Value)> Levels { get; private init; } = [];
    public int ClusterSize { get; private init; }

    float[] values = [];

    /// <summary>Dimension <paramref name="dimension"/> of frame <paramref name="frame"/>'s feature vector.</summary>
    public float Value(int frame, int dimension) => values[frame * Dimensions + dimension];

    // Database (0x138): +10 u32 ref count, +28 crSkeletonData*, +30 Reference* (or null), +38 {u32 count; u32 capacity;
    // Feature**}, +48 swiss table {u32 joaat(feature name); u32 feature index} (8-byte slots), +68 {count; capacity;
    // {u32 hash; u32 frames; u32 value}*}, +78 u32 -1, +7C u32 schema hash (shared by matchers with the same features),
    // +80 u16 row size in floats * 4 (dimensions rounded up to 8), +82 u16 dimensions * 4, +84 u8 [unknown], +90 {count;
    // capacity; u32*} per-frame flags, +A0 {count; capacity; Transform*} per-frame root transforms (0x30: quaternion, vector,
    // vector), +B0 {count; capacity; f32*} weights (count groups of 8, one per dimension), +C0 f32, +C4 f32 1, +C8 u32 layout,
    // +E8 {count; capacity; 32-byte block*} the vectors. Layout 1: +F8 u32 frames, +FC u32 dimensions, +100 u32 blocks a
    // frame, rows of half floats one after another. Layout 3: +F8 {dimensions; capacity; f32*} (0 in all files), +108
    // {3; 3; Level*} (Level: two {count; capacity; 32-byte record*}), +118 {3; 3; u32*}, +128 u32 frames, +12C u16 cluster
    // size, +12E u16 dimensions; the vectors in tiles of 8 frames, each dimension's 8 values together.
    internal static Gta6MatcherDatabase Read(Gta6Resource resource, long offset, string matcher)
    {
        if (offset < 0)
            throw new InvalidDataException($"Motion matcher {matcher} has no database.");
        int layout = (int)resource.U32(offset + 0xC8);
        int frames, dimensions;
        if (layout == RowLayout)
            (frames, dimensions) = ((int)resource.U32(offset + 0xF8), (int)resource.U32(offset + 0xFC));
        else if (layout == TiledLayout)
            (frames, dimensions) = ((int)resource.U32(offset + 0x128), resource.U16(offset + 0x12E));
        else
            throw new InvalidDataException($"Motion matcher {matcher}'s database has the unknown layout {layout}.");
        if (resource.U16(offset + 0x82) != dimensions * 4 || resource.U16(offset + 0x80) != (dimensions + 7) / 8 * 32)
            throw new InvalidDataException($"Motion matcher {matcher}'s database sizes do not match its {dimensions} dimensions.");

        // Features, named through the swiss table; their dimensions follow one another.
        var names = new Dictionary<int, uint>();
        foreach (long slot in resource.SwissSlots(offset + 0x48, 8))
            names[(int)resource.U32(slot + 4)] = resource.U32(slot);
        var features = new List<Gta6MatcherFeature>();
        var (featureCount, featureItems) = Gta6MatcherReader.Array32(resource, offset + 0x38);
        int next = 0;
        for (int i = 0; i < featureCount; i++)
        {
            var feature = Gta6MatcherFeature.Read(resource, resource.PointerAt(featureItems + i * 8L), names.GetValueOrDefault(i));
            if (feature.Offset != next)
                throw new InvalidDataException($"Feature {i} of motion matcher {matcher} starts at dimension {feature.Offset}, not {next}.");
            next += feature.Dimensions;
            features.Add(feature);
        }
        if (next != dimensions)
            throw new InvalidDataException($"The features of motion matcher {matcher} have {next} dimensions, its database {dimensions}.");

        var (channelCount, channelItems) = Gta6MatcherReader.Array32(resource, offset + 0x68);
        var channels = new (uint, int, uint)[channelCount];
        for (int i = 0; i < channelCount; i++)
            channels[i] = (resource.U32(channelItems + i * 12L), (int)resource.U32(channelItems + i * 12L + 4), resource.U32(channelItems + i * 12L + 8));

        var flags = Gta6MatcherReader.U32Array(resource, offset + 0x90);
        if (flags.Length != frames)
            throw new InvalidDataException($"Motion matcher {matcher} has {frames} frames and {flags.Length} frame flags.");
        var (transformCount, transformItems) = Gta6MatcherReader.Array32(resource, offset + 0xA0);
        if (transformCount != 0 && transformCount != frames)
            throw new InvalidDataException($"Motion matcher {matcher} has {frames} frames and {transformCount} root transforms.");
        var transforms = new (Quaternion, Vector3, Vector3)[transformCount];
        for (int i = 0; i < transformCount; i++)
        {
            var item = resource.Slice(transformItems + i * 0x30L, 0x30);
            transforms[i] = (new Quaternion(Gta6Resource.ReadVector3(item), Gta6Resource.F32(item[0x0C..])),
                Gta6Resource.ReadVector3(item[0x10..]), Gta6Resource.ReadVector3(item[0x20..]));
        }
        var (weightGroups, weightItems) = Gta6MatcherReader.Array32(resource, offset + 0xB0);
        if (weightGroups * 8 < dimensions)
            throw new InvalidDataException($"Motion matcher {matcher} has {weightGroups * 8} weights for {dimensions} dimensions.");
        var weights = new float[dimensions];
        for (int i = 0; i < dimensions; i++)
            weights[i] = resource.F32(weightItems + i * 4L);

        // The vectors, as half floats in 32-byte blocks.
        var (blocks, blockItems) = Gta6MatcherReader.Array32(resource, offset + 0xE8);
        var values = new float[frames * dimensions];
        var levels = new List<(int, int, uint)>();
        float[] dimensionOffsets = [];
        int clusterSize = 0;
        if (layout == RowLayout)
        {
            int perFrame = (int)resource.U32(offset + 0x100);
            if (perFrame != (dimensions + 15) / 16 || blocks != frames * perFrame)
                throw new InvalidDataException($"Motion matcher {matcher}'s {blocks} vector blocks do not hold {frames} frames of {dimensions}.");
            var data = resource.Slice(blockItems, blocks * 32L);
            for (int frame = 0; frame < frames; frame++)
                for (int d = 0; d < dimensions; d++)
                    values[frame * dimensions + d] = (float)BinaryPrimitives.ReadHalfLittleEndian(data[((frame * perFrame * 16 + d) * 2)..]);
        }
        else
        {
            int stored = dimensions + (dimensions & 1), tiles = (frames + 7) / 8;
            if (blocks * 2 != tiles * stored)
                throw new InvalidDataException($"Motion matcher {matcher}'s {blocks} vector blocks do not hold {frames} frames of {dimensions}.");
            var data = resource.Slice(blockItems, blocks * 32L);
            for (int frame = 0; frame < frames; frame++)
                for (int d = 0; d < dimensions; d++)
                    values[frame * dimensions + d] = (float)BinaryPrimitives.ReadHalfLittleEndian(data[((((frame >> 3) * stored + d) * 8 + (frame & 7)) * 2)..]);
            var (offsetCount, offsetItems) = Gta6MatcherReader.Array32(resource, offset + 0xF8);
            dimensionOffsets = new float[offsetCount];
            for (int i = 0; i < offsetCount; i++)
                dimensionOffsets[i] = resource.F32(offsetItems + i * 4L);
            var (levelCount, levelItems) = Gta6MatcherReader.Array32(resource, offset + 0x108);
            var levelValues = Gta6MatcherReader.U32Array(resource, offset + 0x118);
            for (int i = 0; i < levelCount; i++)
            {
                var (first, firstItems) = Gta6MatcherReader.Array32(resource, levelItems + i * 0x20L);
                var (second, secondItems) = Gta6MatcherReader.Array32(resource, levelItems + i * 0x20L + 0x10);
                resource.Slice(firstItems < 0 ? 0 : firstItems, first * 32L);
                resource.Slice(secondItems < 0 ? 0 : secondItems, second * 32L);
                levels.Add((first, second, i < levelValues.Length ? levelValues[i] : 0));
            }
            clusterSize = resource.U16(offset + 0x12C);
        }

        long referenceAt = resource.PointerAt(offset + 0x30);
        long skeletonAt = resource.PointerAt(offset + 0x28);
        return new Gta6MatcherDatabase
        {
            Layout = layout, FrameCount = frames, Dimensions = dimensions, SchemaHash = resource.U32(offset + 0x7C),
            Skeleton = skeletonAt < 0 ? null : Gta6Skeleton.Read(resource, skeletonAt),
            Reference = referenceAt < 0 ? null : Gta6MatcherReference.Read(resource, referenceAt),
            Features = features, Channels = channels, FrameFlags = flags, RootTransforms = transforms, Weights = weights,
            Unknown0 = resource.F32(offset + 0xC0), Unknown1 = resource.F32(offset + 0xC4), Unknown2 = resource.U8(offset + 0x84),
            DimensionOffsets = dimensionOffsets, Levels = levels, ClusterSize = clusterSize, values = values,
        };
    }

    // The values of up to this many frames are written; larger databases get the first rows and statistics.
    const int MaxRows = 128, TruncatedRows = 32;

    internal void Write(Gta6ResourceXml xml)
    {
        xml.Open("Database");
        xml.Value("Layout", Layout);
        xml.Value("FrameCount", FrameCount);
        xml.Value("Dimensions", Dimensions);
        xml.HexValue("SchemaHash", SchemaHash);
        xml.Value("Unknown_C0", Unknown0);
        xml.Value("Unknown_C4", Unknown1);
        xml.Value("Unknown_84", Unknown2);
        if (Skeleton != null)
            Gta6MatcherReader.WriteSkeleton(xml, Skeleton);
        Reference?.Write(xml);

        xml.Open("Features");
        foreach (var feature in Features)
            feature.Write(xml);
        xml.Close();
        if (Channels.Count == 0)
            xml.Empty("Channels");
        else
        {
            xml.Open("Channels");
            foreach (var (hash, count, value) in Channels)
                xml.Empty("Item", Gta6ResourceXml.Attr("hash", xml.HashText(hash)) + Gta6ResourceXml.Attr("frames", count) +
                    Gta6ResourceXml.Attr("value", Gta6ResourceXml.Hex(value)));
            xml.Close();
        }
        xml.Floats("Weights", Weights, Math.Max(1, Math.Min(Dimensions, 12)));
        if (Layout == TiledLayout)
        {
            xml.Value("ClusterSize", ClusterSize);
            xml.Floats("DimensionOffsets", DimensionOffsets, Math.Max(1, Math.Min(Dimensions, 12)));
            xml.Open("Levels");
            foreach (var (first, second, value) in Levels)
                xml.Empty("Item", Gta6ResourceXml.Attr("first", first) + Gta6ResourceXml.Attr("second", second) + Gta6ResourceXml.Attr("value", value));
            xml.Close();
        }

        // Statistics of each dimension over all frames, then the vectors themselves.
        xml.Open("FeatureStatistics");
        int featureIndex = 0;
        for (int d = 0; d < Dimensions; d++)
        {
            while (featureIndex < Features.Count - 1 && d >= Features[featureIndex].Offset + Features[featureIndex].Dimensions)
                featureIndex++;
            float min = float.MaxValue, max = float.MinValue;
            double sum = 0, squares = 0;
            for (int f = 0; f < FrameCount; f++)
            {
                float v = Value(f, d);
                min = Math.Min(min, v);
                max = Math.Max(max, v);
                sum += v;
                squares += (double)v * v;
            }
            double mean = FrameCount == 0 ? 0 : sum / FrameCount;
            double deviation = FrameCount == 0 ? 0 : Math.Sqrt(Math.Max(0, squares / FrameCount - mean * mean));
            var feature = Features.Count == 0 ? null : Features[featureIndex];
            xml.Empty("Item", Gta6ResourceXml.Attr("dimension", d) +
                (feature == null ? "" : Gta6ResourceXml.Attr("feature", feature.Label(xml)) + Gta6ResourceXml.Attr("component", d - feature.Offset)) +
                (FrameCount == 0 ? "" : Gta6ResourceXml.Attr("min", min) + Gta6ResourceXml.Attr("max", max)) +
                Gta6ResourceXml.Attr("mean", (float)mean) + Gta6ResourceXml.Attr("deviation", (float)deviation));
        }
        xml.Close();
        int rows = FrameCount <= MaxRows ? FrameCount : TruncatedRows;
        var shown = new float[rows * Dimensions];
        Array.Copy(values, shown, shown.Length);
        string truncation = rows == FrameCount ? "" : $" (the first {rows} of {FrameCount} frames)";
        xml.Text("FeatureValuesNote", $"One line per frame, {Dimensions} values{truncation}.");
        xml.Floats("FeatureValues", shown, Math.Max(1, Dimensions));
        xml.Integers("FrameFlags", FrameFlags.Select(flag => (long)flag).ToArray());
        if (RootTransforms.Count != 0)
        {
            xml.Text("RootTransformsNote", "One line per frame: rotation x y z w, translation x y z, scale x y z.");
            var transforms = new List<float>(RootTransforms.Count * 10);
            foreach (var (rotation, translation, scale) in RootTransforms)
                transforms.AddRange([rotation.X, rotation.Y, rotation.Z, rotation.W, translation.X, translation.Y, translation.Z, scale.X, scale.Y, scale.Z]);
            xml.Floats("RootTransforms", transforms, 10);
        }
        xml.Close();
    }
}

/// <summary>
/// One feature of a database's vectors. Type 1 is a bone: its position (component bit 0, 3 dimensions), velocity (bit 1,
/// 3) and a third vector (bit 3, 3) in the reference frame. Type 5 is a trajectory or facing feature without a bone.
/// </summary>
public sealed record Gta6MatcherFeature(uint Name, int Type, int Offset, int Dimensions, uint Bone, uint Components,
    uint Hash18, uint Hash1C, uint Hash24, float Time, uint Flags)
{
    public const int BoneType = 1, TrajectoryType = 5;

    // Feature (type 1: 0x30, type 5: 0x50): +00 u64 0, +08 u32 first dimension, +0C u16 dimensions, +0E u16 type. Type 1:
    // +18 u32 bone id, +1C u32 components. Type 5: +18 u32 hash, +1C u32 hash, +24 u32 hash, +38 f32 time, +3C u32 flags.
    internal static Gta6MatcherFeature Read(Gta6Resource resource, long offset, uint name)
    {
        if (offset < 0)
            throw new InvalidDataException("A motion matcher feature pointer is null.");
        var head = resource.Slice(offset, 0x30);
        int type = Gta6Resource.U16(head[0x0E..]);
        int first = (int)Gta6Resource.U32(head[0x08..]), dimensions = Gta6Resource.U16(head[0x0C..]);
        return type switch
        {
            BoneType => new Gta6MatcherFeature(name, type, first, dimensions, Gta6Resource.U32(head[0x18..]), Gta6Resource.U32(head[0x1C..]), 0, 0, 0, 0, 0),
            TrajectoryType => new Gta6MatcherFeature(name, type, first, dimensions, 0, 0, resource.U32(offset + 0x18), resource.U32(offset + 0x1C),
                resource.U32(offset + 0x24), resource.F32(offset + 0x38), resource.U32(offset + 0x3C)),
            _ => throw new InvalidDataException($"Motion matcher feature type {type} is not known."),
        };
    }

    internal string Label(Gta6ResourceXml xml) => Name != 0 ? xml.HashText(Name) : Type == BoneType ? xml.BoneText(Bone) : $"#{Offset}";

    internal void Write(Gta6ResourceXml xml)
    {
        xml.Open("Item", Gta6ResourceXml.Attr("type", Type == BoneType ? "Bone" : Type == TrajectoryType ? "Trajectory" : Type.ToString()));
        xml.Hash("Name", Name);
        xml.Value("FirstDimension", Offset);
        xml.Value("Dimensions", Dimensions);
        if (Type == BoneType)
        {
            xml.Bone("BoneId", Bone);
            xml.HexValue("Components", Components);
        }
        else
        {
            xml.Hash("Hash_18", Hash18);
            xml.Hash("Hash_1C", Hash1C);
            xml.Hash("Hash_24", Hash24);
            xml.Value("Time", Time);
            xml.HexValue("Flags", Flags);
        }
        xml.Close();
    }
}

/// <summary>
/// The frame the features are measured in. Type 1: a transform and weighted bones (e.g. the spine and thighs); type 2:
/// two weighted bones (the feet).
/// </summary>
public sealed record Gta6MatcherReference(int Type, Quaternion Rotation, Vector3 Translation, Vector3 Scale,
    IReadOnlyList<(uint Bone, float Weight)> Bones, uint Value)
{
    // Reference: +00 u64 0, +08 u32 type. Type 1 (0x60): +10 quaternion, +20 vector, +30 vector, +40 {u32 count; u32
    // capacity; u32* bone ids}, +50 the same of f32 weights, +5C u32. Type 2 (0x20): +10 two u32 bone ids, +18 two f32 weights.
    internal static Gta6MatcherReference Read(Gta6Resource resource, long offset)
    {
        int type = (int)resource.U32(offset + 8);
        if (type == 2)
            return new Gta6MatcherReference(type, Quaternion.Identity, Vector3.Zero, Vector3.One,
                [(resource.U32(offset + 0x10), resource.F32(offset + 0x18)), (resource.U32(offset + 0x14), resource.F32(offset + 0x1C))], 0);
        if (type != 1)
            throw new InvalidDataException($"Motion matcher reference type {type} is not known.");
        var data = resource.Slice(offset, 0x60);
        var bones = Gta6MatcherReader.U32ArrayAt(resource, offset + 0x40);
        var weights = Gta6MatcherReader.U32ArrayAt(resource, offset + 0x50);
        if (bones.Length != weights.Length)
            throw new InvalidDataException("A motion matcher reference has different numbers of bones and weights.");
        return new Gta6MatcherReference(type, new Quaternion(Gta6Resource.ReadVector3(data[0x10..]), Gta6Resource.F32(data[0x1C..])),
            Gta6Resource.ReadVector3(data[0x20..]), Gta6Resource.ReadVector3(data[0x30..]),
            bones.Select((bone, i) => (bone, BitConverter.UInt32BitsToSingle(weights[i]))).ToArray(), Gta6Resource.U32(data[0x5C..]));
    }

    internal void Write(Gta6ResourceXml xml)
    {
        xml.Open("Reference", Gta6ResourceXml.Attr("type", Type));
        if (Type == 1)
        {
            xml.Vector("Rotation", Rotation.X, Rotation.Y, Rotation.Z, Rotation.W);
            xml.Vector("Translation", Translation.X, Translation.Y, Translation.Z);
            xml.Vector("Scale", Scale.X, Scale.Y, Scale.Z);
            xml.Value("Unknown_5C", Value);
        }
        xml.Open("Bones");
        foreach (var (bone, weight) in Bones)
            xml.Empty("Item", Gta6ResourceXml.Attr("bone", xml.BoneText(bone)) + Gta6ResourceXml.Attr("weight", weight));
        xml.Close();
        xml.Close();
    }
}

/// <summary>Reading helpers shared by the motion and pose matchers.</summary>
static class Gta6MatcherReader
{
    /// <summary>An array of <c>{u32 count; u32 capacity; T* items}</c>; the items' offset is -1 when there are none.</summary>
    public static (int Count, long Items) Array32(Gta6Resource resource, long offset)
    {
        uint count = resource.U32(offset);
        if (count > resource.U32(offset + 4) || count > 1 << 24)
            throw new InvalidDataException("A GTA VI array's count exceeds its capacity.");
        long items = resource.PointerAt(offset + 8);
        if (count != 0 && items < 0)
            throw new InvalidDataException("A GTA VI array has items but no data.");
        return ((int)count, items);
    }

    public static uint[] U32Array(Gta6Resource resource, long offset) => U32ArrayAt(resource, offset);

    public static uint[] U32ArrayAt(Gta6Resource resource, long offset)
    {
        var (count, items) = Array32(resource, offset);
        var data = count == 0 ? [] : resource.Slice(items, count * 4L);
        var result = new uint[count];
        for (int i = 0; i < count; i++)
            result[i] = Gta6Resource.U32(data[(i * 4)..]);
        return result;
    }

    public static ushort[] U16Array(Gta6Resource resource, long offset)
    {
        var (count, items) = Array32(resource, offset);
        var data = count == 0 ? [] : resource.Slice(items, count * 2L);
        var result = new ushort[count];
        for (int i = 0; i < count; i++)
            result[i] = Gta6Resource.U16(data[(i * 2)..]);
        return result;
    }

    public static void WriteSkeleton(Gta6ResourceXml xml, Gta6Skeleton skeleton)
    {
        xml.Open("Skeleton", Gta6ResourceXml.Attr("bones", skeleton.Bones.Count));
        foreach (var bone in skeleton.Bones)
            xml.Empty("Item", Gta6ResourceXml.Attr("name", bone.Name.Length > 0 ? bone.Name : xml.BoneText(bone.Id)) +
                Gta6ResourceXml.Attr("parent", bone.Parent < 0 ? "" : skeleton.Bones[bone.Parent].Name));
        xml.Close();
    }
}
