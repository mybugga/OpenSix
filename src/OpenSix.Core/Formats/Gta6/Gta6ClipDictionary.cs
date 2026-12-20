using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// A track of a GTA VI animation: what it drives (a bone, the mover, a camera or a facial control) and the kind of value
/// it stores. Unlike GTA V's 4-byte tracks, both ids are joaat hashes: the bone id of the bone's name (0 for the mover and
/// root tracks) and the type of the track type's name, such as <c>boneRotation</c>.
/// </summary>
public readonly record struct Gta6AnimationTrack(uint BoneId, uint Type, int Format)
{
    public const int QuaternionFormat = 0, Vector3Format = 2, Vector2Format = 3, FloatFormat = 4;

    // Track type names, confirmed by hashing; the mover's unnamed rotation and translation types are named for their use.
    static readonly Dictionary<uint, string> TypeNames = new()
    {
        [0x98E1750C] = "boneRotation", [0xF791A95F] = "boneTranslation", [0x7AAA9F60] = "boneScale",
        [0x2DEEFADD] = "genericControl", [0xF5C3A5B6] = "genericTranslation", [0xD1E00769] = "genericRotation",
        [0x364D3BDB] = "facialTranslation", [0x9D1E216D] = "cameraLimit",
        [0x6DDEF121] = "cameraTranslation", [0xD9AD1A74] = "cameraRotation", [0x4A5A04F4] = "cameraFieldOfView",
        [0x60D0644C] = "firstPersonCameraWeight", [0x70977DD5] = "moverDeltaTranslation", [0x70D27729] = "moverDeltaRotation",
        [0x103CA38A] = "Mover rotation", [0x7E58C0A0] = "Mover translation",
    };

    // The main bones of the human skeleton; every one of these hashes is used by the game's animations.
    static readonly Dictionary<uint, string> BoneNames = new[]
    {
        "SKEL_ROOT", "SKEL_Pelvis", "SKEL_Spine_Root", "SKEL_Spine0", "SKEL_Spine1", "SKEL_Spine2", "SKEL_Spine3", "SKEL_Spine4",
        "SKEL_Neck0", "SKEL_Neck1", "SKEL_Head", "SKEL_L_Clavicle", "SKEL_L_UpperArm", "SKEL_L_Forearm", "SKEL_L_Hand",
        "SKEL_R_Clavicle", "SKEL_R_UpperArm", "SKEL_R_Forearm", "SKEL_R_Hand", "SKEL_L_Thigh", "SKEL_L_Calf", "SKEL_L_Foot",
        "SKEL_L_Toe0", "SKEL_R_Thigh", "SKEL_R_Calf", "SKEL_R_Foot", "SKEL_R_Toe0", "PH_L_Hand", "PH_R_Hand", "IK_L_Hand", "IK_R_Hand",
    }.ToDictionary(GtaHash.Joaat);

    /// <summary>The number of components the track's values have: 4 for a quaternion (x, y, z, w), down to 1 for a float.</summary>
    public int ComponentCount => Format switch { Vector3Format => 3, Vector2Format => 2, FloatFormat => 1, _ => 4 };

    public string FormatName => Format switch
    {
        QuaternionFormat => "Quaternion",
        Vector3Format => "Vector3",
        Vector2Format => "Vector2",
        FloatFormat => "Float",
        _ => $"Format {Format}",
    };

    public string TypeName => TypeNames.GetValueOrDefault(Type) ?? $"0x{Type:X8}";

    /// <summary>The name of a track type hash, when it is one of the known types.</summary>
    public static string? TypeNameOf(uint type) => TypeNames.GetValueOrDefault(type);

    /// <summary>The bone's name when it is one of the skeleton's main bones, otherwise null.</summary>
    public string? BoneName => BoneNames.GetValueOrDefault(BoneId);
}

