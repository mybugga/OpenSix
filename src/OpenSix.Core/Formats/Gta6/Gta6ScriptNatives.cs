using System.Globalization;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>An engine function a script calls with <c>callcpp</c>: its address, native hash, name and signature.</summary>
/// <param name="Rva">Its address in game_scarlett_master.exe 1.0.2.1, relative to the image base: <c>callcpp</c>'s operand.</param>
/// <param name="Hash">The 64-bit native hash, GTA V style.</param>
/// <param name="Name">The name with its namespace (<c>ENTITY::GET_ENTITY_COORDS</c>), or null when not known.</param>
/// <param name="ReturnType">The return type as the table gives it (<c>void</c>, <c>Vec3</c>, <c>Entity</c>, ...).</param>
/// <param name="Parameters">The parameter list, comma separated, possibly empty.</param>
public sealed record Gta6ScriptNative(uint Rva, ulong Hash, string? Name, string ReturnType, string Parameters)
{
    /// <summary>The name, or <c>_0x</c> and the hash for a native whose name is not known.</summary>
    public string DisplayName => Name ?? "_0x" + Hash.ToString("X16", CultureInfo.InvariantCulture);

    public string Signature => ReturnType + " " + DisplayName + "(" + Parameters + ")";
}

/// <summary>A method of one of the VM's 102 built-in classes, as the engine registers it.</summary>
/// <param name="NameHash">Case-sensitive joaat of the method name.</param>
/// <param name="Name">The name, where a .NET member name hashes to <paramref name="NameHash"/>.</param>
/// <param name="ReturnType">The return type id (<c>0x80000013</c> is <c>System.Void</c>).</param>
/// <param name="Arguments">Argument slots, <c>this</c> included; -1 when the engine registers no fixed count.</param>
/// <param name="Results">Result slots, or -1.</param>
public sealed record Gta6ScriptBuiltInMethod(int Class, int Index, uint NameHash, string? Name, uint ReturnType, int Arguments, int Results);

/// <summary>
/// The engine functions GTA VI scripts call. <c>callcpp</c> (opcode 139) jumps to <c>qword_1498C1810 + s32</c>, where
/// the base is <c>&amp;sub_141D109B0 − (name hash ^ ROR32(module key, 12))</c>; that key is <c>0x1D109B0</c> in every
/// module, so the base is the image base and the operand is the function's address relative to it. <c>callnative</c>
/// (opcode 138) calls method n of built-in class c.
/// <para>OpenSix ships no tables of names or signatures. The built-in methods are read from the user's own
/// game_scarlett_master.exe (<see cref="Gta6ScriptBuiltIns"/>) and kept in <see cref="BuiltInsCacheFile"/>; engine
/// function names come only from a table the user places in the Names folder of OpenSix's data folder
/// (<see cref="NativesFile"/>), and a table of the user's own built-in methods (<see cref="BuiltInsFile"/>) is used
/// instead of the executable's. Without them, engine functions are shown by address and built-in methods by class and
/// index.</para>
/// </summary>
public sealed class Gta6ScriptNatives
{
    static Gta6ScriptNatives? shared;

    readonly Dictionary<uint, Gta6ScriptNative> natives = [];
    readonly Dictionary<(int, int), Gta6ScriptBuiltInMethod> builtIns = [];

    /// <summary>The tables in use: the user's own from the Names folder, and the built-in methods read from their
    /// executable before when they have no table of those. Empty when there are none.</summary>
    public static Gta6ScriptNatives Shared
    {
        get
        {
            if (Volatile.Read(ref shared) is { } tables)
                return tables;
            Interlocked.CompareExchange(ref shared, Load(NativesFile, BuiltInsFile, BuiltInsCacheFile), null);
            return shared!;
        }
    }

    /// <summary>A user-supplied native table: tab separated <c>rva hash name return parameters</c>, a header line.</summary>
    public static string NativesFile => Path.Combine(AppDataFolder.Path, "Names", "gta6-script-natives.tsv");

    /// <summary>User-supplied built-in method records: tab separated <c>class method hash name return args results</c>.
    /// Used instead of reading them from the executable.</summary>
    public static string BuiltInsFile => Path.Combine(AppDataFolder.Path, "Names", "gta6-script-builtins.tsv");

    /// <summary>The built-in methods read from the user's game_scarlett_master.exe, in the same format, so it is read once.</summary>
    public static string BuiltInsCacheFile => Path.Combine(AppDataFolder.Path, "Names", "gta6-script-builtins-exe.tsv");

    // The cache's first line names the size of the executable it was read from; another size is another build.
    const string CacheSourcePrefix = "# Read by OpenSix from game_scarlett_master.exe, bytes: ";

    public int Count => natives.Count;

    /// <summary>The number of built-in methods known.</summary>
    public int BuiltInCount => builtIns.Count;
    public int NamedCount => natives.Values.Count(native => native.Name != null);

    /// <summary>The native at an address relative to the image base, or null.</summary>
    public Gta6ScriptNative? Find(uint rva) => natives.GetValueOrDefault(rva);

    /// <summary>Method <paramref name="index"/> of built-in class <paramref name="classIndex"/>, or null.</summary>
    public Gta6ScriptBuiltInMethod? BuiltIn(int classIndex, int index) => builtIns.GetValueOrDefault((classIndex, index));

