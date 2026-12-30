using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenSix.Core.Archives.Rpf9;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// Texture databases of a GTA VI mods folder that have no copy there. Mods change little of one (a ped shard is 950 MB, its
/// changes 5 MB), though adding textures moves the rest down, so what stands for the copy is a list of parts: ranges of the
/// game's own file and pieces of new data in <see cref="PieceFolder"/>. The larp plugin puts them together as the game reads
/// (plugins/larp/larp_overlay_files.cpp), by the list in <see cref="ListFile"/>. Such a file goes by the path its copy would
/// have; every function here takes plain files too, so callers need not know which they have. A backup of one is a list too.
/// </summary>
public static class Gta6LooseFile
{
    public const string StateFolder = @"opensix\state\loose", PieceFolder = @"opensix\textures", ListFile = @"opensix\textures.txt";
    const string OwnFolder = "opensix", Extension = ".ttpf";

    /// <param name="File">The piece's file in <see cref="PieceFolder"/>, named by its hash; null for the game's own file.</param>
    internal sealed record Part(long Length, string? File, long Offset);

    /// <param name="Base">The game's own file, with its size and its mark (<see cref="MarkOf"/>) when the first change was made.</param>
    internal sealed record State(string Base, long BaseSize, string Mark, List<Part> Parts)
    {
        public bool IsUnchanged => Parts is [{ File: null, Offset: 0 } only] && only.Length == BaseSize;
    }

    /// <summary>What <see cref="Compose"/> puts together: bytes, or a range of a file.</summary>
    internal readonly record struct Segment(ReadOnlyMemory<byte> Bytes, string? Path, long Offset, long Length)
    {
        public static Segment Of(ReadOnlyMemory<byte> bytes) => new(bytes, null, 0, bytes.Length);

        public static Segment Range(string path, long offset, long length) => new(default, path, offset, length);
    }

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    static readonly Lock writing = new();

    /// <summary>Whether a path in a mods folder stands for one of the game's files read together with the mods' changes.</summary>
    public static bool IsDirect(string path) => Locate(path) != null;

    /// <summary>Whether a mods folder has a file, as a copy or as a direct one.</summary>
    public static bool Exists(string path) => File.Exists(path) || IsDirect(path);

    /// <summary>Whether a file is of the kind that needs no copy.</summary>
    public static bool IsKind(string name) => name.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a file is a direct one that nothing is changed in.</summary>
    internal static bool IsUnchanged(string path) => Locate(path) is var (_, file) && Load(file).IsUnchanged;

    /// <summary>Has mods change one of the game's files, which isn't in the mods folder yet, without a copy of it.</summary>
    internal static void Begin(string mods, string relative, string gameFile)
    {
        if (!IsKind(relative) || relative.Contains(' '))
            throw new NotSupportedException($"{relative} can't be changed without a copy of it.");
        Save(mods, StateFile(mods, relative), StateOf(gameFile));
    }

    // One of the game's files with nothing changed.
    static State StateOf(string gameFile)
    {
        using var file = File.OpenRead(gameFile);
        return new State(Path.GetFullPath(gameFile), file.Length, MarkOf(file), [new Part(file.Length, null, 0)]);
    }

