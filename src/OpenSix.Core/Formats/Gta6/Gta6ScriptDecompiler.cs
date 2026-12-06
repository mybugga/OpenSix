using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>A function in a decompiled script, with the zero-based line its header starts on.</summary>
public sealed record Gta6ScriptDecompiledFunction(string Name, int Offset, int Line);

/// <summary>The decompiled text of a script and counts that say how well it went.</summary>
public sealed class Gta6ScriptDecompilation
{
    public required string Text { get; init; }
    public required IReadOnlyList<Gta6ScriptDecompiledFunction> Functions { get; init; }
    /// <summary>Functions decompiled.</summary>
    public int FunctionCount { get; init; }
    /// <summary>Functions whose control flow became if/else, loops and switches with no goto left.</summary>
    public int StructuredCount { get; init; }
    /// <summary><c>callcpp</c> calls, and those whose engine function has a name.</summary>
    public int NativeCalls { get; init; }
    public int NamedNativeCalls { get; init; }
    /// <summary>Places where the evaluation stack did not match up (a value taken from an empty stack, or paths that
    /// meet with different stack depths); each is marked in the text.</summary>
    public int StackIssues { get; init; }
    public int Instructions { get; init; }
    /// <summary>True when the text stopped at its size limit before the last function.</summary>
    public bool Truncated { get; init; }
}

/// <summary>
/// Decompiles a GTA VI script module to C#-like pseudo-code: its classes with their methods, locals and arguments,
/// expressions rebuilt from the evaluation stack, if/else, loops and switches, and calls by name (the module's own
/// functions, imported modules, virtual methods, built-in class methods and engine functions with their signatures).
/// Control flow that does not fit those shapes falls back to labels and goto; every instruction is accounted for.
/// <para>Stack effects follow the interpreter (<c>sub_143DE2550</c>): values are 8-byte slots, vectors take two, and a
/// call to a script function takes as many slots as the callee's prologue declares and leaves what its return
/// instruction copies back. Imported functions are measured in their own module when <c>imports</c> can supply it.</para>
/// </summary>
public sealed partial class Gta6ScriptDecompiler
{
    static readonly ConditionalWeakTable<Gta6Script, Dictionary<int, (int Params, int Results)>> SignatureCache = new();

    readonly Gta6Script script;
    readonly Gta6ScriptNames? names;
    readonly Gta6ScriptNatives natives;
    readonly Func<uint, Gta6Script?>? imports;
    readonly Dictionary<uint, Gta6Script?> importCache = [];
    readonly List<Gta6ScriptInstruction> code;
    readonly Dictionary<int, int> indexOfOffset;
    readonly SortedSet<int> functionStarts = [];
    readonly Dictionary<int, Gta6ScriptMethod> methodAt = [];
    readonly Dictionary<int, string> entryNames = [];

    int nativeCalls, namedNativeCalls, stackIssues;

    /// <param name="imports">Finds an imported module by the joaat of its name, so calls into it take the right number
    /// of arguments and results; null or a null result falls back to an estimate from the surrounding code.</param>
    public Gta6ScriptDecompiler(Gta6Script script, Gta6ScriptNames? names = null, Func<uint, Gta6Script?>? imports = null,
        Gta6ScriptNatives? natives = null)
    {
        this.script = script;
        this.names = names;
        this.imports = imports;
        this.natives = natives ?? Gta6ScriptNatives.Shared;
        code = script.Disassemble(out _);
        indexOfOffset = new Dictionary<int, int>(code.Count);
        for (int i = 0; i < code.Count; i++)
            indexOfOffset[code[i].Offset] = i;
        FindFunctions();
    }

