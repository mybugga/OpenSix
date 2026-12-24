using OpenSix.Core.Archives.Rpf9;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// An archive of the game and those of its nested archives asked for so far, each opened once and kept open. Opening one
/// reads the start of each of its entries, which a rebuild did again for every entry it added. Data may be appended to the
/// file meanwhile; nothing that was there may change. Entries have no paths: they are found by hash.
/// </summary>
internal sealed class Gta6NestedArchives(string path, Rpf9Keys keys) : IDisposable
{
    /// <summary>A nested archive, where it starts in the file, and the hashes its entries have.</summary>
    public sealed record Nested(Rpf9Archive Archive, long Start, IReadOnlySet<ulong> Names);

    readonly Dictionary<string, Nested> opened = [];
    Rpf9Archive? outer;

    public string FilePath => path;

    /// <summary>The nested archive <paramref name="nestedPath"/>, which must be stored as it is.</summary>
    public Nested Open(string nestedPath)
    {
        if (opened.TryGetValue(nestedPath, out var known))
            return known;
        outer ??= Rpf9Archive.Open(path, keys);
        ulong hash = Rpf9Names.Hash(nestedPath);
        var entry = outer.Entries.FirstOrDefault(e => e.IsArchive && e.NameHash == hash)
            ?? throw new InvalidDataException($"{Path.GetFileName(path)} has no {nestedPath}.");
        if (entry.Compression != Rpf9Compression.None || entry.IsEncrypted)
            throw new NotSupportedException($"{nestedPath} is not stored as it is in {Path.GetFileName(path)}.");
        var archive = outer.OpenNested(entry);
        return opened[nestedPath] = new Nested(archive, entry.Offset, archive.Entries.Select(e => e.NameHash).OfType<ulong>().ToHashSet());
    }

    public void Dispose()
    {
        foreach (var nested in opened.Values)
            nested.Archive.Dispose();
        outer?.Dispose();
    }
}
