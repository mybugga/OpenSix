using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.Gtav;

/// <summary>Static root and physics LOD child models, including damaged variants, in a GTA V PlayStation 4 fragment.</summary>
public sealed partial class OrbisFragmentFile
{
    public const int ResourceVersion = 162;
    const ulong Root = 0x50000000;

    public Drawable Drawable { get; }
    public IReadOnlyList<OrbisFragmentPhysicsLod> PhysicsLods { get; }
    public IReadOnlyList<string> Issues { get; }

    OrbisFragmentFile(Drawable drawable, List<OrbisFragmentPhysicsLod> physicsLods, List<string> issues) =>
        (Drawable, PhysicsLods, Issues) = (drawable, physicsLods, issues);

    public static OrbisFragmentFile Load(byte[] file, string fileName)
    {
        if (file.Length < 16 || BinaryPrimitives.ReadUInt32LittleEndian(file) != Rsc7Resource.Magic ||
            BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(4)) != ResourceVersion)
            throw new InvalidDataException("A PlayStation 4 fragment requires a little-endian RSC7 version 162 resource.");

        var resource = Rsc7Resource.Load(file);
        var fragment = resource.Resolve(Root, 0xF8);
        ulong mainPointer = OrbisDrawableReader.Pointer(fragment[0x30..]);
        var issues = new List<string>();
        var drawable = OrbisDrawableReader.Read(resource, mainPointer, Path.GetFileNameWithoutExtension(fileName), issues);
        drawable.DamagedDrawable = ReadDamagedRoot(resource, fragment, drawable.Name, issues);
        var physicsLods = new List<OrbisFragmentPhysicsLod>();
        try
        {
            ReadPhysicsLods(resource, mainPointer, OrbisDrawableReader.Pointer(fragment[0xF0..]), physicsLods, issues);
        }
        catch (Exception error) when (error is InvalidDataException or OverflowException)
        {
            issues.Add(error.Message);
        }
        if (physicsLods.FirstOrDefault() is { } initial)
        {
            drawable.FragmentGroups = initial.Groups;
            drawable.Parts.AddRange(initial.Parts);
            drawable.DamagedParts.AddRange(initial.DamagedParts);
        }
        return new(drawable, physicsLods, issues);
    }

    static Drawable? ReadDamagedRoot(Rsc7Resource resource, ReadOnlySpan<byte> fragment, string name, List<string> issues)
    {
        ulong alternatives = OrbisDrawableReader.Pointer(fragment[0x38..]);
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(fragment[0x48..]);
        uint index = BinaryPrimitives.ReadUInt32LittleEndian(fragment[0x4C..]);
        if (alternatives == 0 || index >= count)
            return null;
        try
        {
            ulong pointer = OrbisDrawableReader.Pointer(resource.Resolve(alternatives + index * 8UL, 8));
            if (pointer != 0)
                return OrbisDrawableReader.Read(resource, pointer, $"{name} (damaged)", issues);
        }
        catch (Exception error) when (error is InvalidDataException or OverflowException)
        {
            issues.Add($"Damaged root: {error.Message}");
        }
        return null;
    }

    static void ReadPhysicsLods(Rsc7Resource resource, ulong mainPointer, ulong lodGroup, List<OrbisFragmentPhysicsLod> levels, List<string> issues)
    {
        if (lodGroup == 0)
            return;
        ulong skeleton = OrbisDrawableReader.Pointer(resource.Resolve(mainPointer + 0x18, 8));
        Dictionary<ushort, BonePlacement>? bones = null;
        // The native selector addresses three distinct physics LOD pointers by slot.
        var group = resource.Resolve(lodGroup + 0x10, 3 * 8);
        for (int slot = 0; slot < 3; slot++)
        {
            ulong lodPointer = OrbisDrawableReader.Pointer(group[(slot * 8)..]);
            if (lodPointer == 0)
                continue;
            var parts = new List<DrawablePart>();
            var damaged = new List<DrawablePart>();
            var collisions = new List<OrbisFragmentCollision>();
            var damagedCollisions = new List<OrbisFragmentCollision>();
            var levelIssues = new List<string>();
            try
            {
                var lod = resource.Resolve(lodPointer, 0x11E);
                int count = lod[0x11D];
                if (count != 0)
                {
                    var children = resource.Resolve(OrbisDrawableReader.Pointer(lod[0xD0..]), count * 8);
                    bones ??= ReadBonesByTag(resource, skeleton);
                    ReadParts(resource, children, bones, parts, damaged, collisions, damagedCollisions, levelIssues);
                }
                var groups = ReadGroups(resource, lod, levelIssues);
                levels.Add(new(slot + 1, parts, damaged, groups, collisions, damagedCollisions));
            }
            catch (Exception error) when (error is InvalidDataException or OverflowException)
            {
                levelIssues.Add(error.Message);
            }
            issues.AddRange(levelIssues.Select(issue => $"Physics LOD {slot + 1}: {issue}"));
        }
    }

    static IReadOnlyList<DrawableFragmentGroup> ReadGroups(Rsc7Resource resource, ReadOnlySpan<byte> lod, List<string> issues)
    {
        int count = lod[0x11A];
        if (count == 0)
            return [];
        ReadOnlySpan<byte> groupPointers;
        try
        {
            groupPointers = resource.Resolve(OrbisDrawableReader.Pointer(lod[0xC8..]), count * 8);
        }
        catch (InvalidDataException error)
        {
            issues.Add($"Groups: {error.Message}");
            return [];
        }

        ReadOnlySpan<byte> names = [];
        ulong nameTable = OrbisDrawableReader.Pointer(lod[0xC0..]);
        if (nameTable != 0)
        {
            try
            {
                names = resource.Resolve(nameTable, count * 8);
            }
            catch (InvalidDataException error)
            {
                issues.Add($"Group names: {error.Message}");
            }
        }

        var groups = new DrawableFragmentGroup[count];
        for (int i = 0; i < count; i++)
        {
            groups[i] = new("", -1);
            ulong pointer = OrbisDrawableReader.Pointer(groupPointers[(i * 8)..]);
            if (pointer == 0)
                continue;
            try
            {
                var group = resource.Resolve(pointer, 0xA8);
                int parent = group[0x4D];
                var name = GroupName(group.Slice(0x80, 40)).Trim();
                // The native loader updates inline names from the parallel streamed string array.
                groups[i] = new(name, parent < count ? parent : -1);
                ulong namePointer = names.IsEmpty ? 0 : OrbisDrawableReader.Pointer(names[(i * 8)..]);
                if (namePointer != 0)
                    groups[i] = groups[i] with { Name = GroupName(resource.ResolveToEnd(namePointer)) };
            }
            catch (InvalidDataException error)
            {
                issues.Add($"Group {i + 1}: {error.Message}");
            }
        }
        return groups;
    }

    static string GroupName(ReadOnlySpan<byte> bytes)
    {
        bytes = bytes[..Math.Min(40, bytes.Length)];
        int end = bytes.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end < 0 ? bytes : bytes[..end]);
    }

    static void ReadParts(Rsc7Resource resource, ReadOnlySpan<byte> children, Dictionary<ushort, BonePlacement> bones,
        List<DrawablePart> parts, List<DrawablePart> damagedParts, List<OrbisFragmentCollision> collisions,
        List<OrbisFragmentCollision> damagedCollisions, List<string> issues)
    {
        for (int i = 0; i < children.Length / 8; i++)
        {
            ulong childPointer = OrbisDrawableReader.Pointer(children[(i * 8)..]);
            if (childPointer == 0)
                continue;
            string name = $"Child {i + 1}";
            try
            {
                var child = resource.Resolve(childPointer, 0xB0);
                ulong normal = OrbisDrawableReader.Pointer(child[0xA0..]);
                ulong damaged = OrbisDrawableReader.Pointer(child[0xA8..]);
                if (normal == 0 && damaged == 0)
                    continue;
                ushort tag = BinaryPrimitives.ReadUInt16LittleEndian(child[0x12..]);
                bool knownBone = bones.TryGetValue(tag, out var bone);
                var collisionFrame = knownBone ? bone.Transform : Matrix4x4.Identity;
                AddCollision(resource, collisions, normal, collisionFrame, i, name, issues);
                string damagedName = $"{name} (damaged)";
                AddCollision(resource, damagedCollisions, damaged, collisionFrame, i, damagedName, issues);
                if (!knownBone)
                {
                    issues.Add($"{name}: fragment bone 0x{tag:X4} is unavailable.");
                    continue;
                }
                int group = child[0x10] == byte.MaxValue ? -1 : child[0x10];
                AddPart(resource, parts, normal, bone, group, i, name, issues);
                AddPart(resource, damagedParts, damaged, bone, group, i, damagedName, issues);
            }
            catch (Exception error) when (error is InvalidDataException or OverflowException)
            {
                issues.Add($"{name}: {error.Message}");
            }
        }
    }

    static void AddPart(Rsc7Resource resource, List<DrawablePart> parts, ulong pointer, BonePlacement bone, int group, int index,
        string label, List<string> issues)
    {
        if (pointer == 0)
            return;
        try
        {
            var part = OrbisDrawableReader.Read(resource, pointer, bone.Name, issues);
            parts.Add(new(part, bone.Transform, bone.Name) { GroupIndex = group, SourceIndex = index });
        }
        catch (Exception error) when (error is InvalidDataException or OverflowException)
        {
            issues.Add($"{label}: {error.Message}");
        }
    }

    internal readonly record struct BonePlacement(string Name, ushort Tag, Matrix4x4 Transform);

    static Dictionary<ushort, BonePlacement> ReadBonesByTag(Rsc7Resource resource, ulong pointer)
    {
        var placements = new Dictionary<ushort, BonePlacement>();
        foreach (var bone in ReadBonePlacements(resource, pointer))
            placements.TryAdd(bone.Tag, bone);
        return placements;
    }

    internal static BonePlacement[] ReadBonePlacements(Rsc7Resource resource, ulong pointer)
    {
        if (pointer == 0)
            return [];
        var skeleton = resource.Resolve(pointer, 0x60);
        int count = BinaryPrimitives.ReadUInt16LittleEndian(skeleton[0x5E..]);
        if (count == 0)
            return [];
        var bones = resource.Resolve(OrbisDrawableReader.Pointer(skeleton[0x20..]), count * 0x50);
        var parents = count == 1 ? [] : resource.Resolve(OrbisDrawableReader.Pointer(skeleton[0x38..]), count * 2);
        var placements = new BonePlacement[count];
        for (int i = 0; i < count; i++)
        {
            var bone = bones[(i * 0x50)..];
            int parent = i == 0 ? -1 : BinaryPrimitives.ReadInt16LittleEndian(parents[(i * 2)..]);
            if (parent < -1 || parent >= i)
                throw new InvalidDataException("The PlayStation 4 fragment has an invalid skeleton parent index.");
            var rotation = new Quaternion(F32(bone), F32(bone[4..]), F32(bone[8..]), F32(bone[12..]));
            var translation = new Vector3(F32(bone[0x10..]), F32(bone[0x14..]), F32(bone[0x18..]));
            float length = rotation.LengthSquared();
            if (!float.IsFinite(length) || length == 0 || !float.IsFinite(translation.X) ||
                !float.IsFinite(translation.Y) || !float.IsFinite(translation.Z))
                throw new InvalidDataException("The PlayStation 4 fragment has an invalid bone transform.");

            // GetBoneMatrix uses local rotation and translation, followed by the parent's matrix.
            var local = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(rotation)) * Matrix4x4.CreateTranslation(translation);
            var transform = parent < 0 ? local : local * placements[parent].Transform;
            ushort tag = BinaryPrimitives.ReadUInt16LittleEndian(bone[0x44..]);
            ulong namePointer = OrbisDrawableReader.Pointer(bone[0x38..]);
            string name = namePointer == 0 ? $"Bone 0x{tag:X4}" : resource.ReadString(namePointer);
            placements[i] = new(name, tag, transform);
        }
        return placements;
    }

    static float F32(ReadOnlySpan<byte> value) => BinaryPrimitives.ReadSingleLittleEndian(value);
}

public sealed record OrbisFragmentPhysicsLod(int Number, IReadOnlyList<DrawablePart> Parts, IReadOnlyList<DrawablePart> DamagedParts,
    IReadOnlyList<DrawableFragmentGroup> Groups, IReadOnlyList<OrbisFragmentCollision> Collisions,
    IReadOnlyList<OrbisFragmentCollision> DamagedCollisions);