    /// <summary>Where each function starts: method records, entry points, initializers, prologues and the targets of local
    /// calls and function references.</summary>
    void FindFunctions()
    {
        foreach (var method in script.Methods)
            if (!method.IsNative && indexOfOffset.ContainsKey((int)method.CodeOffset))
            {
                functionStarts.Add((int)method.CodeOffset);
                methodAt.TryAdd((int)method.CodeOffset, method);
            }
        foreach (var entry in script.EntryPoints)
            if (indexOfOffset.ContainsKey((int)entry.CodeOffset))
            {
                functionStarts.Add((int)entry.CodeOffset);
                entryNames.TryAdd((int)entry.CodeOffset, entry.NameHash == 0 ? "main" : names?.Method(entry.NameHash) ?? "entry_" + Hex(entry.NameHash));
            }
        foreach (int initializer in new[] { script.InitializerOffset, script.SecondInitializerOffset })
            if (initializer >= 0 && indexOfOffset.ContainsKey(initializer))
            {
                functionStarts.Add(initializer);
                entryNames.TryAdd(initializer, "initializer_" + Hex((uint)initializer));
            }
        Span<byte> ops = stackalloc byte[16];
        foreach (var instruction in code)
        {
            if (instruction.Opcode is 131 or 132 or 398)
                functionStarts.Add(instruction.Offset);
            else if (instruction.Opcode is 133 or 134 or 126)
            {
                script.ReadOperands(instruction, ops[..(instruction.Length - 2)]);
                int target = instruction.Opcode == 134 ? BinaryPrimitives.ReadUInt16LittleEndian(ops[1..]) : (int)BinaryPrimitives.ReadUInt32LittleEndian(ops[1..]);
                if (ops[0] == 0 && indexOfOffset.ContainsKey(target))
                    functionStarts.Add(target);
            }
        }
        if (code.Count > 0)
            functionStarts.Add(code[0].Offset);
    }

    /// <summary>Decompiles every function. <paramref name="textLimit"/> caps the text (in characters) for very large
    /// modules; the counts always cover every function.</summary>
    public Gta6ScriptDecompilation Decompile(int textLimit = int.MaxValue)
    {
        var inv = CultureInfo.InvariantCulture;
        var text = new StringBuilder();
        var functions = new List<Gta6ScriptDecompiledFunction>();
        string moduleName = names?.Module(script.NameHash) ?? "module_" + Hex(script.NameHash);
        text.Append("// ").Append(moduleName).Append(" (joaat ").Append(Hex(script.NameHash)).Append("), GTA VI script decompiled by OpenSix\n");
        if (script.Imports.Count > 1)
            text.Append("// Imports: ").Append(string.Join(", ", script.Imports.Skip(1).Select(import => ModuleName(import.NameHash)))).Append('\n');
        text.Append("// Values are 8-byte slots: arg_n and local_n name a slot, s_n a value carried between blocks, t_n a temporary.\n\n");

        // Functions grouped by the class their method record names; the rest belong to the module's static class.
        var starts = functionStarts.ToArray();
        var owners = new Dictionary<uint, List<int>>();
        var moduleFunctions = new List<int>();
        for (int i = 0; i < starts.Length; i++)
        {
            if (methodAt.TryGetValue(starts[i], out var method) && script.ImportOfType(method.Owner) is { Index: 0 })
            {
                if (!owners.TryGetValue(method.Owner, out var list))
                    owners[method.Owner] = list = [];
                list.Add(i);
            }
            else
                moduleFunctions.Add(i);
        }

        int structured = 0, decompiled = 0;
        bool truncated = false;
        var groups = new List<(string Header, List<int> Functions)> { ("static class " + Identifier(moduleName), moduleFunctions) };
        foreach (var (owner, list) in owners.OrderBy(pair => pair.Value[0]))
        {
            var type = script.Types[(int)owner];
            groups.Add(("class " + TypeName(owner) + " : " + Gta6ScriptListing.TypeName(script, (uint)type.BaseType, names) + "   // " +
                type.NameHash.ToString("X16", inv), list));
        }
        foreach (var (header, list) in groups)
        {
            if (list.Count == 0)
                continue;
            bool writing = text.Length < textLimit;
            if (writing)
                text.Append(header).Append("\n{\n");
            foreach (int index in list)
            {
                int start = starts[index];
                int end = index + 1 < starts.Length ? starts[index + 1] : int.MaxValue;
                var function = DecompileFunction(start, end);
                decompiled++;
                if (function.Structured)
                    structured++;
                if (text.Length < textLimit)
                {
                    functions.Add(new Gta6ScriptDecompiledFunction(function.Name, start, CountLines(text)));
                    function.Write(text);
                }
                else
                    truncated = true;
            }
            if (writing)
                text.Append("}\n\n");
        }
        if (truncated)
            text.Append("// ... the text stops here: the module is too large to show whole.\n");

        return new Gta6ScriptDecompilation
        {
            Text = text.ToString(),
            Functions = functions,
            FunctionCount = decompiled,
            StructuredCount = structured,
            NativeCalls = nativeCalls,
            NamedNativeCalls = namedNativeCalls,
            StackIssues = stackIssues,
            Instructions = code.Count,
            Truncated = truncated,
        };
    }

