using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.Gtav;

static partial class OrbisDrawableReader
{
    static CollisionBound? ReadStandaloneCollision(Rsc7Resource resource, ulong address, string name, List<string> issues)
    {
        var drawable = resource.ResolveToEnd(address);
        if (drawable.Length < 0xD0)
            return null;
        // This is the gtaDrawable bound slot used by the native standalone viewer.
        ulong pointer = Pointer(drawable[0xC8..]);
        if (pointer == 0)
            return null;
        try
        {
            return CollisionBound.ReadOrbisBound(resource, pointer);
        }
        catch (Exception error) when (error is InvalidDataException or NotSupportedException or OverflowException)
        {
            issues.Add($"{name} collision: {error.Message}");
            return null;
        }
    }
}