/// <summary>One animation a clip plays: the animation's time runs from <see cref="StartTime"/> at <see cref="Rate"/>.</summary>
/// <param name="Animation">The animation, or null when the clip refers to one outside the dictionary (in a cutscene take,
/// one of its <c>-N.zad</c> sections until they are attached).</param>
/// <param name="TimeWarp">Points mapping clip time (X) to the time the rate is applied to (Y), or none.</param>
public sealed record Gta6ClipPart(Gta6Animation? Animation, uint AnimationKey, float StartTime, float EndTime, float Rate,
    IReadOnlyList<Vector2> TimeWarp)
{
    /// <summary>
    /// The layer the part belongs to. A clip's layers play one after another; the parts of one layer play together. Clips
    /// outside cutscenes have one layer; a cutscene take's actor clips have one per camera cut.
    /// </summary>
    public int Layer { get; init; }

    /// <summary>The clip time at which the part's layer starts.</summary>
    public float ClipStart { get; init; }

    /// <summary>The time the part plays for, in clip seconds: its layer's duration in all game data.</summary>
    public float Duration => Rate > 0 ? (EndTime - StartTime) / Rate : 0;

    /// <summary>
    /// The animation time shown at a clip time. The time-warp points' meaning is inferred from the data: they run from
    /// {0, 0} to {duration, duration} and align the clip's last 30 fps frame with a slower animation's last own frame.
    /// </summary>
    public float AnimationTime(float clipTime)
    {
        clipTime -= ClipStart;
        float warped = clipTime;
        if (TimeWarp.Count > 1)
        {
            int segment = 0;
            while (segment < TimeWarp.Count - 2 && clipTime >= TimeWarp[segment + 1].X)
                segment++;
            // Two points can share the clip's end time, the second giving the time at the very end.
            Vector2 a = TimeWarp[segment], b = TimeWarp[segment + 1];
            warped = b.X > a.X ? a.Y + (clipTime - a.X) * (b.Y - a.Y) / (b.X - a.X) : b.Y;
        }
        return StartTime + warped * Rate;
    }
}

/// <summary>
/// A clip: several animations played together, the same motion split by sample rate (<c>…_0.anim</c> at 30 fps with the
/// root, mover and fast bones, <c>_1</c> at 15 fps, <c>_2</c> at 10 fps and so on), each holding its own tracks. A
/// cutscene take's clips (one per actor or camera cut) play layers one after another instead, one per camera cut, each a
/// time range of an animation shared with other actors.
/// </summary>
/// <param name="Key">The dictionary key: the low word is the joaat of the clip name's last part, the high word of its
/// folder, or of the dictionary name when it has none.</param>
public sealed record Gta6Clip(ulong Key, string Name, uint Type, float Duration, IReadOnlyList<Gta6ClipPart> Parts)
{
    /// <summary>The number of layers the clip plays one after another (camera cuts, in a cutscene take).</summary>
    public int LayerCount => Parts.Count == 0 ? 0 : Parts.Max(part => part.Layer) + 1;

    /// <summary>The distinct animations the clip plays.</summary>
    public IEnumerable<Gta6Animation> Animations => Parts.Select(part => part.Animation).OfType<Gta6Animation>().Distinct();

    /// <summary>The highest frame rate of the clip's animations, at which its timeline is stepped.</summary>
    public float FramesPerSecond => Parts.Select(part => part.Animation?.FramesPerSecond ?? 0).DefaultIfEmpty(0).Max();

    public int FrameCount => FramesPerSecond > 0 ? (int)MathF.Round(Duration * FramesPerSecond) + 1 : 1;

    /// <summary>Decodes the clip's animations, merging their tracks into one list.</summary>
    public Gta6ClipMotion DecodeMotion() => new(this);
}

/// <summary>
/// A GTA VI animation: its frames are split into sequences of packed channels, as GTA V's, which
/// <see cref="DecodeMotion"/> decodes.
/// </summary>
public sealed class Gta6Animation
{
    readonly Gta6ClipDictionary.Reader reader;
    readonly long[] sequences;

    internal Gta6Animation(Gta6ClipDictionary.Reader reader, long offset, ulong key)
    {
        this.reader = reader;
        Key = key;
        var header = reader.Slice(offset, 0x70);
        FrameCount = BinaryPrimitives.ReadUInt16LittleEndian(header[0x24..]);
        SequenceStride = BinaryPrimitives.ReadUInt16LittleEndian(header[0x26..]);
        Duration = BinaryPrimitives.ReadSingleLittleEndian(header[0x28..]);
        Hash = BinaryPrimitives.ReadUInt32LittleEndian(header[0x2C..]);
        string name = reader.CString(reader.Pointer(offset + 0x30)) ?? "";
        Name = name.Length == 0 ? $"0x{key:X16}" : Gta6ClipDictionary.ShortName(name, ".anim");

        int count = BinaryPrimitives.ReadUInt16LittleEndian(header[0x58..]);
        sequences = new long[count];
        long table = count == 0 ? 0 : reader.Pointer(offset + 0x50);
        for (int i = 0; i < count; i++)
            sequences[i] = reader.Pointer(table + i * 8);

        count = BinaryPrimitives.ReadUInt16LittleEndian(header[0x68..]);
        var tracks = new Gta6AnimationTrack[count];
        if (count != 0)
        {
            var rows = reader.Slice(reader.Pointer(offset + 0x60), count * 12);
            for (int i = 0; i < count; i++)
            {
                var row = rows[(i * 12)..];
                tracks[i] = new Gta6AnimationTrack(BinaryPrimitives.ReadUInt32LittleEndian(row),
                    BinaryPrimitives.ReadUInt32LittleEndian(row[4..]), (int)BinaryPrimitives.ReadUInt32LittleEndian(row[8..]));
            }
        }
        Tracks = tracks;
    }