    int lineCountCache, lineCountAt;

    // Lines so far, counted incrementally (the text only grows).
    int CountLines(StringBuilder text)
    {
        for (int i = lineCountAt; i < text.Length; i++)
            if (text[i] == '\n')
                lineCountCache++;
        lineCountAt = text.Length;
        return lineCountCache;
    }

    /// <summary>The name a function of this module goes by: main, its method name with the offset, or func_offset.</summary>
    string FunctionName(int offset)
    {
        if (entryNames.TryGetValue(offset, out var entry))
            return entry;
        if (methodAt.TryGetValue(offset, out var method) && names?.Method(method.NameHash) is { } name)
            return Identifier(name.TrimStart('.')) + "_" + offset.ToString("X8", CultureInfo.InvariantCulture);
        return "func_" + offset.ToString("X8", CultureInfo.InvariantCulture);
    }

    /// <summary>A function of an imported module: <c>module.func_offset</c>, with the method name when its record has one.</summary>
    string ImportedFunctionName(int importIndex, int offset)
    {
        if (importIndex == 0)
            return FunctionName(offset);
        string module = importIndex < script.Imports.Count ? Identifier(ModuleName(script.Imports[importIndex].NameHash)) : "import" + importIndex;
        string function = "func_" + offset.ToString("X8", CultureInfo.InvariantCulture);
        if (Import(importIndex) is { } imported)
            foreach (var method in imported.Methods)
                if (method.CodeOffset == (uint)offset && names?.Method(method.NameHash) is { } name)
                {
                    function = Identifier(name.TrimStart('.')) + "_" + offset.ToString("X8", CultureInfo.InvariantCulture);
                    break;
                }
        return module + "." + function;
    }

    string ModuleName(uint hash) => names?.Module(hash) ?? "module_" + Hex(hash);

    /// <summary>A type by id: built-in by its .NET name, this module's as type_n, an imported one as module.type_n.</summary>
    string TypeName(uint typeId)
    {
        if (typeId == uint.MaxValue)
            return "object";
        if ((typeId & 0x80000000) != 0)
            return BuiltInName((int)(typeId & 0x3FFF));
        if (script.ImportOfType(typeId) is not { } import)
            return "type_" + typeId.ToString(CultureInfo.InvariantCulture);
        string local = "type_" + (typeId - import.FirstType).ToString(CultureInfo.InvariantCulture);
        return import.Index == 0 ? local : Identifier(ModuleName(import.NameHash)) + "." + local;
    }

