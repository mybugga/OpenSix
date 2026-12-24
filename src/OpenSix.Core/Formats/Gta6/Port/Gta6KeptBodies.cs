using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using OpenSix.Core.Archives.Rpf9;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// The installed vehicles' bodies as they are compressed in levels.rpf, taken out before a rebuild so that those which
/// haven't changed needn't be compressed again (half of an install with 20 vehicles). One is used only when it is what
/// compressing its pack's body anew would give: made by the same rule and runtime and for the same page flags (they say
/// where it is divided), its bytes still those that were written (<see cref="Write"/> notes both, <see cref="Mark"/>), and
/// unpacking to the pack's body byte for byte. In any other case, and when the
/// record can't be read, the body is compressed as ever.
/// </summary>
internal sealed class Gta6KeptBodies
{
    // To be raised whenever Gta6AddonParts.Chain divides or compresses differently.
    const int RuleVersion = 1;

    static string Rule => $"{RuleVersion}, .NET {Environment.Version}";

    sealed record Record(string Rule, Dictionary<string, string?> Bodies);

    // A body's page flags and the hash of its compressed form.
    static string Mark(ulong flags, byte[] chain) => $"{flags:X16} {Convert.ToHexString(SHA256.HashData(chain))}";

    // (With the mark each was recorded with, whose hash fits.)
    readonly ConcurrentDictionary<string, (string Mark, byte[] Chain, List<(long Inflated, long Stored)> Streams)> kept = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<string, string> written = new(StringComparer.OrdinalIgnoreCase);

    int reused;

    /// <summary>What was used again, for the log.</summary>
    public string Summary => $"{reused} of {written.Count} vehicle bodies unchanged: not compressed again.";

    /// <summary>The recorded bodies among the vehicles' lines, <paramref name="limit"/> bytes of them at most.</summary>
    public static Gta6KeptBodies Take(string modsFolder, Rpf9Keys keys, string levels, long limit)
    {
        var bodies = new Gta6KeptBodies();
        if (Load(modsFolder) is not { } record || record.Rule != Rule)
            return bodies;
        // (Names that differ only in case are one entry.)
        var recorded = record.Bodies.DistinctBy(body => Rpf9Names.Hash(body.Key)).ToDictionary(body => Convert.ToHexString(BitConverter.GetBytes(Rpf9Names.Hash(body.Key))));
        var starts = Gta6ModsRewind.NestedStarts(levels, keys);
        long dataEnd = Rpf9Redirect.DataEnd(levels);
        using var input = File.OpenRead(levels);
        foreach (string line in Rpf9Manifest.Read(modsFolder).Where(file => file.Owner.StartsWith(Gta6VehicleInstaller.OwnerPrefix, StringComparison.Ordinal)).SelectMany(file => file.Lines))
        {
            if (Parse(line) is not var (nameHash, range, streams) || !recorded.TryGetValue(nameHash, out var body) || !starts.TryGetValue(range.ArchiveId, out long nested))
                continue;
            // (An entry's data has 16 bytes before its streams.)
            long at = nested + range.Offset + 16, length = range.Length - 16;
            if (length <= 0 || length > limit || at + length > dataEnd || streams.Sum(s => (s.Stored + 15) & ~15L) != length)
                continue;
            var chain = new byte[length];
            input.Position = at;
            input.ReadExactly(chain);
            if (body.Value?.EndsWith(' ' + Convert.ToHexString(SHA256.HashData(chain)), StringComparison.Ordinal) != true)
                continue;
            bodies.kept[body.Key] = (body.Value, chain, streams);
            limit -= length;
        }
        return bodies;
    }

    /// <summary>
    /// The entry <paramref name="name"/>'s body compressed: as it was when that is still <paramref name="data"/>, else by
    /// <see cref="Gta6AddonParts.Chain"/>.
    /// </summary>
    public (byte[] Chain, List<(long Inflated, long Stored)> Streams) Chain(string name, byte[] data, ulong flags)
    {
        if (kept.TryRemove(name, out var old) && old.Mark.StartsWith($"{flags:X16} ", StringComparison.Ordinal) && Unpacks(old.Chain, old.Streams, data))
        {
            Interlocked.Increment(ref reused);
            written[name] = old.Mark;
            return (old.Chain, old.Streams);
        }
        var anew = Gta6AddonParts.Chain(data, flags);
        written[name] = Mark(flags, anew.Chain);
        return anew;
    }

    /// <summary>Notes the bodies <see cref="Chain"/> gave, for the next rebuild.</summary>
    public void Write(string modsFolder)
    {
        string path = Gta6ModsPaths.In(modsFolder, Gta6ModsPaths.VehicleBodies), temporary = path + ".tmp";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(temporary, JsonSerializer.Serialize(new Record(Rule, written.OrderBy(b => b.Key, StringComparer.Ordinal).ToDictionary(b => b.Key, string? (b) => b.Value)), Gta6PortOptions.Json));
        File.Move(temporary, path, overwrite: true);
    }

    static Record? Load(string modsFolder)
    {
        string path = Gta6ModsPaths.In(modsFolder, Gta6ModsPaths.VehicleBodies);
        try
        {
            return File.Exists(path) && JsonSerializer.Deserialize<Record>(File.ReadAllText(path), Gta6PortOptions.Json) is { Bodies: not null } record ? record : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // An add line's name hash, where its data is, and its streams (Rpf9Redirect.ChunkItem).
    static (string NameHash, Rpf9PayloadRange Range, List<(long Inflated, long Stored)> Streams)? Parse(string line)
    {
        var fields = line.Split(' ');
        string column = $"{Rpf9Addition.NameColumn:X16}=";
        if (fields[0] != "add" || fields.Length < 5 || Rpf9PayloadRange.Of(line) is not { } range
            || fields.FirstOrDefault(f => f.StartsWith(column, StringComparison.Ordinal)) is not { } name)
            return null;
        var streams = new List<(long, long)>();
        for (int at = 0; at + 16 <= fields[3].Length; at += 16)
        {
            if (!ulong.TryParse(fields[3].AsSpan(at, 16), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _))
                return null;
            var item = Convert.FromHexString(fields[3].AsSpan(at, 16));
            streams.Add((BitConverter.ToUInt32(item) * 16L, (BitConverter.ToUInt16(item, 4) | item[6] << 16) * 16L - (item[7] >> 2 & 15)));
        }
        return (name[column.Length..], range, streams);
    }

    static bool Unpacks(byte[] chain, List<(long Inflated, long Stored)> streams, byte[] data)
    {
        if (streams.Sum(s => s.Inflated) != data.LongLength)
            return false;
        var buffer = new byte[1 << 16];
        int from = 0, to = 0;
        try
        {
            foreach (var (inflated, stored) in streams)
            {
                using var zlib = new ZLibStream(new MemoryStream(chain, from, (int)stored), CompressionMode.Decompress);
                for (int end = to + (int)inflated; to < end;)
                {
                    int count = zlib.Read(buffer, 0, Math.Min(buffer.Length, end - to));
                    if (count == 0 || !buffer.AsSpan(0, count).SequenceEqual(data.AsSpan(to, count)))
                        return false;
                    to += count;
                }
                from += (int)((stored + 15) & ~15L);
            }
            return true;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }
}