    /// <summary>
    /// Tells a version of a texture database from the others, also from one of the same size: the hash of its header and the
    /// table of its blocks (<see cref="Gta6TexturePack"/>), which says where each lies and how far it is filled. The larp
    /// plugin checks it by the same rule (MarkOfTextures in larp_overlay_files.cpp).
    /// </summary>
    internal static string MarkOf(Stream file)
    {
        const int header = 16, row = 8, most = 1 << 24;
        var head = new byte[header];
        file.Position = 0;
        file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        long table = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(4)) * (long)row;
        return Rpf9Overlay.MarkOf(file, (int)Math.Min(header + table, Math.Min(file.Length, most)));
    }

    // The mods folder and the state file of a direct file. A copy that is there is what the game reads.
    static (string Mods, string StateFile)? Locate(string path)
    {
        if (!Path.GetFileName(path).Contains(Extension, StringComparison.OrdinalIgnoreCase) || File.Exists(path))
            return null;
        string full = Path.GetFullPath(path);
        for (string? mods = Path.GetDirectoryName(full); mods != null; mods = Path.GetDirectoryName(mods))
            if (StateFile(mods, Path.GetRelativePath(mods, full)) is var file && File.Exists(file))
                return (mods, file);
        return null;
    }

    static string StateFile(string mods, string relative) => Path.Combine(mods, StateNameOf(relative));

    /// <summary>The file, relative to the mods folder, that says what a file without a copy is made of.</summary>
    internal static string StateNameOf(string relative) => Path.Combine(StateFolder, relative + ".json");

    static State Load(string stateFile)
    {
        var state = JsonSerializer.Deserialize<State>(File.ReadAllText(stateFile), Json) ?? throw new InvalidDataException($"{stateFile} is empty.");
        return state with { Base = Rpf9Overlay.GameFile(stateFile, state.Base) };
    }

    static void Save(string mods, string stateFile, State state)
    {
        WholeFile.Write(stateFile, TextOf(state));
        WriteList(mods);
    }

    internal static string TextOf(State state) => JsonSerializer.Serialize(state, Json);

    static IEnumerable<(string Relative, State State)> States(string mods, Func<string, bool>? isWanted = null)
    {
        string folder = Path.Combine(mods, StateFolder);
        return Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*.json", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase)
                .Select(file => (Relative: Path.GetRelativePath(folder, file)[..^".json".Length], File: file)).Where(x => isWanted?.Invoke(x.Relative) != false).Select(x => (x.Relative, Load(x.File)))
            : [];
    }

    // The files that mods change without a copy, or those that have one all the same: the game reads that.
    static IEnumerable<(string Relative, State State)> ChangedStates(string mods, bool hasCopy = false) =>
        States(mods, name => !IsBackup(name) && File.Exists(Path.Combine(mods, name)) == hasCopy).Where(x => !x.State.IsUnchanged);

    /// <summary>Writes what the plugin reads: each changed file with the version of the game's own, then its parts in order (numbers are hex).</summary>
    internal static void WriteList(string mods)
    {
        var text = new StringBuilder();
        foreach (var (relative, state) in ChangedStates(mods))
        {
            text.Append(CultureInfo.InvariantCulture, $"file {relative.Replace('\\', '/')} {state.BaseSize:X} {state.Mark}\n");
            foreach (var part in state.Parts)
                text.Append(CultureInfo.InvariantCulture, $"part {part.File ?? "-"} {part.Offset:X} {part.Length:X}\n");
        }
        string list = Path.Combine(mods, ListFile);
        if (text.Length > 0)
            WholeFile.Write(list, Encoding.UTF8.GetBytes(text.ToString()));
        else
            File.Delete(list);
    }

    /// <summary>Opens a file as the game sees it.</summary>
    public static Stream OpenRead(string path) => Locate(path) is var (mods, file)
        ? OpenRead(mods, Load(file))
        : new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);

    internal static Stream OpenRead(string mods, State state) => new Gta6LooseStream(OpenBase(state), Path.Combine(mods, PieceFolder), state.Parts, null);

    /// <summary>Opens a file to be written over in place; it keeps its length. A direct one is changed when it is closed.</summary>
    internal static Stream OpenWrite(string path)
    {
        if (Locate(path) is not var (mods, file))
            return new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        var state = Load(file);
        string pieces = Path.Combine(mods, PieceFolder);
        return new Gta6LooseStream(OpenBase(state), pieces, state.Parts, parts =>
        {
            lock (writing)
                Save(mods, file, state with { Parts = parts });
        });
    }

    static FileStream OpenBase(State state)
    {
        var file = File.Open(state.Base, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (IsOf(state, file))
        {
            file.Position = 0;
            return file;
        }
        file.Dispose();
        throw new InvalidDataException($"The game has another version of {Path.GetFileName(state.Base)} than the mods' textures were made for (a game update?): install the mods again.");
    }

    static bool IsOf(State state, FileStream file) => file.Length == state.BaseSize && MarkOf(file) == state.Mark;

    /// <summary>Whether the game's own file is no longer the one a direct file was made of.</summary>
    internal static bool IsOutdated(string path)
    {
        if (Locate(path) is not var (_, file) || Load(file) is not { } state)
            return false;
        if (!File.Exists(state.Base))
            return true;
        using var own = File.OpenRead(state.Base);
        return !IsOf(state, own);
    }

    /// <summary>The length of a file as the game sees it.</summary>
    public static long LengthOf(string path) => Locate(path) is var (_, file) ? Load(file).Parts.Sum(part => part.Length) : Port.Gta6ModsRoom.LengthOf(path);

    /// <summary>Makes <paramref name="target"/> the same as <paramref name="source"/>: a direct file's list, or the whole of a plain one.</summary>
    internal static void Copy(string source, string target)
    {
        lock (writing)
        {
            if (Locate(source) is var (mods, file))
            {
                DeletePlain(target);
                Save(mods, StateFile(mods, Path.GetRelativePath(mods, Path.GetFullPath(target))), Load(file));
                return;
            }
            var direct = Locate(target);
            WholeFile.Write(target, temporary => File.Copy(source, temporary, overwrite: true));
            Forget(direct);
        }
    }

    /// <summary>Makes a real copy of a direct file, for whoever wants one: the game reads that from then on.</summary>
    public static void WriteCopy(string path)
    {
        lock (writing)
        {
            var direct = Locate(path);
            WholeFile.Write(path, temporary =>
            {
                using var input = OpenRead(path);
                using var output = File.Create(temporary);
                input.CopyTo(output);
            });
            Forget(direct);
        }
    }

    /// <summary>Takes a file out of the mods folder; the game then reads its own again.</summary>
    internal static void Delete(string path)
    {
        lock (writing)
        {
            DeletePlain(path);
            Forget(Locate(path));
        }
    }

    // (Its folder is seldom there: nothing makes one for a direct file.)
    static void DeletePlain(string path)
    {
        if (File.Exists(path))
            File.Delete(path);
    }

    static void Forget((string Mods, string StateFile)? direct)
    {
        if (direct is not var (mods, file))
            return;
        File.Delete(file);
        WriteList(mods);
    }

    /// <summary>
    /// Writes <paramref name="target"/> anew from bytes and ranges of files, itself among them. It is a direct file when one
    /// of them is, else a plain one.
    /// </summary>
    internal static void Compose(string target, params IReadOnlyList<Segment> segments)
    {
        lock (writing)
        {
            foreach (var segment in segments)
                if (segment.Path != null && Locate(segment.Path) is var (mods, file))
                {
                    var state = Load(file);
                    var parts = PartsOf(mods, state, segments);
                    DeletePlain(target);
                    Save(mods, StateFile(mods, Path.GetRelativePath(mods, Path.GetFullPath(target))), state with { Parts = parts });
                    return;
                }
            WholeFile.Write(target, temporary =>
            {
                using var output = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
                foreach (var bytes in segments.SelectMany(BytesOf))
                    output.Write(bytes.Span);
            });
        }
    }

    /// <summary>What a file that has a Legacy copy is to be made of once that is gone: ranges of the game's own, and new data, which is written.</summary>
    internal static State StateOf(string mods, string gameFile, IReadOnlyList<Segment> segments)
    {
        var state = StateOf(gameFile);
        return state with { Parts = PartsOf(mods, state, segments) };
    }

    static List<Part> PartsOf(string mods, State state, IReadOnlyList<Segment> segments)
    {
        var parts = new List<Part>();
        for (int i = 0; i < segments.Count; i++)
        {
            if (Known(state, segments[i]) is { } known)
            {
                parts.AddRange(Slice(known, segments[i].Offset, segments[i].Offset + segments[i].Length));
                continue;
            }
            // New data that follows one another is one piece.
            int first = i;
            while (i + 1 < segments.Count && Known(state, segments[i + 1]) == null)
                i++;
            if (WritePiece(Path.Combine(mods, PieceFolder), segments.Skip(first).Take(i + 1 - first).SelectMany(BytesOf)) is { Length: > 0 } piece)
                parts.Add(piece);
        }
        return Joined(parts);
    }

    // The parts of the file a segment is a range of, when that is the game's own or one made of it; null for new data.
    static IReadOnlyList<Part>? Known(State state, Segment segment) =>
        segment.Path == null ? null
        : string.Equals(Path.GetFullPath(segment.Path), state.Base, StringComparison.OrdinalIgnoreCase) ? [new Part(state.BaseSize, null, 0)]
        : Locate(segment.Path) is var (_, file) && Load(file) is var other && other.Base == state.Base ? other.Parts
        : null;

    // A little at a time: what was given is written over by the next.
    static IEnumerable<ReadOnlyMemory<byte>> BytesOf(Segment segment)
    {
        if (segment.Path == null)
        {
            yield return segment.Bytes;
            yield break;
        }
        using var input = OpenRead(segment.Path);
        input.Position = segment.Offset;
        var buffer = new byte[(int)Math.Min(4 << 20, segment.Length)];
        for (long left = segment.Length; left > 0;)
        {
            int count = (int)Math.Min(buffer.Length, left);
            input.ReadExactly(buffer, 0, count);
            yield return buffer.AsMemory(0, count);
            left -= count;
        }
    }

    internal static Part WritePiece(string folder, params IEnumerable<ReadOnlyMemory<byte>> data)
    {
        Directory.CreateDirectory(folder);
        string temporary = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
        long length = 0;
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using (var output = File.Create(temporary))
            foreach (var bytes in data)
            {
                hasher.AppendData(bytes.Span);
                output.Write(bytes.Span);
                length += bytes.Length;
            }
        string name = Convert.ToHexString(hasher.GetHashAndReset()) + ".bin", file = Path.Combine(folder, name);
        if (Rpf9Overlay.IsWritten(file, length))
            File.Delete(temporary);
        else
            WholeFile.MoveOver(temporary, file);
        return new Part(length, name, 0);
    }

    /// <summary>The parts that make up a range of the file.</summary>
    internal static IEnumerable<Part> Slice(IEnumerable<Part> parts, long from, long to)
    {
        long place = 0;
        foreach (var part in parts)
        {
            long start = Math.Max(from, place), end = Math.Min(to, place + part.Length);
            if (start < end)
                yield return part with { Offset = part.Offset + start - place, Length = end - start };
            place += part.Length;
        }
        if (to > place)
            throw new EndOfStreamException("The range is past the end of the file.");
    }

    /// <summary>The same with parts that follow one another in one file made one.</summary>
    internal static List<Part> Joined(IEnumerable<Part> parts)
    {
        var joined = new List<Part>();
        foreach (var part in parts)
            if (joined.Count > 0 && joined[^1] is var last && last.File == part.File && last.Offset + last.Length == part.Offset)
                joined[^1] = last with { Length = last.Length + part.Length };
            else
                joined.Add(part);
        return joined;
    }

    /// <summary>Notes what a direct file is now; the result puts it back.</summary>
    internal static Action? Snapshot(string path)
    {
        if (Locate(path) is not var (mods, file))
            return null;
        var before = Load(file);
        return () =>
        {
            lock (writing)
                Save(mods, file, before);
        };
    }

    /// <summary>Lets go of the pieces no file uses any more. Not while a change can still be taken back.</summary>
    internal static void Collect(string mods)
    {
        lock (writing)
            Rpf9Overlay.DeleteOthers(Path.Combine(mods, PieceFolder), States(mods).SelectMany(x => x.State.Parts).Select(part => part.File));
    }

    /// <summary>The changed files of a mods folder that have no copy, relative to it, each with how much of it is the mods'.</summary>
    public static IReadOnlyList<(string Name, long Changed)> Changed(string mods) =>
        [.. ChangedStates(mods).Select(x => (x.Relative, x.State.Parts.Where(part => part.File != null).Sum(part => part.Length)))];

    /// <summary>
    /// Those that a copy was put over since: an older OpenSix made it, or somebody put it there. Each with its length before,
    /// which is more than the game's own when mods had added textures.
    /// </summary>
    internal static IReadOnlyList<(string Name, long Length)> PutOver(string mods) =>
        [.. ChangedStates(mods, hasCopy: true).Select(x => (x.Relative, x.State.Parts.Sum(part => part.Length)))];

    static bool IsBackup(string relative) => relative.StartsWith(OwnFolder + @"\", StringComparison.OrdinalIgnoreCase);

    /// <summary>What is wrong with a mods folder's direct files: game files that changed, and pieces that are missing or damaged.</summary>
    public static IReadOnlyList<string> Problems(string mods)
    {
        var problems = new List<string>();
        var good = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var (relative, state) in States(mods))
        {
            if (!IsBackup(relative) && IsOutdated(Path.Combine(mods, relative)))
                problems.Add($"{relative}: the game has another version of it than what is changed in it was made for (a game update?), so nothing of that is in the game.");
            foreach (string piece in state.Parts.Select(part => part.File).OfType<string>().Distinct())
            {
                if (!good.TryGetValue(piece, out bool whole))
                    good[piece] = whole = IsWhole(Path.Combine(mods, PieceFolder, piece));
                if (!whole)
                    problems.Add($"{relative}: its changes in {piece} are missing or damaged.");
            }
        }
        return problems;
    }

    static bool IsWhole(string piece)
    {
        if (!File.Exists(piece))
            return false;
        using var file = File.OpenRead(piece);
        return Convert.ToHexString(SHA256.HashData(file)) == Path.GetFileNameWithoutExtension(piece);
    }
}