    /// <summary>A built-in class by its .NET name without the namespace (<c>Type</c>, <c>Dictionary`2</c> as Dictionary).</summary>
    static string BuiltInName(int index)
    {
        // Class 71's name hash matches no .NET type, but its methods are Interlocked's (Add, Increment, Exchange,
        // CompareExchange, And, Or).
        if (index == 71)
            return "Interlocked";
        if (Gta6ScriptNames.BuiltInType(index) is not { } full)
            return "BuiltIn" + index.ToString(CultureInfo.InvariantCulture);
        string name = full[(full.LastIndexOf('.') + 1)..];
        int tick = name.IndexOf('`');
        return (tick >= 0 ? name[..tick] + name[(name.IndexOf('+') is var plus and >= 0 ? plus : name.Length)..] : name).Replace('+', '.');
    }

    /// <summary>The value size in bytes of a type, from its descriptor (this module's or an imported one's); null when unknown.</summary>
    int? ValueSize(uint typeId)
    {
        if ((typeId & 0x80000000) != 0)
            return BuiltInValueSize((int)(typeId & 0x3FFF));
        if (script.ImportOfType(typeId) is not { } import)
            return null;
        var module = import.Index == 0 ? script : Import(import.Index);
        int index = (int)(typeId - import.FirstType);
        return module != null && index < module.Types.Count ? module.Types[index].ValueSize : null;
    }

    // Value sizes of the built-in value types (class +112); references and the rest are one slot.
    internal static int BuiltInValueSize(int index) => index switch
    {
        7 or 8 or 17 => 1,
        9 or 10 or 18 => 2,
        11 or 12 or 15 or 41 or 99 or 100 or 101 => 4,
        21 or 33 or 61 => 16,
        _ => 8,
    };

    Gta6Script? Import(int importIndex)
    {
        if (importIndex == 0)
            return script;
        return importIndex < script.Imports.Count ? Module(script.Imports[importIndex].NameHash) : null;
    }

    /// <summary>A module by the joaat of its name, from the import resolver.</summary>
    Gta6Script? Module(uint hash)
    {
        if (hash == script.NameHash)
            return script;
        if (imports == null)
            return null;
        if (!importCache.TryGetValue(hash, out var module))
            importCache[hash] = module = imports(hash);
        return module;
    }

    /// <summary>A script function's parameter slots (its prologue) and result slots (its return instruction), or null
    /// when the module is not available.</summary>
    (int Params, int Results)? Signature(int importIndex, int offset) => Import(importIndex) is { } module ? SignatureIn(module, offset) : null;

    static (int Params, int Results) SignatureIn(Gta6Script module, int offset)
    {
        var cache = SignatureCache.GetValue(module, _ => []);
        lock (cache)
        {
            if (!cache.TryGetValue(offset, out var signature))
                cache[offset] = signature = MeasureSignature(module, offset);
            return signature;
        }
    }

    static (int Params, int Results) MeasureSignature(Gta6Script module, int offset)
    {
        var bytes = module.Code;
        Span<byte> ops = stackalloc byte[16];
        int parameters = 0, pc = offset;
        bool first = true;
        while (pc >= 0 && pc + 2 <= bytes.Length)
        {
            int opcode = Gta6ScriptOpcodes.Decode(BinaryPrimitives.ReadUInt16LittleEndian(bytes[pc..]));
            if (opcode >= Gta6ScriptOpcodes.Count)
                break;
            int length = Gta6ScriptOpcodes.Length(opcode);
            if (pc + length > bytes.Length)
                break;
            Gta6ScriptOpcodes.DecodeOperands(bytes.Slice(pc + 2, length - 2), ops);
            if (opcode is 131 or 132 or 398)
            {
                if (!first)
                    break;
                parameters = opcode == 398 ? ops[0] : ops[0] >> 4;
            }
            else if (opcode == 144)
                return (parameters, 0);
            else if (opcode == 145)
                return (parameters, 1);
            else if (opcode == 146)
                return (parameters, ops[0]);
            first = false;
            pc += length;
        }
        return (parameters, 0);
    }

