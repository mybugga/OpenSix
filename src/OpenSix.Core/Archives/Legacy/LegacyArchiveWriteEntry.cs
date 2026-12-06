namespace OpenSix.Core.Archives.Legacy;

/// <summary>A legacy archive row and a source for its exact stored bytes.</summary>
internal sealed record LegacyArchiveWriteEntry(string Path)
{
    public bool IsDirectory { get; init; }
    public bool IsResource { get; init; }
    public bool IsCompressed { get; init; }
    public bool IsEncrypted { get; init; }
    public long Size { get; init; }
    public long StoredSize { get; init; }
    public uint? Hash { get; init; }
    public uint ResourceVersion { get; init; }
    public uint ResourceFlags { get; init; }
    public byte[]? TableRow { get; init; }
    public Action<Stream>? WritePayload { get; init; }

    public void CopyStoredTo(Stream output)
    {
        if (WritePayload == null)
            throw new InvalidOperationException($"{Path} has no stored file content.");
        WritePayload(output);
    }

    public static LegacyArchiveWriteEntry FromArchive(LegacyArchiveEntry entry) => new(entry.Path)
    {
        IsDirectory = entry.IsDirectory,
        IsResource = entry.IsResource,
        IsCompressed = entry.IsCompressed,
        IsEncrypted = entry.IsEncrypted,
        Size = entry.Size,
        StoredSize = entry.StoredSize,
        Hash = entry.Hash,
        ResourceVersion = entry.ResourceVersion,
        ResourceFlags = entry.ResourceFlags,
        TableRow = entry.TableRow,
        WritePayload = entry.IsDirectory ? null : output => entry.Owner.CopyStoredTo(entry, output),
    };
}
