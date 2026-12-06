using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.Gtav;

public sealed record XenonFragmentChildCollision(DrawablePart Part, bool Damaged, CollisionBound Bound, Matrix4x4 Transform);
public sealed record XenonFragmentPhysicsLod(int Number, IReadOnlyList<DrawablePart> Parts, IReadOnlyList<DrawablePart> DamagedParts,
    IReadOnlyList<XenonFragmentChildCollision> Collisions);

/// <summary>The main drawable and child geometry and collision variants in a GTA V Xbox 360 fragment.</summary>
public sealed class XenonFragmentFile
{
    public const uint ResourceVersion = 160;
    const uint Root = 0x50000000;

    public Drawable Drawable { get; }
    public DrawablePart? ClothPart { get; }
    public CollisionBound? RootCollision { get; }
    public IReadOnlyList<XenonFragmentPhysicsLod> PhysicsLods { get; }
    public XenonFragmentPhysicsLod? DefaultPhysicsLod { get; }
    public IReadOnlyList<XenonFragmentChildCollision> ChildCollisions => DefaultPhysicsLod?.Collisions ?? [];
    public IReadOnlyList<string> Issues { get; }

    XenonFragmentFile(Drawable drawable, DrawablePart? clothPart, CollisionBound? rootCollision, List<XenonFragmentPhysicsLod> physicsLods,
        XenonFragmentPhysicsLod? defaultPhysicsLod, List<string> issues) =>
        (Drawable, ClothPart, RootCollision, PhysicsLods, DefaultPhysicsLod, Issues) =
        (drawable, clothPart, rootCollision, physicsLods, defaultPhysicsLod, issues);

    public static XenonFragmentFile Load(byte[] file, string fileName)
    {
        if (Path.GetExtension(fileName).ToLowerInvariant() is not (".xft" or ".yft"))
            throw new InvalidDataException("Unrecognized Xbox 360 fragment extension.");
        if (file.Length < 16 || BinaryPrimitives.ReadUInt32BigEndian(file) != Rsc7Resource.Magic ||
            BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(4)) != ResourceVersion)
            throw new InvalidDataException("An Xbox 360 fragment requires a big-endian RSC7 version 160 resource.");

