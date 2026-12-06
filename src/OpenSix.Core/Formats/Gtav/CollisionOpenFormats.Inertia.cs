using System.Numerics;

namespace OpenSix.Core.Formats.Gtav;

public static partial class CollisionOpenFormats
{
    // OpenFormats has no field for a bound's volume (+0x6C) or its local inertia factor (+0x60). The type import workers
    // call phBound.CalculateVolumeAndLocalInertiaFactor (VMT slot +88) after reading a bound. These follow OpenIV's x87
    // code: values stored as Single in the native code are rounded to float here, and the extended intermediates are
    // computed in double. Literal constants match the native extended constants, which hold these decimal values.
    const double NativePi = 3.1415927, NativeFourThirds = 1.3333334, NativeTwoFifths = 0.40000001;

    /// <summary>
    /// Sets the volume and local inertia factor of a primitive bound. Geometry keeps the unit values, because
    /// phBoundGeometry's polyhedral integration (0x10EA9B4) is not reproduced; BVH (0x10EEA74) and Plane (0x11162B4)
    /// store ones natively.
    /// </summary>
    static void SetVolumeAndInertia(byte[] data, CollisionBoundType type)
    {
        float radius = Float(data.AsSpan(0x14)), margin = Float(data.AsSpan(0x2C));
        var size = Vector3.Abs(Vector(data.AsSpan(0x20)) - Vector(data.AsSpan(0x30)));
        float volume;
        Vector3 inertia;
        switch (type)
        {
            case CollisionBoundType.Sphere:
                // phBoundSphere.CalculateVolumeAndLocalInertiaFactor (0x1115D28)
                volume = (float)((double)radius * radius * radius * NativePi * NativeFourThirds);
                inertia = new Vector3((float)(NativeTwoFifths * radius * radius));
                break;
            case CollisionBoundType.Box:
                // phBoundBox.CalculateVolumeAndLocalInertiaFactor (0x1115DC8)
                volume = (float)((double)size.X * size.Y * size.Z);
                inertia = new Vector3(BoxFactor(size.Y, size.Z, 1.0 / 12), BoxFactor(size.X, size.Z, 1.0 / 12),
                    BoxFactor(size.X, size.Y, 1.0 / 12));
                break;
            case CollisionBoundType.Capsule:
            {
                // phBoundCapsule.CalculateVolumeAndLocalInertiaFactor (0x1115F48). The capsule radius is the margin and
                // GetCapsuleHeight (0x1116134) is twice the sphere radius less the margin.
                double r = margin;
                float height = (float)((radius - r) * 2);
                double cap = r * 4 / 3;
                volume = (float)((cap + height) * r * r * Math.PI);
                float inverse = (float)(1 / (cap + height));
                float squared = (float)(r * r);
                float side = (float)((r * 1.6 + height * 2.25) * squared);
                float across = (float)(((double)height * height * (height * 0.25 + r) + side) * inverse / 3);
                float along = (float)((r * 1.0666667 + height) * squared * inverse * 0.5);
                inertia = new Vector3(across, along, across);
                break;
            }
            case CollisionBoundType.Cylinder:
            {
                // phBoundCylinder.CalculateVolumeAndLocalInertiaFactor (0x1115B5C) with its box-inertia switch
                // (byte 0x1EF2C54) set, as it is in the image. GetCylinderRadius and GetCylinderHeight (0x1115AEC,
                // 0x1115A68) take the repeated extent as the diameter and the other one as the height.
                float cylinderRadius = (size.X == size.Y || size.X == size.Z ? size.X : size.Y) / 2;
                float height = size.X != size.Y && size.X != size.Z ? size.X
                    : size.Y != size.X && size.Y != size.Z ? size.Y : size.Z;
                volume = (float)(cylinderRadius * Math.PI * cylinderRadius * height);
                double factor = 1f / 12f;
                inertia = new Vector3(BoxFactor(size.Y, size.Z, factor), BoxFactor(size.X, size.Z, factor),
                    BoxFactor(size.X, size.Y, factor));
                break;
            }
            default:
                return;
        }
        Put(data, 0x60, inertia);
        Put(data, 0x6C, volume);

        static float BoxFactor(float a, float b, double factor) => (float)(((double)a * a + (double)b * b) * factor);
    }

    /// <summary>
    /// phBoundComposite.CalculateVolumeAndLocalInertiaFactor (0x11151A0): the volume is the sum of the child volumes
    /// (CalculateVolume, 0x1115120), and the inertia factor combines the children's factors with their transformed
    /// centres of gravity relative to the composite's (CalculateLocalInertiaFactor, 0x1114A54).
    /// </summary>
    static void SetCompositeVolumeAndInertia(byte[] data, byte[]?[] children, byte[] matrices)
    {
        float volume = 0;
        foreach (var child in children)
            if (child != null)
                volume += Float(child.AsSpan(0x6C));
        Put(data, 0x6C, volume);

        var center = Vector(data.AsSpan(0x50));
        float scale = (float)(1.0 / volume), total = 0;
        float x = 0, y = 0, z = 0;
        for (int i = 0; i < children.Length; i++)
        {
            if (children[i] is not { } child)
                continue;
            var m = new float[16];
            for (int k = 0; k < 16; k++)
                m[k] = Float(matrices.AsSpan(i * 64 + k * 4));
            float mass = Float(child.AsSpan(0x6C)) * scale;
            var factor = Vector(child.AsSpan(0x60)) * mass;
            var cg = Vector(child.AsSpan(0x50));
            float px = (float)((double)cg.X * m[0] + (double)cg.Y * m[4] + (double)cg.Z * m[8] + m[12] - center.X);
            float py = (float)((double)cg.X * m[1] + (double)cg.Y * m[5] + (double)cg.Z * m[9] + m[13] - center.Y);
            float pz = (float)((double)cg.X * m[2] + (double)cg.Y * m[6] + (double)cg.Z * m[10] + m[14] - center.Z);
            float sx = px * px, sy = py * py, sz = pz * pz;
            x = (float)(((double)sy + sz) * mass + x + factor.X);
            y = (float)(((double)sx + sz) * mass + y + factor.Y);
            z = (float)(((double)sx + sy) * mass + z + factor.Z);
            total += mass;
        }
        // A composite without volume has no defined factor; OpenIV's x87 code would divide by zero here.
        Put(data, 0x60, total > 0 && float.IsFinite(scale) ? new Vector3(x / total, y / total, z / total) : Vector3.Zero);
    }
}
