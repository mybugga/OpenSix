using System.Numerics;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.Gtav;

public sealed record OrbisFragmentCollision(int SourceIndex, CollisionBound Bound, Matrix4x4 Transform);

public sealed partial class OrbisFragmentFile
{
    static void AddCollision(Rsc7Resource resource, List<OrbisFragmentCollision> collisions, ulong drawablePointer,
        Matrix4x4 bone, int index, string label, List<string> issues)
    {
        if (drawablePointer == 0)
            return;
        try
        {
            var drawable = resource.ResolveToEnd(drawablePointer);
            if (drawable.Length < 0xF8)
                return;
            ulong address = OrbisDrawableReader.Pointer(drawable[0xF0..]);
            if (address == 0)
                return;
            var x = ReadCollisionRow(drawable[0xB0..]);
            var y = ReadCollisionRow(drawable[0xC0..]);
            var z = ReadCollisionRow(drawable[0xD0..]);
            var t = ReadCollisionRow(drawable[0xE0..]);
            // The fragment processor clears the four padding components before applying the intact bone frame.
            var local = new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, t.X, t.Y, t.Z, 1);
            var transform = local * bone;
            if (!float.IsFinite(transform.M11) || !float.IsFinite(transform.M12) || !float.IsFinite(transform.M13) ||
                !float.IsFinite(transform.M21) || !float.IsFinite(transform.M22) || !float.IsFinite(transform.M23) ||
                !float.IsFinite(transform.M31) || !float.IsFinite(transform.M32) || !float.IsFinite(transform.M33) ||
                !float.IsFinite(transform.M41) || !float.IsFinite(transform.M42) || !float.IsFinite(transform.M43))
                throw new InvalidDataException("The bound transform is out of range.");
            collisions.Add(new(index, CollisionBound.ReadOrbisBound(resource, address), transform));
        }
        catch (Exception error) when (error is InvalidDataException or NotSupportedException or OverflowException)
        {
            issues.Add($"{label} collision: {error.Message}");
        }
    }

    static Vector3 ReadCollisionRow(ReadOnlySpan<byte> row) => new(F32(row), F32(row[4..]), F32(row[8..]));
}
