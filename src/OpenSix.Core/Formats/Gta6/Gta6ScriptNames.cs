using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// Names for the hashes in GTA VI scripts. A script module is named by joaat of its name, which is also its archive
/// entry's path (<c>minigolf</c>, <c>shared</c>, <c>gamemodes.story000</c>), so module names come from the archive
/// paths OpenSix has found, and from an optional list of the user's own (<see cref="ModulesFile"/>, one name a line).
/// Method names are case-sensitive joaat (<c>.ctor</c>, <c>ToString</c>); the VM's built-in classes are .NET types,
/// hashed as the low half of MurmurHash3 x64 of the full name (<c>System.Object</c>).
/// </summary>
public sealed class Gta6ScriptNames
{
    readonly Dictionary<uint, string> modules = [];
    readonly Dictionary<uint, string> methods = [];

    /// <summary>The VM's 102 built-in classes by index, as far as their hashes were matched to .NET type names.</summary>
    static readonly string?[] BuiltInTypes = BuildBuiltInTypes();

    static readonly Lazy<string[]> ShippedModules = new(() =>
        Gta6ScriptNatives.FileLines(ModulesFile).Select(line => line.Trim()).Where(line => line.Length > 0 && !line.StartsWith('#')).ToArray());

    /// <summary>An optional user-supplied list of script module names, one a line; <c>#</c> starts a comment.</summary>
    public static string ModulesFile => Path.Combine(AppDataFolder.Path, "Names", "gta6-script-modules.txt");

    // Method names whose hashes occur in the scripts' method tables and the built-in classes.
    static readonly string[] WellKnownMethods =
    [
        ".ctor", ".cctor", "Finalize", "Equals", "GetHashCode", "ToString", "GetType", "MemberwiseClone", "Invoke", "Dispose", "MoveNext",
        "Reset", "Start", "Stop", "Update", "PreUpdate", "PostUpdate", "OnUpdate", "Init", "Initialize", "Shutdown", "Load", "Unload",
        "Create", "Destroy", "Launch", "Abort", "Add", "Remove", "Clone", "IsValid", "IsActive", "SetState", "get_Current", "get_Count",
        "get_Item", "set_Item", "GetEnumerator", "CompareTo", "Contains", "Clear", "BeginInvoke", "EndInvoke", "SetStateMachine",
        "AwaitOnCompleted", "AwaitUnsafeOnCompleted", "GetResult", "get_IsCompleted", "OnCompleted", "UnsafeOnCompleted", "GetAwaiter",
    ];

    /// <param name="paths">Archive paths: each file name without its extension, and each folder, names the module
    /// hashes that equal its joaat.</param>
    public Gta6ScriptNames(IEnumerable<string>? paths = null)
    {
        foreach (var name in WellKnownMethods.Concat(Gta6ScriptNatives.Shared.BuiltInMethodNames))
            methods.TryAdd(GtaHash.JoaatCaseSensitive(name), name);
        foreach (var name in ShippedModules.Value)
            AddModule(name);
        if (paths == null)
            return;
        foreach (var path in paths)
        {
            int slash = path.LastIndexOf('/');
            var file = path[(slash + 1)..];
            AddModule(file);
            if (file.EndsWith(".zscript", StringComparison.OrdinalIgnoreCase))
                AddModule(file[..^".zscript".Length]);
        }
    }

    public int ModuleCount => modules.Count;

    /// <summary>The module names from the user's list, if any.</summary>
    public static IReadOnlyList<string> ShippedModuleNames => ShippedModules.Value;

    /// <summary>Adds a module name; false when its hash already has one.</summary>
    public bool AddModule(string name) => name.Length > 0 && modules.TryAdd(GtaHash.Joaat(name), name.ToLowerInvariant());

    public string? Module(uint hash) => modules.GetValueOrDefault(hash);

    public string? Method(uint hash) => methods.GetValueOrDefault(hash);

    /// <summary>The name of built-in class <paramref name="index"/>, or null when it is not known.</summary>
    public static string? BuiltInType(int index) => (uint)index < (uint)BuiltInTypes.Length ? BuiltInTypes[index] : null;

    public static int BuiltInTypeCount => BuiltInTypes.Length;

