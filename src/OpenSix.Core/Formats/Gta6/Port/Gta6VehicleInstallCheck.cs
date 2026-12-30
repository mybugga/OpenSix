using System.Buffers.Binary;
using System.IO.Compression;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>What the mods folder's installed vehicles are checked for, read back from its packs.rpf.</summary>
public static class Gta6VehicleInstallCheck
{
    /// <summary>
    /// The installed vehicles with a metadata item (a livery, slot, part, variation...) under a name that a file of the game's
    /// or another vehicle's also has for one of that type. The game keeps the items of all loaded files in one list a type and
    /// takes out the first of a name when a file unloads: with two of one name it may use the wrong one, or one already freed.
    /// </summary>
    public static IReadOnlyList<string> SharedNames(string modsFolder, Rpf9Keys keys)
    {
        var problems = new List<string>();
        var state = Gta6VehicleInstaller.Load(modsFolder);
        string packs = Path.Combine(modsFolder, "packs.rpf");
        if (!state.NativeMetadata || state.Vehicles.Count == 0 || !Rpf9Overlay.Exists(packs))
            return problems;
        var starts = Gta6ModsRewind.NestedStarts(packs, keys);
        var files = new List<(string Owner, Gta6Pso File)>();
        foreach (var vehicle in state.Vehicles)
        {
            var own = Installed(modsFolder, packs, starts, vehicle.Name);
            if (!own.ContainsKey(GtaHash.Joaat(Gta6VehicleInfo.EntryName(vehicle.Name))))
                problems.Add($"{vehicle.Name}: its vehicleinfo isn't installed.");
            files.AddRange(own.Values.Select(f => (vehicle.Name, Gta6Pso.LoadResource(f.Data, f.Flags))));
        }
        using var archive = Rpf9Archive.Open(packs, keys, Rpf9Names.Shared());
        using var metadata = archive.OpenNested(archive.Entries.First(e => e.IsArchive && e.NameHash == Rpf9Names.Hash(Gta6VehicleMetadata.NestedPath)));
        var stock = metadata.Entries.Where(e => e.IsResource).Select(e => Gta6Pso.LoadResource(metadata.Extract(e), e.ResourceFlags!.Value));
        problems.AddRange(SharedNames(files, stock).Select(p => $"{p} Install the vehicle again with this version."));
        return problems;
    }

    /// <summary>What <paramref name="files"/> (vehicles' own, by vehicle) share with each other and with the game's: a line a vehicle, other owner and type.</summary>
    internal static IReadOnlyList<string> SharedNames(IReadOnlyList<(string Owner, Gta6Pso File)> files, IEnumerable<Gta6Pso> stock)
    {
        var owners = new Dictionary<(uint Type, ulong Name), string>();
        var shared = new SortedDictionary<(string Owner, string Other, uint Type), SortedSet<ulong>>();
        void Add(string owner, string other, (uint Type, ulong Name) item)
        {
            if (!shared.TryGetValue((owner, other, item.Type), out var names))
                shared[(owner, other, item.Type)] = names = [];
            names.Add(item.Name);
        }
        foreach (var (owner, file) in files)
            foreach (var (type, name, _) in Gta6VehicleInfo.ItemNames(file))
                if (!owners.TryAdd((type, name), owner))
                    Add(owner, owners[(type, name)], (type, name));
        foreach (var file in stock)
            foreach (var (type, name, _) in Gta6VehicleInfo.ItemNames(file))
                if (owners.TryGetValue((type, name), out string? owner))
                    Add(owner, "the game", (type, name));
        return [.. shared.Select(s => $"{s.Key.Owner} and {(s.Key.Other == s.Key.Owner ? "itself" : s.Key.Other)} share {s.Value.Count} name{(s.Value.Count == 1 ? "" : "s")} of type {s.Key.Type:X8} " +
            $"({string.Join(", ", s.Value.Take(4).Select(n => $"{n:X8}"))}{(s.Value.Count > 4 ? "..." : "")}): the game may use the wrong one, or crash when one of them unloads.")];
    }

    // A vehicle's own metadata files as they stand in the archive, by the joaat of their entry names.
    static Dictionary<uint, (byte[] Data, ulong Flags)> Installed(string modsFolder, string packs, IReadOnlyDictionary<ulong, long> starts, string name)
    {
        var files = new Dictionary<uint, (byte[] Data, ulong Flags)>();
        foreach (string line in Rpf9Manifest.Find(modsFolder, Gta6VehicleInstaller.MetadataGroup(name))?.Lines.Where(l => l.StartsWith("add ", StringComparison.Ordinal)) ?? [])
        {
            var fields = line.Split(' ');
            byte[]? Column(ulong id) => fields.FirstOrDefault(f => f.StartsWith($"{id:X16}=", StringComparison.Ordinal)) is { } field ? Convert.FromHexString(field[17..]) : null;
            if (Rpf9PayloadRange.Of(line) is { } range && starts.TryGetValue(range.ArchiveId, out long start)
                && Column(Rpf9Addition.JoaatColumn) is { } joaat && Column(Rpf9Addition.ResourceColumn) is { } flags)
                files[BinaryPrimitives.ReadUInt32LittleEndian(joaat)] = (Inflated(packs, start + range.Offset, range.Length, Convert.FromHexString(fields[3])), BinaryPrimitives.ReadUInt64LittleEndian(flags));
        }
        return files;
    }

    // An added entry's data: its chunks, inflated one after another.
    static byte[] Inflated(string packs, long start, long length, byte[] chunks)
    {
        var stored = new byte[length];
        using (var file = Rpf9Overlay.OpenRead(packs))
        {
            file.Position = start;
            file.ReadExactly(stored);
        }
        using var data = new MemoryStream();
        // The entry's 16-byte prefix comes before its first chunk.
        int at = 16;
        for (int i = 0; i + 8 <= chunks.Length; i += 8)
        {
            int size = (BinaryPrimitives.ReadUInt16LittleEndian(chunks.AsSpan(i + 4)) | chunks[i + 6] << 16) * 16;
            using var inflate = new ZLibStream(new MemoryStream(stored, at, size, writable: false), CompressionMode.Decompress);
            inflate.CopyTo(data);
            at += size;
        }
        return data.ToArray();
    }
}
