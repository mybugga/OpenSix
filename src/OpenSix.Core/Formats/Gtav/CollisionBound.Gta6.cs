using System.Numerics;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.Core.Formats.Gtav;

public sealed partial class CollisionBound
{
    /// <summary>GTA VI's resource type for a collision bound (<c>.zbn</c>).</summary>
    public const uint Gta6ResourceKind = 6;

    /// <summary>
    /// Reads a GTA VI (Xbox Series) <c>.zbn</c> from its inflated resource data. The bound is RDR2's phBound: the same
    /// type numbers (composite 6, BVH 5, cylinder 9, ...), composite child tables, geometry header and 16-byte polygons,
    /// placed at the start of the system section with GTA VI's 0x50000000 / 0x60000000 pointers.
    /// </summary>
    public static CollisionBound LoadGta6(byte[] data, ulong resourceFlags) =>
        ReadGta6(new Gta6Resource(data, resourceFlags), 0x50000000);

    /// <summary>A bound embedded in another GTA VI resource, such as a drawable's, at <paramref name="address"/>.</summary>
    internal static CollisionBound ReadGta6(Gta6Resource resource, ulong address) =>
        new Reader(resource.ToSectionEnd, rdr2: true, gta6: true).ReadBound(address, 0);

    // The game's bound constructors set these numbers. The tapered capsule (2), tapered box (13) and tapered cylinder
    // (14), which only drawables' bounds use, are shown as their untapered shape; 11 is a heightfield.
    static CollisionBoundType ReadGta6Type(byte type) => type switch
    {
        2 => CollisionBoundType.Capsule,
        13 => CollisionBoundType.Box,
        14 => CollisionBoundType.Cylinder,
        _ => ReadRdr2Type(type),
    };

    /// <summary>
    /// The shape of a capsule, cylinder or disc, taken from its extents: GTA VI builds them along local Y with equal X and Z
    /// extents (the radius). A capsule's height is its segment length; a tapered one gets its wider radius.
    /// </summary>
    static CollisionAxialShape? Gta6AxialShape(byte type, Vector3 extents, float sphereRadius, float margin)
    {
        var half = extents * 0.5f;
        CollisionAxialShape shape = type switch
        {
            1 or 2 => new(Vector3.UnitY, 2 * MathF.Max(0, half.Y - half.X), half.X),
            9 or 14 => new(Vector3.UnitY, extents.Y, half.X),
            8 => new(Vector3.UnitX, 2 * margin, sphereRadius),
            _ => default,
        };
        return shape.Radius > 0 && float.IsFinite(shape.Height + shape.Radius) ? shape : null;
    }
}