    static string?[] BuildBuiltInTypes()
    {
        // Every name matches the class's hash A (the low half of MurmurHash3 x64 of it); 56, 71 and 73 are not known.
        var names = new string?[102];
        void Set(int index, string name) => names[index] = name;
        string[] first = ["System.Object", "System.ValueType", "System.Delegate", "System.MulticastDelegate", "System.Reflection.MemberInfo",
            "System.Type", "System.String", "System.SByte", "System.Byte", "System.Int16", "System.UInt16", "System.Int32", "System.UInt32",
            "System.Int64", "System.UInt64", "System.Single", "System.Double", "System.Boolean", "System.Char", "System.Void", "System.Array",
            "System.Guid", "System.DateTime", "System.TimeSpan", "System.Activator", "System.Reflection.MethodBase",
            "System.Reflection.MethodInfo", "System.Reflection.FieldInfo", "System.Reflection.EventInfo", "System.Reflection.PropertyInfo",
            "System.Reflection.ParameterInfo", "System.Collections.BitArray", "System.Collections.Comparer",
            "System.Collections.DictionaryEntry", "System.Collections.ArrayList", "System.EventArgs", "System.Convert", "System.Random",
            "System.Attribute", "System.FlagsAttribute", "System.Diagnostics.DebuggerDisplayAttribute", "System.Enum",
            "System.Reflection.MemberTypes", "System.Reflection.BindingFlags", "System.WeakReference", "System.GC",
            "System.Threading.Tasks.Task", "System.Threading.Tasks.Task`1", "System.Threading.Tasks.ValueTask`1",
            "System.Runtime.CompilerServices.IAsyncStateMachine", "System.Runtime.CompilerServices.AsyncTaskMethodBuilder`1",
            "System.Runtime.CompilerServices.AsyncValueTaskMethodBuilder`1", "System.Runtime.CompilerServices.TaskAwaiter`1",
            "System.Runtime.CompilerServices.ConfiguredTaskAwaitable`1",
            "System.Runtime.CompilerServices.ConfiguredTaskAwaitable`1+ConfiguredTaskAwaiter",
            "System.Runtime.CompilerServices.ValueTaskAwaiter`1"];
        for (int i = 0; i < first.Length; i++)
            Set(i, first[i]);
        Set(57, "System.Runtime.CompilerServices.ConfiguredValueTaskAwaitable`1");
        Set(58, "System.Threading.Tasks.TaskCompletionSource`1");
        Set(59, "System.Threading.CancellationToken");
        Set(60, "System.Threading.CancellationTokenSource");
        Set(61, "System.Collections.Generic.KeyValuePair`2");
        for (int i = 1; i <= 8; i++)
            Set(61 + i, $"System.ValueTuple`{i}");
        Set(70, "System.Span`1");
        Set(72, "System.Nullable`1");
        Set(74, "System.Collections.Generic.Dictionary`2");
        Set(75, "System.Collections.Generic.Dictionary`2+Entry");
        Set(76, "System.Collections.Generic.Dictionary`2+Enumerator");
        Set(77, "System.Collections.Generic.Dictionary`2+KeyCollection");
        Set(78, "System.Collections.Generic.Dictionary`2+KeyCollection+Enumerator");
        Set(79, "System.Collections.Generic.Dictionary`2+ValueCollection");
        Set(80, "System.Collections.Generic.Dictionary`2+ValueCollection+Enumerator");
        Set(81, "System.IDisposable");
        Set(82, "System.IComparable");
        Set(83, "System.Collections.IEnumerable");
        Set(84, "System.Collections.IEnumerator");
        Set(85, "System.Collections.IComparer");
        Set(86, "System.Collections.IEqualityComparer");
        Set(87, "System.Collections.ICollection");
        Set(88, "System.Collections.IDictionary");
        Set(89, "System.Collections.IDictionaryEnumerator");
        Set(90, "System.Collections.IList");
        Set(91, "System.Collections.Generic.IEnumerable`1");
        Set(92, "System.Collections.Generic.IEnumerator`1");
        Set(93, "System.Collections.Generic.ICollection`1");
        Set(94, "System.Collections.Generic.IList`1");
        Set(95, "System.Collections.Generic.IReadOnlyCollection`1");
        Set(96, "System.Collections.Generic.IReadOnlyList`1");
        Set(97, "System.Collections.Generic.IDictionary`2");
        Set(98, "System.Collections.Generic.IReadOnlyDictionary`2");
        Set(99, "System.StringSplitOptions");
        Set(100, "System.Threading.Tasks.TaskStatus");
        Set(101, "System.DayOfWeek");
        return names;
    }
}
