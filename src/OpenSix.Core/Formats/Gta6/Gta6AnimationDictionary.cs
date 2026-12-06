using System.Buffers.Binary;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// A GTA VI animation dictionary: the one inside every clip dictionary (<c>&lt;dictionary&gt;-0</c>), or on its own an RPF9
/// resource of type 78 (<c>zad</c>). The cutscene archives (<c>anim/cinematic/anim/&lt;cutscene&gt;.rpf</c>) hold one per
/// section of a take, <c>cin@…_t00-1.zad</c>, <c>-2</c>…, beside the take's clip dictionary <c>cin@…_t00.zcd</c>, whose
/// clips play their animations. A section holds the animations of one kind of actor: the camera
/// (<c>cinematic_q8@player@0@60_0</c>), men (<c>@biped@</c>), women (<c>@female@</c>), faces (<c>face_q8@…</c>) or one prop
/// or vehicle, several actors' time ranges packed in each animation.
/// </summary>
public sealed class Gta6AnimationDictionary
{
    public const uint ResourceKind = 78;

    readonly Dictionary<long, Gta6Animation> offsets = [];

    public string Name { get; }
    /// <summary>The joaat of <see cref="Name"/>, by which a clip dictionary names its sections.</summary>
    public uint Hash { get; }
    public IReadOnlyList<Gta6Animation> Animations { get; }

    // AnimDictionary (0x70), the root of a .zad: +00 u64 0, +08 page map, +10 u32 ref count, +38 atString name, +44 u32 1,
    // +48 atMap<u64 key, Animation*>, +68 u32 joaat(name).
    internal Gta6AnimationDictionary(Gta6ClipDictionary.Reader reader, long offset)
    {
        Name = reader.AtString(offset + 0x38);
        Hash = reader.U32(offset + 0x68);
        foreach (var (key, value) in reader.Map(offset + 0x48))
            if (value != 0 && !offsets.ContainsKey(value))
                offsets.Add(value, new Gta6Animation(reader, value, key));
        Animations = offsets.Values.ToArray();
    }

    /// <summary>The animations by the offset clips point at them with.</summary>
    internal IReadOnlyDictionary<long, Gta6Animation> Offsets => offsets;

    /// <param name="data">The resource's inflated data.</param>
    /// <param name="resourceFlags">The resource record's page flags; the low word's size is the system section's.</param>
    public static Gta6AnimationDictionary Load(byte[] data, ulong resourceFlags)
    {
        var reader = new Gta6ClipDictionary.Reader(data, (long)(resourceFlags & 0xFFFFFFF0));
        if (BinaryPrimitives.ReadUInt64LittleEndian(reader.Slice(0, 0x70)) != 0)
            throw new InvalidDataException("This is not a GTA VI animation dictionary.");
        return new Gta6AnimationDictionary(reader, 0);
    }

    /// <summary>
    /// The name of a take's section file (without <c>.zad</c>): <c>cin@air_final_ext_p0_t00</c> and 1 give
    /// <c>cin@air_final_ext_p0_t00-1</c>.
    /// </summary>
    public static string SectionName(string clipDictionaryName, int index) => $"{clipDictionaryName}-{index}";
}

/// <summary>
/// An animation dictionary a clip dictionary plays from: its own (index 0), or a cutscene take's section, named
/// <c>&lt;take&gt;-&lt;index&gt;</c>.
/// </summary>
/// <param name="Hash">The joaat of the section's name.</param>
/// <param name="Name">The section's name, when its hash is that of <c>&lt;dictionary name&gt;-&lt;index&gt;</c>.</param>
/// <param name="Dictionary">The animation dictionary, when it is inside the clip dictionary or has been attached.</param>
public sealed record Gta6AnimationSection(int Index, uint Hash, string? Name, Gta6AnimationDictionary? Dictionary);
