using OpenSix.Core.Archives.Rpf9;

namespace OpenSix.Core.Formats.Gta6.Port;

// Where the models of the weapons' parts are.
public static partial class Gta6WeaponModels
{
    /// <summary>The parts of the game's weapons by the 64-bit hashes of their models' names: the file with the most detailed level, by its name's hash, and the bone of another part that each hangs from (its joaat, 0 for none).</summary>
    internal static Dictionary<ulong, (ulong File, uint HangsFrom)> Parts(byte[] psin)
    {
        var pso = Gta6Pso.Load(psin);
        var parts = new Dictionary<ulong, (ulong, uint)>();
        foreach (var archetype in Gta6WeaponMetadata.Items(pso).Where(item => item.Type == ArchetypeType))
            if (FirstLevel(pso, archetype) is { } file)
                parts.TryAdd(U64(pso, archetype.Block, archetype.Offset + NameAt), (file, U32(pso, archetype.Block, archetype.Offset + AttachBoneAt)));
        return parts;
    }

    // The name of the file with an archetype's most detailed level.
    static ulong? FirstLevel(Gta6Pso pso, Gta6WeaponMetadata.Item archetype)
    {
        if (pso.Resolve(U64(pso, archetype.Block, archetype.Offset + LevelsAt)) is not { } levels)
            return null;
        var names = pso.Struct(pso.Blocks[levels.Block - 1].TypeHash)!.Members.First(member => member.Offset == LevelNamesAt);
        int pointerAt = names.Type is Gta6PsoType.AtArray32 or Gta6PsoType.AtArray32Owned ? 8 : 0;
        return pso.Resolve(U64(pso, levels.Block, levels.Offset + LevelNamesAt + pointerAt)) is { } first ? U64(pso, first.Block, first.Offset) : null;
    }

    /// <summary>The model in a file of <see cref="NestedPath"/>, by the hash of the file's name.</summary>
    internal static Gta6Drawable? Load(Rpf9Archive archive, ulong file) => archive.Entries.FirstOrDefault(entry => entry.IsResource && entry.NameHash == file) is { } entry
        ? Gta6DrawableFile.Load(archive.Extract(entry), entry.ResourceFlags!.Value, entry.Flags & 0xFF).Drawables.FirstOrDefault() : null;
}