    /// <summary>The animation dictionary's key: the joaat of the name without <c>pack:/</c> and <c>.anim</c>.</summary>
    public ulong Key { get; }
    /// <summary>The header's hash, which is not the joaat of any form of the name.</summary>
    public uint Hash { get; }
    public string Name { get; }
    public int FrameCount { get; }
    /// <summary>Frames between the starts of consecutive sequences, which share their boundary frame.</summary>
    public int SequenceStride { get; }
    public float Duration { get; }
    public int SequenceCount => sequences.Length;
    public IReadOnlyList<Gta6AnimationTrack> Tracks { get; }

    public float FramesPerSecond => FrameCount > 1 && Duration > 0 ? (FrameCount - 1) / Duration : 0;

    public Gta6AnimationMotion DecodeMotion()
    {
        var data = new (byte[] Data, Gta6AnimationMotion.SequenceHeader Header)[sequences.Length];
        for (int i = 0; i < sequences.Length; i++)
        {
            var header = new Gta6AnimationMotion.SequenceHeader(reader.Slice(sequences[i], 0x20));
            data[i] = (reader.Slice(sequences[i] + 0x20, header.DataLength).ToArray(), header);
        }
        return new Gta6AnimationMotion(this, data);
    }
}

/// <summary>
/// A GTA VI (Xbox Series) clip dictionary: an RPF9 resource of type 67 (<c>zcd</c>), the counterpart of GTA V's
/// <c>ycd</c>. The root names the dictionary and maps its clips; an animation dictionary inside the same resource maps the
/// animations they play. A cutscene take's dictionary (<c>cin@&lt;cutscene&gt;_&lt;scene&gt;_p&lt;part&gt;_t&lt;take&gt;</c>) also
/// names the animation dictionaries beside it, its <c>-N.zad</c> sections, that hold the rest of its animations; see
/// <see cref="AttachSections"/>.
/// </summary>
public sealed class Gta6ClipDictionary
{
    public const uint ResourceKind = 67;
    /// <summary>Clip types: one animation (vehicle dictionaries), or layers of animations played together.</summary>
    public const uint SingleAnimationClip = 1, LayeredClip = 2;

    public string Name { get; }
    /// <summary>The joaat of <see cref="Name"/>.</summary>
    public uint Hash { get; }
    public IReadOnlyList<Gta6Clip> Clips { get; }
    /// <summary>The animations of the dictionary's own animation dictionary.</summary>
    public IReadOnlyList<Gta6Animation> Animations { get; }

    /// <summary>
    /// The animation dictionaries the clips play from, by index: the dictionary's own first (<c>&lt;name&gt;-0</c>), then for
    /// a cutscene take its <c>-1.zad</c>, <c>-2.zad</c>… sections, with the dictionary once attached.
    /// </summary>
    public IReadOnlyList<Gta6AnimationSection> Sections { get; }

    /// <summary>The sections that hold animations the clips play but are not attached.</summary>
    public IEnumerable<Gta6AnimationSection> MissingSections => Sections.Where(section => section.Dictionary == null);

    // The section each animation key's animation is in (the high word of the root's animation key set).
    readonly IReadOnlyDictionary<uint, int> keySections;

    Gta6ClipDictionary(string name, uint hash, IReadOnlyList<Gta6Clip> clips, IReadOnlyList<Gta6Animation> animations,
        IReadOnlyList<Gta6AnimationSection> sections, IReadOnlyDictionary<uint, int> keySections)
    {
        Name = name;
        Hash = hash;
        Clips = clips;
        Animations = animations;
        Sections = sections;
        this.keySections = keySections;
    }

