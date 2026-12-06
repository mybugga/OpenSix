namespace OpenSix.Core.Archives.Legacy;

/// <summary>Reads an entry path through IMG3 and RPF2–4 containers, including nested archives.</summary>
public static class LegacyPath
{
    public static byte[] Extract(string fullPath, Func<string, LegacyArchive> open) => Extract(fullPath, open, out _);

    public static byte[] Extract(string fullPath, Func<string, LegacyArchive> open, out LegacyArchiveFormat containingFormat)
    {
        using var batch = new LegacyReadBatch(open);
        return batch.Extract(fullPath, out containingFormat);
    }

    /// <summary>Reads a folder while its containing legacy archives are open.</summary>
    public static T ReadFolder<T>(string fullPath, Func<string, LegacyArchive> open,
        Func<LegacyArchive, string, T> read)
    {
        using var batch = new LegacyReadBatch(open);
        return batch.ReadFolder(fullPath, read);
    }
}