    /// <summary>Reads a native table: tab separated <c>rva hash name return parameters</c>, hex numbers, a header line.</summary>
    public void AddNatives(IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            var parts = line.Split('\t');
            if (parts.Length < 3 || !uint.TryParse(parts[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint rva))
                continue;
            ulong.TryParse(parts[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong hash);
            string name = parts[2].Trim();
            natives[rva] = new Gta6ScriptNative(rva, hash, name.Length == 0 ? null : name, parts.Length > 3 ? parts[3].Trim() : "",
                parts.Length > 4 ? parts[4].Trim() : "");
        }
    }

    /// <summary>Reads built-in method records: tab separated <c>class method hash name return args results</c>.</summary>
    public void AddBuiltIns(IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            if (line.StartsWith('#'))
                continue;
            var parts = line.Split('\t');
            if (parts.Length < 7 || !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int classIndex) ||
                !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int index))
                continue;
            uint.TryParse(parts[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint hash);
            uint.TryParse(parts[4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint returnType);
            int.TryParse(parts[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out int arguments);
            int.TryParse(parts[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out int results);
            builtIns[(classIndex, index)] = new Gta6ScriptBuiltInMethod(classIndex, index, hash, parts[3].Length == 0 ? null : parts[3], returnType,
                arguments, results);
        }
    }

    public void AddBuiltIns(IEnumerable<Gta6ScriptBuiltInMethod> methods)
    {
        foreach (var method in methods)
            builtIns[(method.Class, method.Index)] = method;
    }

    /// <summary>The names of the built-in methods, for naming virtual calls by hash.</summary>
    public IEnumerable<string> BuiltInMethodNames => builtIns.Values.Select(method => method.Name).OfType<string>().Distinct();

    /// <summary>
    /// Reads the built-in methods from the user's game_scarlett_master.exe when OpenSix has none from it yet (no
    /// table of the user's own, no cache from an executable of this size), saves them to <see cref="BuiltInsCacheFile"/>
    /// and puts them in <see cref="Shared"/>. True when built-in methods are known afterwards.
    /// </summary>
    public static bool EnsureBuiltIns(string executablePath, CancellationToken cancellation = default)
    {
        if (NameLists.Exists(BuiltInsFile))
            return Shared.BuiltInCount > 0;
        long length = new FileInfo(executablePath).Length;
        if (HasBuiltInsFrom(length))
            return true;
        var found = Gta6ScriptBuiltIns.FindInExecutable(executablePath, cancellation);
        UseBuiltIns(found ?? []);
        if (found == null)
            return false;
        try
        {
            SaveCache(BuiltInsCacheFile, found, length);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
        return true;
    }

    /// <summary>
    /// True when nothing needs reading from this executable: the user has a table of their own, or the methods in use
    /// were read from an executable of the same size.
    /// </summary>
    public static bool BuiltInsAreCurrent(string executablePath) =>
        NameLists.Exists(BuiltInsFile) || HasBuiltInsFrom(new FileInfo(executablePath).Length);

    static bool HasBuiltInsFrom(long executableLength) => Shared.BuiltInCount > 0 && CacheSourceLength(BuiltInsCacheFile) == executableLength;

    /// <summary>
    /// Reads the built-in methods from the user's game_scarlett_master.exe again, whatever was read before, and saves them
    /// to <see cref="BuiltInsCacheFile"/>. They are put in <see cref="Shared"/> unless the user has a table of their own,
    /// which still comes first. The number read, or null when the executable holds none OpenSix can find.
    /// </summary>
    public static int? RebuildBuiltIns(string executablePath, CancellationToken cancellation = default)
    {
        long length = new FileInfo(executablePath).Length;
        var found = Gta6ScriptBuiltIns.FindInExecutable(executablePath, cancellation);
        if (found == null)
            return null;
        cancellation.ThrowIfCancellationRequested();
        SaveCache(BuiltInsCacheFile, found, length);
        if (!NameLists.Exists(BuiltInsFile))
            UseBuiltIns(found);
        return found.Count;
    }

    /// <summary>Puts these built-in methods in <see cref="Shared"/> in place of the ones it has.</summary>
    public static void UseBuiltIns(IEnumerable<Gta6ScriptBuiltInMethod> methods)
    {
        var tables = new Gta6ScriptNatives();
        foreach (var (rva, native) in Shared.natives)
            tables.natives[rva] = native;
        tables.AddBuiltIns(methods);
        Volatile.Write(ref shared, tables);
    }

    internal static void SaveCache(string path, IEnumerable<Gta6ScriptBuiltInMethod> methods, long sourceLength)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + ".tmp";
        File.WriteAllLines(temporary,
            [CacheSourcePrefix + sourceLength.ToString(CultureInfo.InvariantCulture), Gta6ScriptBuiltIns.Header, .. methods.Select(Gta6ScriptBuiltIns.ToLine)]);
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>The size of the executable a cache was read from, or -1.</summary>
    internal static long CacheSourceLength(string path)
    {
        var first = FileLines(path).FirstOrDefault();
        return first != null && first.StartsWith(CacheSourcePrefix, StringComparison.Ordinal) &&
            long.TryParse(first.AsSpan(CacheSourcePrefix.Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out long length) ? length : -1;
    }

    /// <summary>The user's engine functions, and the built-in methods from the user's table, else from the cache.</summary>
    internal static Gta6ScriptNatives Load(string nativesFile, string builtInsFile, string cacheFile)
    {
        var tables = new Gta6ScriptNatives();
        tables.AddNatives(FileLines(nativesFile));
        tables.AddBuiltIns(NameLists.Exists(builtInsFile) ? FileLines(builtInsFile) : FileLines(cacheFile));
        return tables;
    }

    /// <summary>
    /// The lines of an optional table file; none when it is missing or can't be read. A table in the Names folder that the
    /// user has no file of is read from the build's embedded copy, if any (<see cref="NameLists"/>).
    /// </summary>
    internal static IEnumerable<string> FileLines(string path) => NameLists.ReadAllLines(path);
}