    /// <param name="data">The resource's inflated data. Every pointer in the game's files is into its system section.</param>
    /// <param name="resourceFlags">The resource record's page flags; the low word's size is the system section's.</param>
    public static Gta6ClipDictionary Load(byte[] data, ulong resourceFlags)
    {
        var reader = new Reader(data, (long)(resourceFlags & 0xFFFFFFF0));
        if (BinaryPrimitives.ReadUInt64LittleEndian(reader.Slice(0, 0xB0)) != 0)
            throw new InvalidDataException("This is not a GTA VI clip dictionary.");
        string name = reader.AtString(0x38);
        uint hash = reader.U32(0x68);

        // The animation dictionaries: {AnimDictionary* dictionary; u32 joaat(name); u32 1 when inline}. The first is the
        // dictionary's own (<name>-0); a cutscene take's others have no pointer and name its <name>-N.zad sections.
        var animations = new Dictionary<long, Gta6Animation>();
        var sections = new List<Gta6AnimationSection>();
        int count = reader.U16(0x78);
        long list = count == 0 ? 0 : reader.Pointer(0x70);
        for (int i = 0; i < count; i++)
        {
            long offset = reader.Pointer(list + i * 16);
            uint sectionHash = reader.U32(list + i * 16 + 8);
            string sectionName = $"{name}-{i}";
            Gta6AnimationDictionary? inline = null;
            if (offset != 0)
            {
                inline = new Gta6AnimationDictionary(reader, offset);
                foreach (var (position, animation) in inline.Offsets)
                    animations.TryAdd(position, animation);
            }
            sections.Add(new Gta6AnimationSection(i, sectionHash, GtaHash.Joaat(sectionName) == sectionHash ? sectionName : null, inline));
        }

        // The keys of every animation the clips play: the low word the animation's key, the high word its section.
        var keySections = new Dictionary<uint, int>();
        foreach (ulong key in reader.KeySet(0x80))
            keySections.TryAdd((uint)key, (int)(key >> 32));

        var clips = new List<Gta6Clip>();
        foreach (var (key, value) in reader.Map(0x48))
            if (value != 0)
                clips.Add(ReadClip(reader, value, key, animations));
        return new Gta6ClipDictionary(name, hash, clips.AsReadOnly(), animations.Values.Distinct().ToArray(), sections.AsReadOnly(), keySections);
    }

    /// <summary>
    /// A dictionary of one clip per animation, each playing the whole animation: how a cutscene section (<c>.zad</c>),
    /// which has no clips of its own, is shown.
    /// </summary>
    public static Gta6ClipDictionary FromAnimations(Gta6AnimationDictionary dictionary)
    {
        var clips = dictionary.Animations.Select(animation => new Gta6Clip(animation.Key, animation.Name, SingleAnimationClip, animation.Duration,
            [new Gta6ClipPart(animation, (uint)animation.Key, 0, animation.Duration, 1, [])])).ToArray();
        return new Gta6ClipDictionary(dictionary.Name, dictionary.Hash, clips, dictionary.Animations,
            [new Gta6AnimationSection(0, dictionary.Hash, dictionary.Name, dictionary)], new Dictionary<uint, int>());
    }

    /// <summary>
    /// The dictionary with a cutscene take's sections attached: each matched to the section it is by its name's hash, and
    /// every clip part that plays an animation of it given that animation. Dictionaries that are none of its sections are
    /// ignored.
    /// </summary>
    public Gta6ClipDictionary AttachSections(IEnumerable<Gta6AnimationDictionary> dictionaries)
    {
        var sections = Sections.ToArray();
        foreach (var dictionary in dictionaries)
            for (int i = 0; i < sections.Length; i++)
                if (sections[i].Dictionary == null && sections[i].Hash == dictionary.Hash)
                    sections[i] = sections[i] with { Dictionary = dictionary };

        // An animation key is found in the section the key set names, or else in any attached section.
        var bySection = sections.Where(section => section.Dictionary != null)
            .ToDictionary(section => section.Index, section => section.Dictionary!.Animations.ToLookup(animation => (uint)animation.Key));
        Gta6Animation? Find(uint key)
        {
            if (keySections.TryGetValue(key, out int index) && bySection.TryGetValue(index, out var lookup) && lookup[key].FirstOrDefault() is { } found)
                return found;
            return bySection.Values.Select(animations => animations[key].FirstOrDefault()).FirstOrDefault(animation => animation != null);
        }

        var clips = Clips.Select(clip => clip.Parts.All(part => part.Animation != null) ? clip : clip with
        {
            Parts = clip.Parts.Select(part => part.Animation != null ? part : part with { Animation = Find(part.AnimationKey) }).ToArray(),
        }).ToArray();
        return new Gta6ClipDictionary(Name, Hash, clips, Animations, sections, keySections);
    }

