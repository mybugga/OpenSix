using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.Gtav;

public sealed partial class CollisionBound
{
    // The Orbis and PC viewers both use the phBound_x64 resource wrapper.
    internal static CollisionBound ReadOrbisBound(Rsc7Resource resource, ulong address) =>
        new Reader(resource.ResolveToEnd, rdr2: false).ReadBound(address, 0);
}
