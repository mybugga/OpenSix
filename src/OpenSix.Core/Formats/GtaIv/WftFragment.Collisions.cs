using System.Numerics;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Formats.GtaIv;

public sealed record WftCollisionPart(int SourceIndex, CollisionBound Bound, Matrix4x4 Transform);

public sealed record WftCollisionData(IReadOnlyList<WftCollisionPart> Intact, IReadOnlyList<WftCollisionPart> Damaged, int Unreadable)
{
    public CollisionBound? Root { get; init; }
    public string? RootError { get; init; }
}

public static partial class WftFragment
{
    sealed partial class Reader
    {
        public WftCollisionData ReadCollisions(Skeleton? skeleton)
        {
            var root = Resolve(0x50000000, 0x20C);
            CollisionBound? rootBound = null;
            string? rootError = null;
            // The fragment's phBound pointer precedes the physics transform arrays.
            uint rootAddress = Word(root, 0xEC);
            if (rootAddress != 0)
            {
                try
                {
                    rootBound = CollisionBound.ReadGtaIvBound(system, graphics, rootAddress);
                }
                catch (Exception error) when (error is InvalidDataException or NotSupportedException)
                {
                    rootError = error.Message;
                }
            }
            int count = root[0x1F3];
            var children = count == 0 ? ReadOnlySpan<byte>.Empty : Resolve(Word(root, 0xD4), count * 4);
            var intact = new List<WftCollisionPart>();
            var damaged = new List<WftCollisionPart>();
            int unreadable = 0;
            for (int i = 0; i < count; i++)
            {
                uint pointer = Word(children, i * 4);
                if (pointer == 0)
                    continue;
                var child = Resolve(pointer, 0x98);
                int boneIndex = Half(child, 0x0E);
                var bone = skeleton is { } rig && boneIndex < rig.Bones.Count ? rig.Bones[boneIndex].Global : Matrix4x4.Identity;
                var normal = ReadPart(Word(child, 0x90), i, bone);
                uint alternate = Word(child, 0x94);
                var broken = alternate == 0 ? normal : ReadPart(alternate, i, bone);
                if (normal != null)
                    intact.Add(normal);
                if (broken != null)
                    damaged.Add(broken);
            }
            return new(intact, damaged, unreadable) { Root = rootBound, RootError = rootError };

            WftCollisionPart? ReadPart(uint drawable, int sourceIndex, Matrix4x4 bone)
            {
                if (drawable == 0)
                    return null;
                try
                {
                    var data = Resolve(drawable, 0xC4);
                    uint address = Word(data, 0xC0);
                    if (address == 0)
                        return null;
                    var x = Vector(data, 0x80);
                    var y = Vector(data, 0x90);
                    var z = Vector(data, 0xA0);
                    var p = Vector(data, 0xB0);
                    var local = new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, p.X, p.Y, p.Z, 1);
                    var transform = local * bone;
                    if (!float.IsFinite(transform.GetDeterminant()) || !float.IsFinite(transform.Translation.LengthSquared()))
                        throw new InvalidDataException("A WFT collision child transform is invalid.");
                    return new(sourceIndex, CollisionBound.ReadGtaIvBound(system, graphics, address), transform);
                }
                catch (Exception error) when (error is InvalidDataException or NotSupportedException)
                {
                    unreadable++;
                    return null;
                }
            }
        }
    }
}