    // Clip: +20 type, +28 name. Type 1 (0xA0, one animation, as vehicle dictionaries use): +68 animation, +70 its key, +90
    // start, +94 end, +98 rate. Type 2 (0x90): +68 layers ({ClipAnimRef* refs; u16 count; f32 duration}, 0x18 each), +70
    // layer count, +78 duration. ClipAnimRef (0x38): +00 animation, +08 its key, +10 time-warp points ({clip time,
    // animation time, 0, 0}), +18 their count, +28 start, +2C end, +30 rate. Clips outside cutscenes have one layer; a
    // cutscene take's play one per camera cut, one after another, their durations adding up to the clip's.
    static Gta6Clip ReadClip(Reader reader, long offset, ulong key, Dictionary<long, Gta6Animation> animations)
    {
        string name = reader.AtString(offset + 0x28);
        uint type = reader.U32(offset + 0x20);
        string shortName = name.Length == 0 ? $"0x{key:X16}" : ShortName(name, ".clip");
        if (type == SingleAnimationClip)
        {
            float start = reader.F32(offset + 0x90), end = reader.F32(offset + 0x94), rate = reader.F32(offset + 0x98);
            var single = new Gta6ClipPart(animations.GetValueOrDefault(reader.Pointer(offset + 0x68)), reader.U32(offset + 0x70), start, end,
                rate, []);
            return new Gta6Clip(key, shortName, type, single.Duration, [single]);
        }
        if (type != LayeredClip)
            throw new InvalidDataException($"The GTA VI clip {shortName} has the unknown type {type}.");
        var parts = new List<Gta6ClipPart>();
        int layers = reader.U16(offset + 0x70);
        long layer = layers == 0 ? 0 : reader.Pointer(offset + 0x68);
        float layerStart = 0;
        for (int i = 0; i < layers; i++, layer += 0x18)
        {
            int count = reader.U16(layer + 8);
            long part = count == 0 ? 0 : reader.Pointer(layer);
            for (int j = 0; j < count; j++, part += 0x38)
            {
                var row = reader.Slice(part, 0x38);
                var warp = new Vector2[BinaryPrimitives.ReadUInt16LittleEndian(row[0x18..])];
                long points = warp.Length == 0 ? 0 : reader.Pointer(part + 0x10);
                for (int k = 0; k < warp.Length; k++)
                    warp[k] = new Vector2(reader.F32(points + k * 16), reader.F32(points + k * 16 + 4));
                parts.Add(new Gta6ClipPart(animations.GetValueOrDefault(reader.Pointer(part)), BinaryPrimitives.ReadUInt32LittleEndian(row[8..]),
                    BinaryPrimitives.ReadSingleLittleEndian(row[0x28..]), BinaryPrimitives.ReadSingleLittleEndian(row[0x2C..]),
                    BinaryPrimitives.ReadSingleLittleEndian(row[0x30..]), warp) { Layer = i, ClipStart = layerStart });
            }
            layerStart += reader.F32(layer + 0x10);
        }
        return new Gta6Clip(key, shortName, type, reader.F32(offset + 0x78), parts.AsReadOnly());
    }

    internal static string ShortName(string name, string extension)
    {
        if (name.StartsWith("pack:/", StringComparison.OrdinalIgnoreCase))
            name = name[6..];
        return name.EndsWith(extension, StringComparison.OrdinalIgnoreCase) ? name[..^extension.Length] : name;
    }

    /// <summary>Reads the resource's structures; a pointer of 0 reads as offset 0, which no structure but the root uses.</summary>
    internal sealed class Reader(byte[] data, long systemSize)
    {
        public ReadOnlySpan<byte> Slice(long offset, long length)
        {
            if (offset < 0 || length < 0 || offset > data.Length - length)
                throw new InvalidDataException("Data in the GTA VI clip dictionary lies outside the resource.");
            return data.AsSpan((int)offset, (int)length);
        }

