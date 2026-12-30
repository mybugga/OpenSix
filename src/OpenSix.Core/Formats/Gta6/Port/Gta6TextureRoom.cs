namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// Tells when the ped texture databases have to be made anew for clothes to go in or out: each change beside the others
/// leaves the textures it takes out where they are, which fills the index and the disk.
/// </summary>
internal static class Gta6TextureRoom
{
    /// <summary>The most bytes no installed pack uses that the databases may hold together.</summary>
    public const long MostUnused = 256L << 20;

    /// <summary>
    /// Why everything has to be added anew instead; null when the change can go beside what is there, or when adding it anew
    /// would not help or would lose textures OpenSix can't add again.
    /// </summary>
    /// <param name="staying">The textures of the packs the change leaves alone.</param>
    /// <param name="arriving">The textures it adds.</param>
    /// <param name="left">The textures it takes out, and those taken out before.</param>
    public static string? WhyRebuild(string modsFolder, IReadOnlySet<ulong> staying, IReadOnlySet<ulong> arriving, IReadOnlySet<ulong> left, long mostUnused = MostUnused)
    {
        long unused = 0;
        string? full = null;
        foreach (int shard in Gta6TextureBackups.All)
        {
            string relative = Gta6TextureBackups.Database(shard), copy = Path.Combine(modsFolder, relative);
            string original = Path.Combine(modsFolder, Gta6ModsPaths.TextureBackup(relative, Gta6AddonParts.BeforeAddonsSuffix));
            bool Here(ulong hash) => hash % Gta6AddonParts.PedTextureShards == (ulong)shard;
            if (!Gta6LooseFile.Exists(copy) || !Gta6LooseFile.Exists(original))
            {
                if (staying.Any(Here))
                    full = $"{Path.GetFileName(relative)} has none of the textures of the clothes installed";
                continue;
            }
            var games = Gta6TexturePack.Open(original).Hashes.ToHashSet();
            var now = Gta6TexturePack.Open(copy);
            var added = now.Hashes.Where(hash => !games.Contains(hash)).ToHashSet();
            // Of no pack: put there with add-textures, which only whoever did it can do again.
            if (added.Any(hash => !staying.Contains(hash) && !arriving.Contains(hash) && !left.Contains(hash)))
                return null;
            if (arriving.Count(hash => Here(hash) && !added.Contains(hash)) > Gta6TexturePack.RoomLeft(copy))
            {
                if (staying.Union(arriving).Count(Here) > Gta6TexturePack.RoomLeft(original))
                    return null;
                full = $"{Path.GetFileName(relative)} has no room left beside the textures of clothes taken out before";
            }
            // What was added, but for the room the block table took.
            long grown = Gta6LooseFile.LengthOf(copy) - Gta6AddonParts.DataStart(copy) - (Gta6LooseFile.LengthOf(original) - Gta6AddonParts.DataStart(original));
            unused += grown - added.Where(staying.Contains).Sum(hash => now.StoredRange(hash).Length);
        }
        return full ?? (unused > mostUnused ? $"{unused >> 20:N0} MB of the ped textures belong to clothes taken out" : null);
    }
}