        var resource = Rsc7Resource.LoadXbox360(file);
        // Serialized fragType::m_pDrawable points to the same rmcDrawable base used by XDR.
        var fragment = resource.Resolve(Root, 0x9C);
        uint main = Word(fragment[0x20..]);
        if (main is 0 or uint.MaxValue)
            throw new InvalidDataException("The Xbox 360 fragment has no main drawable.");
        var issues = new List<string>();
        var reader = new XenonDrawableFile.Reader(resource, issues);
        var drawable = reader.ReadDrawable(main, Path.GetFileNameWithoutExtension(fileName), allowEmpty: true)!;
        uint sharedShader = Word(resource.Resolve((ulong)main + 8, 4));
        var cloth = ReadCloth(reader, Word(fragment[0x98..]), sharedShader, issues);
        var physicsLods = ReadPhysicsLods(resource, drawable, sharedShader, Word(fragment[0x94..]), issues);
        uint defaultSlot = Word(fragment[8..]);
        var defaultLevel = physicsLods.Find(level => (uint)(level.Number - 1) == defaultSlot) ?? physicsLods.FirstOrDefault();
        if (defaultLevel != null)
        {
            drawable.Parts.AddRange(defaultLevel.Parts);
            drawable.DamagedParts.AddRange(defaultLevel.DamagedParts);
        }
        if (cloth == null && drawable.Lods.All(lod => lod.Count == 0) && physicsLods.All(level =>
            level.Parts.Count == 0 && level.DamagedParts.Count == 0 && level.Collisions.Count == 0))
            throw new InvalidDataException(issues.FirstOrDefault() ?? "The Xbox 360 fragment has no displayable geometry.");
        return new(drawable, cloth, ReadRootCollision(resource, main, issues), physicsLods, defaultLevel, issues);
    }

    static DrawablePart? ReadCloth(XenonDrawableFile.Reader reader, uint address, uint sharedShader, List<string> issues)
    {
        if (address is 0 or uint.MaxValue)
            return null;
        try
        {
            // The Xbox fragment viewer draws the cloth model with the main fragment's shader group.
            const string name = "Cloth geometry";
            var cloth = reader.ReadDrawable(address, name, sharedShaderGroup: sharedShader);
            return cloth == null ? null : new DrawablePart(cloth, Matrix4x4.Identity, name) { SourceIndex = -2 };
        }
        catch (Exception error) when (error is InvalidDataException or OverflowException)
        {
            issues.Add($"Cloth geometry: {error.Message}");
            return null;
        }
    }

    static List<XenonFragmentPhysicsLod> ReadPhysicsLods(Rsc7Resource resource, Drawable root, uint sharedShader, uint group,
        List<string> issues)
    {
        var levels = new List<XenonFragmentPhysicsLod>(3);
        if (group is 0 or uint.MaxValue)
            return levels;
        ReadOnlySpan<byte> pointers;
        try
        {
            pointers = resource.Resolve((ulong)group + 8, 12);
        }
        catch (Exception error) when (error is InvalidDataException or OverflowException)
        {
            issues.Add($"Physics LOD group: {error.Message}");
            return levels;
        }

        var bounds = new CollisionBound.ConsoleBoundsReader(resource, issues);
        // The serialized selection indexes the three slots even when some pointers are absent.
        for (int slot = 0; slot < 3; slot++)
        {
            uint lodAddress = Word(pointers[(slot * 4)..]);
            if (lodAddress is 0 or uint.MaxValue)
                continue;
            var levelIssues = new List<string>();
            try
            {
                var reader = new XenonDrawableFile.Reader(resource, levelIssues);
                levels.Add(ReadPhysicsLod(resource, reader, bounds, root, sharedShader, lodAddress, slot + 1, levelIssues));
            }
            catch (Exception error) when (error is InvalidDataException or OverflowException)
            {
                levelIssues.Add(error.Message);
            }
            issues.AddRange(levelIssues.Select(issue => $"Physics LOD {slot + 1}: {issue}"));
        }
        return levels;
    }

    static XenonFragmentPhysicsLod ReadPhysicsLod(Rsc7Resource resource, XenonDrawableFile.Reader reader,
        CollisionBound.ConsoleBoundsReader bounds, Drawable root, uint sharedShader, uint lodAddress, int number, List<string> issues)
    {
        var parts = new List<DrawablePart>();
        var damagedParts = new List<DrawablePart>();
        var collisions = new List<XenonFragmentChildCollision>();
        var lod = resource.Resolve(lodAddress, 0xE2);
        int count = lod[0xE1];
        var children = count == 0 ? [] : resource.Resolve(Word(lod[0xB8..]), count * 4);
        for (int index = 0; index < children.Length / 4; index++)
        {
            uint childAddress = Word(children[(index * 4)..]);
            if (childAddress is 0 or uint.MaxValue)
                continue;
            string label = $"Child {index + 1}";
            try
            {
                var child = resource.Resolve(childAddress, 0x98);
                ushort tag = BinaryPrimitives.ReadUInt16BigEndian(child[0x0E..]);
                var bones = root.Skeleton?.Bones;
                int? parentBone = bones?.FindIndex(bone => bone.Tag == tag);
                var bone = bones != null && parentBone is >= 0 ? bones[parentBone.Value] : null;
                string name = string.IsNullOrWhiteSpace(bone?.Name) ? label : bone.Name;
                ReadVariant(Word(child[0x90..]), damaged: false);
                ReadVariant(Word(child[0x94..]), damaged: true);

                void ReadVariant(uint address, bool damaged)
                {
                    if (address is 0 or uint.MaxValue)
                        return;
                    string description = damaged ? $"{label} (damaged)" : label;
                    try
                    {
                        // FixChildPositions rewrites only intact children. Damaged models keep their own authored binding.
                        var drawable = reader.ReadDrawable(address, damaged ? $"{name} (damaged)" : name,
                            allowEmpty: true, sharedShaderGroup: sharedShader, fragmentParentBone: damaged ? null : parentBone)!;
                        var part = new DrawablePart(drawable, Matrix4x4.Identity, name)
                        {
                            SourceIndex = index,
                            BoneIndex = parentBone ?? -1,
                        };
                        if (drawable.Lods.Any(lod => lod.Count > 0))
                            (damaged ? damagedParts : parts).Add(part);
                        ReadChildCollision(resource, bounds, address, part, damaged, bone, description, collisions, issues);
                    }
                    catch (Exception error) when (error is InvalidDataException or OverflowException)
                    {
                        issues.Add($"{description}: {error.Message}");
                    }
                }
            }
            catch (Exception error) when (error is InvalidDataException or OverflowException)
            {
                issues.Add($"{label}: {error.Message}");
            }
        }
        return new(number, parts, damagedParts, collisions);
    }

    static void ReadChildCollision(Rsc7Resource resource, CollisionBound.ConsoleBoundsReader reader, uint address,
        DrawablePart part, bool damaged, Bone? bone, string description, List<XenonFragmentChildCollision> collisions,
        List<string> issues)
    {
        try
        {
            var boundData = resource.Resolve((ulong)address + 0x80, 0x44);
            uint pointer = Word(boundData[0x40..]);
            if (pointer is 0 or uint.MaxValue)
                return;
            if (bone == null)
                throw new InvalidDataException("No matching parent bone for the collision bound.");

            // GetCollisionRenderMatrix clears the stored padding and applies the main skeleton's bind pose to each variant.
            var x = Vector(boundData);
            var y = Vector(boundData[16..]);
            var z = Vector(boundData[32..]);
            var offset = Vector(boundData[48..]);
            var local = new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, offset.X, offset.Y, offset.Z, 1);
            var transform = local * bone.Global;
            if (!float.IsFinite(transform.M11) || !float.IsFinite(transform.M12) || !float.IsFinite(transform.M13) ||
                !float.IsFinite(transform.M21) || !float.IsFinite(transform.M22) || !float.IsFinite(transform.M23) ||
                !float.IsFinite(transform.M31) || !float.IsFinite(transform.M32) || !float.IsFinite(transform.M33) ||
                !float.IsFinite(transform.M41) || !float.IsFinite(transform.M42) || !float.IsFinite(transform.M43))
                throw new InvalidDataException("The bound transform is out of range.");

            collisions.Add(new(part, damaged, reader.Read(pointer), transform));
        }
        catch (Exception error) when (error is InvalidDataException or OverflowException)
        {
            issues.Add($"{description} collision: {error.Message}");
        }

        static Vector3 Vector(ReadOnlySpan<byte> row) => new(BinaryPrimitives.ReadSingleBigEndian(row),
            BinaryPrimitives.ReadSingleBigEndian(row[4..]), BinaryPrimitives.ReadSingleBigEndian(row[8..]));
    }

    static CollisionBound? ReadRootCollision(Rsc7Resource resource, uint drawable, List<string> issues)
    {
        try
        {
            // The fragment drawable's phBound_x32 pointer sits after its bound transform.
            uint pointer = Word(resource.Resolve((ulong)drawable + 0xC0, 4));
            return pointer is 0 or uint.MaxValue ? null : new CollisionBound.ConsoleBoundsReader(resource, issues).Read(pointer);
        }
        catch (Exception error) when (error is InvalidDataException or OverflowException)
        {
            issues.Add($"Root collision: {error.Message}");
            return null;
        }
    }

    static uint Word(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt32BigEndian(bytes);
}