        public ushort U16(long offset) => BinaryPrimitives.ReadUInt16LittleEndian(Slice(offset, 2));
        public uint U32(long offset) => BinaryPrimitives.ReadUInt32LittleEndian(Slice(offset, 4));
        public float F32(long offset) => BinaryPrimitives.ReadSingleLittleEndian(Slice(offset, 4));

        // Pointers into the system section start at 0x50000000, into the graphics section at 0x60000000.
        public long Pointer(long offset)
        {
            ulong pointer = BinaryPrimitives.ReadUInt64LittleEndian(Slice(offset, 8));
            long result = (pointer >> 28) switch
            {
                0 when pointer == 0 => 0,
                5 => (long)(pointer & 0x0FFFFFFF),
                6 => systemSize + (long)(pointer & 0x0FFFFFFF),
                _ => throw new InvalidDataException($"Invalid GTA VI resource pointer 0x{pointer:X}."),
            };
            return result < data.Length ? result : throw new InvalidDataException($"The GTA VI resource pointer 0x{pointer:X} lies outside the resource.");
        }

        public string? CString(long offset)
        {
            if (offset == 0)
                return null;
            var rest = Slice(offset, data.Length - offset);
            int end = rest.IndexOf((byte)0);
            return end < 0 ? throw new InvalidDataException("A GTA VI clip dictionary string is not terminated.") : Encoding.Latin1.GetString(rest[..end]);
        }

        // atString (16 bytes): {char* text; u16 length; u16 length + 1}, or the text itself when byte 15 has bit 7 set
        // (up to 15 characters, the low bits being the length).
        public string AtString(long offset)
        {
            var value = Slice(offset, 16);
            if ((value[15] & 0x80) != 0)
            {
                int length = value[15] & 0x7F;
                if (length > 15 || value[length] != 0)
                    throw new InvalidDataException("A GTA VI clip dictionary has an invalid inline string.");
                return Encoding.Latin1.GetString(value[..length]);
            }
            string? text = CString(Pointer(offset));
            if (text != null && text.Length != BinaryPrimitives.ReadUInt16LittleEndian(value[8..]))
                throw new InvalidDataException("A GTA VI clip dictionary string does not match its length.");
            return text ?? "";
        }

        // atMap: {Entry** buckets; u16 bucket count; ...; u16 entry count at +10}; Entry: {u64 key; T* value; Entry* next}.
        public List<(ulong Key, long Value)> Map(long offset, bool validateBuckets = false)
        {
            int buckets = U16(offset + 8), count = U16(offset + 0x10);
            var entries = new List<(ulong, long)>(count);
            long table = buckets == 0 ? 0 : Pointer(offset);
            if (table == 0 && count != 0)
                throw new InvalidDataException("A GTA VI clip dictionary map has entries but no buckets.");
            var visited = new HashSet<long>();
            for (int i = 0; table != 0 && i < buckets; i++)
            {
                for (long entry = Pointer(table + i * 8); entry != 0; entry = Pointer(entry + 0x10))
                {
                    if (!visited.Add(entry) || visited.Count > count)
                        throw new InvalidDataException("A GTA VI clip dictionary map exceeds its declared entry count or repeats a link.");
                    ulong key = BinaryPrimitives.ReadUInt64LittleEndian(Slice(entry, 8));
                    if (validateBuckets && key % (uint)buckets != (uint)i)
                        throw new InvalidDataException("A GTA VI clip dictionary key is in the wrong lookup bucket.");
                    entries.Add((key, Pointer(entry + 8)));
                }
            }
            if (entries.Count != count)
                throw new InvalidDataException("A GTA VI clip dictionary map has fewer entries than declared.");
            return entries;
        }

        // A key set has the atMap's header; Entry: {u64 key; Entry* next}.
        public List<ulong> KeySet(long offset)
        {
            int buckets = U16(offset + 8), count = U16(offset + 0x10);
            var keys = new List<ulong>(count);
            long table = buckets == 0 ? 0 : Pointer(offset);
            var visited = new HashSet<long>();
            for (int i = 0; table != 0 && i < buckets; i++)
            {
                for (long entry = Pointer(table + i * 8); entry != 0; entry = Pointer(entry + 8))
                {
                    if (!visited.Add(entry) || visited.Count > count)
                        throw new InvalidDataException("A GTA VI clip dictionary key set exceeds its declared entry count or repeats a link.");
                    keys.Add(BinaryPrimitives.ReadUInt64LittleEndian(Slice(entry, 8)));
                }
            }
            return keys;
        }
    }
}
