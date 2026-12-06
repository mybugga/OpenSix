using OpenSix.Core.Archives.Rpf9;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// Names for the hashes GTA VI's animation helper resources store: bone ids (joaat of the bone's name, or GTA V's 16-bit
/// tag in legacy data), other joaat hashes (track types, names of filters, sets and motions) and the archive path hashes
/// one resource refers to another by. Any part may be missing; a hash without a name is written as <c>0x…</c>.
/// </summary>
public sealed class Gta6AnimationNames(Gta6BoneNames? bones = null, Gta6PsoNames? hashes = null, Rpf9Names? paths = null)
{
    public string? Bone(uint id) => bones?.Find(id);

    public string? Hash(uint hash) => Gta6AnimationTrack.TypeNameOf(hash) ?? hashes?.HashValue(hash) ?? bones?.Find(hash);

    /// <summary>The archive path of a 64-bit path hash, or a known file or folder name with that hash.</summary>
    public string? Path(ulong hash) => paths?.Find(hash) ?? hashes?.HashValue64(hash);
}
