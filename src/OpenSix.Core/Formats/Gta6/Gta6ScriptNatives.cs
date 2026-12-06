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
/// <para>OpenSix ships no tables of names or signatures. A user can place their own tables in the Names folder of
/// OpenSix's data folder (<see cref="NativesFile"/>, <see cref="BuiltInsFile"/>); without them, engine functions are
/// shown by address and built-in methods by class and index.</para>
/// </summary>
public sealed class Gta6ScriptNatives
{
    static readonly Lazy<Gta6ScriptNatives> shared = new(Load);

    readonly Dictionary<uint, Gta6ScriptNative> natives = [];
    readonly Dictionary<(int, int), Gta6ScriptBuiltInMethod> builtIns = [];

    /// <summary>The user's own tables, read once from the Names folder; empty when there are none.</summary>
    public static Gta6ScriptNatives Shared => shared.Value;

    /// <summary>A user-supplied native table: tab separated <c>rva hash name return parameters</c>, a header line.</summary>
    public static string NativesFile => Path.Combine(AppDataFolder.Path, "Names", "gta6-script-natives.tsv");

    /// <summary>User-supplied built-in method records: tab separated <c>class method hash name return args results</c>.</summary>
    public static string BuiltInsFile => Path.Combine(AppDataFolder.Path, "Names", "gta6-script-builtins.tsv");

    public int Count => natives.Count;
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

    /// <summary>The names of the built-in methods, for naming virtual calls by hash.</summary>
    public IEnumerable<string> BuiltInMethodNames => builtIns.Values.Select(method => method.Name).OfType<string>().Distinct();

    static Gta6ScriptNatives Load()
    {
        var tables = new Gta6ScriptNatives();
        tables.AddNatives(FileLines(NativesFile));
        tables.AddBuiltIns(FileLines(BuiltInsFile));
        return tables;
    }

    /// <summary>The lines of an optional table file; none when it is missing or can't be read.</summary>
    internal static IEnumerable<string> FileLines(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllLines(path) : [];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