    /// <summary>
    /// A virtual call's method, by declaring type and slot. The declaring type's virtual table names the implementation
    /// (a script function or a built-in method); for an abstract method or an interface, a type that derives from or
    /// implements it supplies one, which gives the result count (the name stays the slot, as other overrides may run).
    /// Without either, the method records of the type, in order, stand for its slots. Otherwise the call is shown on the
    /// object cast to the declaring type, by slot, and its results are left to the caller.
    /// </summary>
    (ScriptExpr Target, string Name, int? Results) VirtualCall(uint typeId, int slot, ScriptExpr target)
    {
        string slotName = "slot_" + slot.ToString(CultureInfo.InvariantCulture);
        if ((typeId & 0x80000000) != 0)
        {
            if (BuiltInVirtual((int)(typeId & 0x3FFF), slot) is { } builtIn)
                return (target, builtIn.Name ?? slotName, Results(builtIn));
        }
        else if (script.ImportOfType(typeId) is { } import && Import(import.Index) is { } module)
        {
            int local = (int)(typeId - import.FirstType);
            string? name = VirtualCache.GetValue(module, Slots).TryGetValue(((uint)local, slot), out var record) ? names?.Method(record.NameHash) : null;
            if (Concrete(module.VirtualSlot(local, slot)) is ulong entry && Implementation(module, entry) is var (function, results) && results != null)
                return (target, name ?? function, results);
            if (Override(module, local, slot) is var (owner, overriding) && Implementation(owner, overriding) is (_, int someResults))
                return (name != null ? target : new CastExpr(TypeName(typeId), target), name ?? slotName, someResults);
            if (record != null)
                return (target, name ?? MethodName(record.NameHash), record.Results);
            var declared = module.Methods.Where(method => method.Owner == (uint)local).ToList();
            if (slot < declared.Count)
                return (target, names?.Method(declared[slot].NameHash) ?? MethodName(declared[slot].NameHash), declared[slot].Results);
        }
        return (new CastExpr(TypeName(typeId), target), slotName, null);
    }

    static ulong? Concrete(ulong? entry) => entry is ulong value && value != 0 && value != ulong.MaxValue ? value : null;

    /// <summary>A virtual table entry of a type in <paramref name="module"/>: the function's name and result slots.</summary>
    (string Name, int? Results) Implementation(Gta6Script module, ulong entry)
    {
        if ((entry & 0xFF00000000) == 0xFF00000000)
        {
            if ((~entry & 0xFF00080000) != 0 && natives.BuiltIn((int)(entry >> 8) & 0xFF, (int)entry & 0xFF) is { } method)
                return (method.Name ?? "method_" + (entry & 0xFF).ToString(CultureInfo.InvariantCulture), Results(method));
            return ("engine_" + (entry & 0x7FFFF).ToString(CultureInfo.InvariantCulture), null);
        }
        int calleeImport = (int)(entry >> 32) & 0xFF;
        int offset = (int)(uint)entry;
        var callee = calleeImport == 0 ? module : calleeImport < module.Imports.Count ? Module(module.Imports[calleeImport].NameHash) : null;
        if (callee == null)
            return ("func_" + offset.ToString("X8", CultureInfo.InvariantCulture), null);
        string function = callee == script ? FunctionName(offset)
            : Identifier(ModuleName(callee.NameHash)) + "_func_" + offset.ToString("X8", CultureInfo.InvariantCulture);
        return (function, SignatureIn(callee, offset).Results);
    }

    /// <summary>A concrete entry for slot <paramref name="slot"/> of an abstract type or interface, from a type that derives
    /// from or implements it, in its own module, this one or the modules this one imports.</summary>
    (Gta6Script Owner, ulong Entry)? Override(Gta6Script declaring, int local, int slot)
    {
        var candidates = new List<Gta6Script> { declaring, script };
        for (int i = 1; i < script.Imports.Count; i++)
            if (Import(i) is { } imported)
                candidates.Add(imported);
        foreach (var module in candidates.Distinct())
        {
            uint id;
            if (module == declaring)
                id = (uint)local;
            else if (module.Imports.FirstOrDefault(import => import.Index > 0 && import.NameHash == declaring.NameHash) is { } import)
                id = import.FirstType + (uint)local;
            else
                continue;
            if (!ImplementerCache.GetValue(module, Implementers).TryGetValue(id, out var types))
                continue;
            foreach (var (type, start) in types)
                if (Concrete(module.VirtualSlot(type, start + slot)) is ulong entry)
                    return (module, entry);
        }
        return null;
    }

    static readonly ConditionalWeakTable<Gta6Script, Dictionary<uint, List<(int Type, int Slot)>>> ImplementerCache = new();

    /// <summary>For each type id a module's types derive from or implement, those types and where its slots start.</summary>
    static Dictionary<uint, List<(int Type, int Slot)>> Implementers(Gta6Script module)
    {
        var map = new Dictionary<uint, List<(int, int)>>();
        for (int type = 0; type < module.Types.Count; type++)
            foreach (var (id, slot) in module.InterfaceMap(type))
            {
                if (id == (uint)type || (id & 0x80000000) != 0)
                    continue;
                if (!map.TryGetValue(id, out var list))
                    map[id] = list = [];
                list.Add((type, slot));
            }
        return map;
    }

    /// <summary>A built-in class's virtual method by slot: System.Object's four, an interface's methods in order, and for
    /// other classes their first virtual method after Object's.</summary>
    Gta6ScriptBuiltInMethod? BuiltInVirtual(int classIndex, int slot)
    {
        int[] objectSlots = [1, 2, 4, 6];
        if (slot < 4 && (classIndex == 0 || Gta6ScriptNames.BuiltInType(classIndex) is not { } name || !IsInterface(name)))
            return natives.BuiltIn(0, objectSlots[Math.Max(0, slot)]);
        if (Gta6ScriptNames.BuiltInType(classIndex) is { } interfaceName && IsInterface(interfaceName))
            return natives.BuiltIn(classIndex, slot);
        return classIndex == 32 && slot == 4 ? natives.BuiltIn(32, 0) : null;
    }

    static bool IsInterface(string fullName) => fullName[(fullName.LastIndexOf('.') + 1)..] is ['I', >= 'A' and <= 'Z', ..];
    static int Results(Gta6ScriptBuiltInMethod method) => method.Results >= 0 ? method.Results : method.ReturnType switch
    {
        0x80000013 => 0,
        0x80000015 => 2,
        _ => 1,
    };

    static readonly ConditionalWeakTable<Gta6Script, Dictionary<(uint, int), Gta6ScriptMethod>> VirtualCache = new();

    static Dictionary<(uint, int), Gta6ScriptMethod> Slots(Gta6Script module)
    {
        var table = new Dictionary<(uint, int), Gta6ScriptMethod>();
        foreach (var method in module.Methods)
            if (method.VtableSlot != ushort.MaxValue)
                table.TryAdd((method.Owner, method.VtableSlot), method);
        return table;
    }

    internal static string Hex(uint value) => "0x" + value.ToString("X8", CultureInfo.InvariantCulture);

    internal static string Float(float value)
    {
        if (float.IsNaN(value))
            return "float.NaN";
        if (float.IsInfinity(value))
            return value > 0 ? "float.PositiveInfinity" : "float.NegativeInfinity";
        string text = value.ToString("R", CultureInfo.InvariantCulture);
        if (!text.Contains('.') && !text.Contains('E'))
            text += ".0";
        return text + "f";
    }

    /// <summary>A name made safe as an identifier: dots and other punctuation become underscores.</summary>
    internal static string Identifier(string name)
    {
        var text = new StringBuilder(name.Length);
        foreach (char c in name)
            text.Append(char.IsLetterOrDigit(c) || c == '_' ? c : '_');
        if (text.Length == 0 || char.IsDigit(text[0]))
            text.Insert(0, '_');
        return text.ToString();
    }
}
