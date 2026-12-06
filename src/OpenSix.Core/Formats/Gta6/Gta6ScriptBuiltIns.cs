using System.Buffers.Binary;
using System.Globalization;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// Reads the script VM's built-in class methods from the user's own game_scarlett_master.exe, the way the archive keys
/// are found there. The engine fills one 32-byte descriptor per method with a small function, recognized by its code:
/// <c>rcx</c> is the descriptor, a static entry in its class's method array; <c>edx</c> the case-sensitive joaat of the
/// name; <c>r9d</c> the return type id; the fifth and sixth arguments the argument and result slot counts (bytes, 0xFF
/// for no fixed count). Each class has a function making these calls; the VM's type setup calls it and then defines the
/// class with its type id, 0x80000000 plus the class index. A method's index is its descriptor's position in its class's
/// array. The values are followed through each function from its start (bounds from the exception directory), with
/// the instruction forms such code uses.
/// </summary>
public static class Gta6ScriptBuiltIns
{
    // The descriptor fill: push rsi; mov [rcx],edx; mov esi,[rsp+48h]; mov rax,[rsp+40h]; mov r10b,[rsp+30h];
    // mov r11b,[rsp+38h]; mov rdx,[r8]; mov [rcx+8],rdx.
    static readonly byte[] DescriptorFill =
    [
        0x56, 0x89, 0x11, 0x8B, 0x74, 0x24, 0x48, 0x48, 0x8B, 0x44, 0x24, 0x40, 0x44, 0x8A, 0x54, 0x24, 0x30, 0x44, 0x8A, 0x5C, 0x24, 0x38,
        0x49, 0x8B, 0x10, 0x48, 0x89, 0x51, 0x08,
    ];

    const uint TypeIdBase = 0x80000000;
    const int MaxClasses = 0x400;
    const int MaxFunctionLength = 1 << 20;

    // .NET member names, matched to the registered hashes.
    static readonly string[] MemberNames =
    [
        ".ctor", "Add", "AddDays", "AddEventHandler", "AddHours", "AddMilliseconds", "AddMinutes", "AddMonths", "AddYears", "And",
        "Cancel", "Clear", "Collect", "Combine", "Compare", "CompareExchange", "CompareTo", "Concat", "Contains", "ContainsKey",
        "Copy", "CopyTo", "CreateDelegate", "CreateInstance", "CreateLinkedTokenSource", "Decrement", "Dispose", "Duration",
        "EnsureCapacity", "Equals", "Exchange", "Exit", "Finalize", "FindEntry", "Format", "FromDays", "FromHours",
        "FromMilliseconds", "FromMinutes", "FromResult", "FromSeconds", "Get", "GetAddMethod", "GetCustomAttributes",
        "GetElementType", "GetEnumUnderlyingType", "GetEnumerator", "GetEvent", "GetEvents", "GetField", "GetFields",
        "GetGenericArguments", "GetGenericTypeDefinition", "GetGetMethod", "GetHashCode", "GetInterface", "GetInterfaces",
        "GetInvocationList", "GetMember", "GetMembers", "GetMethod", "GetMethods", "GetNames", "GetNestedTypes", "GetParameters",
        "GetProperties", "GetProperty", "GetRemoveMethod", "GetSetMethod", "GetType", "GetTypeFromHandle", "GetUnderlyingType",
        "GetUninitializedObject", "GetValue", "GetValues", "Increment", "IndexOf", "Insert", "Invoke", "IsAssignableFrom",
        "IsDefined", "IsEntered", "IsInfinity", "IsInstanceOfType", "IsNaN", "IsNegativeInfinity", "IsNullOrEmpty",
        "IsNullOrWhiteSpace", "IsPositiveInfinity", "IsSubclassOf", "MakeArrayType", "MakeByRefType", "MoveNext", "Negate",
        "NewGuid", "Next", "NextDouble", "Or", "Parse", "Remove", "RemoveAt", "RemoveEventHandler", "Replace", "Reset", "Reverse",
        "Run", "Set", "SetAll", "SetCanceled", "SetStateMachine", "SetValue", "Split", "StartsWith", "Substring", "Subtract",
        "SuppressFinalize", "ToBoolean", "ToByte", "ToByteArray", "ToCharArray", "ToDouble", "ToInt16", "ToInt32", "ToInt64",
        "ToLower", "ToObject", "ToSByte", "ToSingle", "ToString", "ToUInt16", "ToUInt32", "ToUInt64", "ToUpper", "Trim", "TrimEnd",
        "TrimExcess", "TrimStart", "TryEnter", "TryGetValue", "TryParse", "WhenAll", "WhenAny", "get_BaseType", "get_Chars",
        "get_CompletedTask", "get_Count", "get_Current", "get_Date", "get_Day", "get_DayOfWeek", "get_DayOfYear", "get_Days",
        "get_DeclaringType", "get_DefaultValue", "get_Entry", "get_EventHandlerType", "get_FieldType", "get_FullName",
        "get_HasDefaultValue", "get_Hour", "get_Hours", "get_Id", "get_IsAbstract", "get_IsAlive", "get_IsArray", "get_IsByRef",
        "get_IsCanceled", "get_IsCancellationRequested", "get_IsClass", "get_IsCompleted", "get_IsCompletedSuccessfully",
        "get_IsConstructedGenericType", "get_IsEnum", "get_IsFaulted", "get_IsFinal", "get_IsFixedSize", "get_IsGenericType",
        "get_IsGenericTypeDefinition", "get_IsIn", "get_IsInitOnly", "get_IsInterface", "get_IsNested", "get_IsOptional",
        "get_IsOut", "get_IsPrimitive", "get_IsPublic", "get_IsReadOnly", "get_IsRetval", "get_IsStatic", "get_IsSynchronized",
        "get_IsValueType", "get_IsVirtual", "get_IsVisible", "get_Item", "get_Key", "get_Keys", "get_Length", "get_MemberType",
        "get_Method", "get_Millisecond", "get_Milliseconds", "get_Minute", "get_Minutes", "get_Month", "get_Name", "get_None",
        "get_Now", "get_ParameterType", "get_Position", "get_PropertyType", "get_ReturnParameter", "get_ReturnType", "get_Second",
        "get_Seconds", "get_Status", "get_SyncRoot", "get_Target", "get_TimeOfDay", "get_Today", "get_Token", "get_TotalDays",
        "get_TotalHours", "get_TotalMilliseconds", "get_TotalMinutes", "get_TotalSeconds", "get_Value", "get_Values", "get_Year",
        "op_Addition", "op_Equality", "op_GreaterThan", "op_GreaterThanOrEqual", "op_Inequality", "op_LessThan",
        "op_LessThanOrEqual", "op_Subtraction", "set_Item", "set_Key", "set_Target", "set_Value",
    ];

    static readonly Lazy<Dictionary<uint, string>> NamesByHash = new(() =>
    {
        var names = new Dictionary<uint, string>();
        foreach (var name in MemberNames)
            names.TryAdd(GtaHash.JoaatCaseSensitive(name), name);
        return names;
    });

    /// <summary>The .NET member name whose case-sensitive joaat is <paramref name="hash"/>, or null.</summary>
    public static string? NameOf(uint hash) => NamesByHash.Value.GetValueOrDefault(hash);

    /// <summary>The header line of a built-in method table.</summary>
    public const string Header = "class\tmethod\thash\tname\treturn\targs\tresults";

    /// <summary>One record as a table line: tab separated <c>class method hash name return args results</c>, the hash and
    /// return type id in hex.</summary>
    public static string ToLine(Gta6ScriptBuiltInMethod method) => string.Join('\t',
        method.Class.ToString(CultureInfo.InvariantCulture), method.Index.ToString(CultureInfo.InvariantCulture),
        method.NameHash.ToString("X8", CultureInfo.InvariantCulture), method.Name ?? "", method.ReturnType.ToString("X8", CultureInfo.InvariantCulture),
        method.Arguments.ToString(CultureInfo.InvariantCulture), method.Results.ToString(CultureInfo.InvariantCulture));

    /// <summary>
    /// Reads the built-in methods from game_scarlett_master.exe, ordered by class and index. Returns null when the
    /// executable is not a build whose registration code is recognized.
    /// </summary>
    public static IReadOnlyList<Gta6ScriptBuiltInMethod>? FindInExecutable(string executablePath, CancellationToken cancellation = default)
    {
        using var input = File.Open(executablePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var image = PortableExecutable.TryRead(input);
        if (image == null)
            return null;
        try
        {
            return Find(input, image, cancellation);
        }
        catch (Exception error) when (error is EndOfStreamException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    static IReadOnlyList<Gta6ScriptBuiltInMethod>? Find(FileStream input, PortableExecutable image, CancellationToken cancellation)
    {
        // One pass over the code: the descriptor fill, and every direct call into the code section.
        var code = image.CodeSection;
        if (code == null)
            return null;
        uint fill = 0;
        int fills = 0;
        var calls = new List<(uint Site, uint Target)>();
        image.Scan(input, code, DescriptorFill.Length, cancellation, (window, rva, owned) =>
        {
            for (int at = 0; at < owned; at++)
            {
                if (window[at] == 0xE8 && at + 5 <= window.Length)
                {
                    long target = rva + at + 5L + BinaryPrimitives.ReadInt32LittleEndian(window[(at + 1)..]);
                    if (target >= code.VirtualAddress && target < code.VirtualAddress + code.VirtualSize)
                        calls.Add((rva + (uint)at, (uint)target));
                }
                else if (window[at] == DescriptorFill[0] && window[at..].StartsWith(DescriptorFill))
                {
                    fill = rva + (uint)at;
                    fills++;
                }
            }
        });
        if (fills != 1)
            return null;

        // Each function that fills descriptors held in static data: its methods by descriptor.
        var functions = image.ReadFunctions(input);
        var methodsByFunction = new Dictionary<uint, List<Registration>>();
        foreach (int function in calls.Where(call => call.Target == fill).Select(call => FunctionIndex(functions, call.Site)).Distinct())
        {
            cancellation.ThrowIfCancellationRequested();
            if (function < 0)
                return null;
            var trace = Trace(image, input, functions[function], target => target == fill);
            if (trace == null)
                return null;
            var methods = new List<Registration>();
            foreach (var call in trace)
            {
                // A descriptor that is not a static entry (a helper that builds one at run time) is not a built-in's.
                if (call.Rcx is not { } descriptor)
                    continue;
                if (call.Rdx is not { } hash || call.R9 is not { } returnType || !call.Stack.TryGetValue(0x20, out ulong arguments) ||
                    !call.Stack.TryGetValue(0x28, out ulong results))
                    return null;
                methods.Add(new Registration(descriptor, (uint)hash, (uint)returnType, (sbyte)(byte)arguments, (sbyte)(byte)results));
            }
            if (methods.Count > 0)
                methodsByFunction[functions[function].Begin] = methods;
        }
        if (methodsByFunction.Count == 0)
            return null;

        // The type setup calls every one of those functions; after each, a call defines its class with the type id.
        int setup = calls.Where(call => methodsByFunction.ContainsKey(call.Target)).GroupBy(call => FunctionIndex(functions, call.Site))
            .MaxBy(group => group.Count())?.Key ?? -1;
        if (setup < 0 || Trace(image, input, functions[setup], _ => true) is not { } setupCalls)
            return null;
        var define = setupCalls.Where(call => !methodsByFunction.ContainsKey(call.Target)).GroupBy(call => call.Target)
            .MaxBy(group => group.Count())?.Key;
        var definitions = setupCalls.Where(call => call.Target == define).ToList();
        if (definitions.Count == 0)
            return null;
        // The type id is the stack argument that holds 0x80000000 plus a class index at every definition.
        var idSlots = definitions.Select(call => call.Stack.Where(slot => IsTypeId(slot.Value)).Select(slot => slot.Key).ToHashSet())
            .Aggregate((all, next) => { all.IntersectWith(next); return all; });
        if (idSlots.Count != 1)
            return null;
        long idSlot = idSlots.Single();
        var classOf = new Dictionary<uint, int>();
        var pending = new List<uint>();
        foreach (var call in setupCalls)
        {
            if (methodsByFunction.ContainsKey(call.Target))
                pending.Add(call.Target);
            else if (call.Target == define)
            {
                int classIndex = (int)((uint)call.Stack[idSlot] - TypeIdBase);
                foreach (uint function in pending)
                    if (classOf.TryGetValue(function, out int other) && other != classIndex)
                        return null;
                    else
                        classOf[function] = classIndex;
                pending.Clear();
            }
        }
        if (methodsByFunction.Keys.Any(function => !classOf.ContainsKey(function)))
            return null;

        var records = new List<Gta6ScriptBuiltInMethod>();
        foreach (var group in methodsByFunction.GroupBy(pair => classOf[pair.Key]).OrderBy(group => group.Key))
        {
            int index = 0;
            foreach (var method in group.SelectMany(pair => pair.Value).OrderBy(method => method.Descriptor))
                records.Add(new Gta6ScriptBuiltInMethod(group.Key, index++, method.Hash, NameOf(method.Hash), method.ReturnType, method.Arguments,
                    method.Results));
        }
        return records;
    }

    static bool IsTypeId(ulong value) => (value & 0xFFFFFFFF) is >= TypeIdBase and < TypeIdBase + MaxClasses;

    readonly record struct Registration(ulong Descriptor, uint Hash, uint ReturnType, int Arguments, int Results);

    /// <summary>A direct call and the values it is made with: the first, second and fourth arguments when known, and the
    /// stack slots above the stack pointer that hold known values.</summary>
    sealed record Call(uint Target, ulong? Rcx, ulong? Rdx, ulong? R9, Dictionary<long, ulong> Stack);

    /// <summary>The index of the function holding an address, or -1.</summary>
    static int FunctionIndex((uint Begin, uint End)[] functions, uint rva)
    {
        int low = 0, high = functions.Length - 1;
        while (low <= high)
        {
            int middle = (low + high) >>> 1;
            if (rva < functions[middle].Begin)
                high = middle - 1;
            else if (rva >= functions[middle].End)
                low = middle + 1;
            else
                return middle;
        }
        return -1;
    }

    /// <summary>
    /// Follows the register and stack values from the function's first instruction to its last, in address order,
    /// and returns its direct calls for which <paramref name="wanted"/> is true. Null when an instruction is not decoded.
    /// </summary>
    static List<Call>? Trace(PortableExecutable image, FileStream input, (uint Begin, uint End) range, Func<uint, bool> wanted)
    {
        var (function, end) = range;
        if (end <= function || end - function > MaxFunctionLength)
            return null;
        var bytes = image.Read(input, function, (int)(end - function));
        if (bytes == null)
            return null;
        var machine = new Machine();
        var calls = new List<Call>();
        for (int at = 0; at < bytes.Length;)
        {
            if (!X64Instruction.TryDecode(bytes.AsSpan(at), out var instruction))
                return null;
            uint next = function + (uint)(at + instruction.Length);
            if (!instruction.Vex && instruction.Map == 0 && instruction.Opcode == 0xE8)
            {
                uint target = (uint)(next + instruction.Immediate);
                if (wanted(target))
                    calls.Add(new Call(target, machine.Get(1), machine.Get(2), machine.Get(9), machine.StackArguments()));
            }
            machine.Execute(instruction, next);
            at += instruction.Length;
        }
        return calls;
    }

    /// <summary>
    /// Register and stack values along a straight run of code. A register holds a known constant, an address on the
    /// stack (an offset from the stack pointer at the function's entry), or nothing known.
    /// </summary>
    sealed class Machine
    {
        const byte Unknown = 0, Constant = 1, StackAddress = 2;
        const int Rsp = 4;
        static readonly int[] Volatile = [0, 1, 2, 8, 9, 10, 11];

        readonly ulong[] values = new ulong[16];
        readonly byte[] kinds = new byte[16];
        readonly Dictionary<long, ulong> slots = [];
        // rsp, as an offset from its value at the function's entry. Only push and sub move it: code after the epilogue
        // is reached by jumps from the body, where it has the body's value.
        long StackPointer
        {
            get => (long)values[Rsp];
            set => values[Rsp] = (ulong)value;
        }

        public Machine()
        {
            kinds[Rsp] = StackAddress;
        }

        public ulong? Get(int register) => kinds[register] == Constant ? values[register] : null;

        /// <summary>The known stack slots at or above the stack pointer, by their offset from it.</summary>
        public Dictionary<long, ulong> StackArguments()
        {
            var arguments = new Dictionary<long, ulong>();
            foreach (var (offset, value) in slots)
                if (offset >= StackPointer && offset < StackPointer + 0x200)
                    arguments[offset - StackPointer] = value;
            return arguments;
        }

        void Set(int register, ulong value, int size)
        {
            if (register == Rsp)
                return;
            if (size < 4)
            {
                kinds[register] = Unknown;
                return;
            }
            kinds[register] = Constant;
            values[register] = size == 4 ? value & 0xFFFFFFFF : value;
        }

        void Copy(int destination, int source, int size)
        {
            if (destination == Rsp)
                return;
            if (kinds[source] == Constant)
                Set(destination, values[source], size);
            else if (kinds[source] == StackAddress && size == 8)
            {
                kinds[destination] = StackAddress;
                values[destination] = values[source];
            }
            else
                kinds[destination] = Unknown;
        }

        void Clear(int register)
        {
            if (register != Rsp)
                kinds[register] = Unknown;
        }

        // A byte register without REX: 4 to 7 are ah, ch, dh and bh.
        void ClearByte(in X64Instruction instruction, int register) => Clear(instruction.Rex == 0 && register is >= 4 and < 8 ? register - 4 : register);

        long? StackOffset(in X64Instruction instruction)
        {
            if (!instruction.HasMemory || instruction.RipRelative || instruction.Index != X64Instruction.NoRegister ||
                instruction.Base == X64Instruction.NoRegister || kinds[instruction.Base] != StackAddress)
                return null;
            return (long)values[instruction.Base] + instruction.Displacement;
        }

        void Store(in X64Instruction instruction, int size, ulong? value)
        {
            if (StackOffset(instruction) is not { } offset)
                return;
            foreach (long key in slots.Keys.Where(key => key > offset - 8 && key < offset + size).ToList())
                slots.Remove(key);
            if (value is { } known)
                slots[offset] = size switch { 1 => known & 0xFF, 2 => known & 0xFFFF, 4 => known & 0xFFFFFFFF, _ => known };
        }

        ulong? Load(in X64Instruction instruction, int size) => StackOffset(instruction) is { } offset && slots.TryGetValue(offset, out ulong value)
            ? size == 4 ? value & 0xFFFFFFFF : value
            : null;

        void ClearDestination(in X64Instruction instruction, int size)
        {
            if (instruction.Mod == 3)
            {
                if (size == 1)
                    ClearByte(instruction, instruction.Rm);
                else
                    Clear(instruction.Rm);
            }
            else
                Store(instruction, size, null);
        }

        static ulong? Arithmetic(int operation, ulong left, ulong right) => operation switch
        {
            0 => left + right,
            1 => left | right,
            4 => left & right,
            5 => left - right,
            6 => left ^ right,
            _ => null,
        };

        /// <summary>Applies one instruction; <paramref name="next"/> is the address after it.</summary>
        public void Execute(in X64Instruction instruction, uint next)
        {
            if (instruction.Vex || instruction.Map != 0)
            {
                ExecuteExtended(instruction);
                return;
            }
            byte op = instruction.Opcode;
            int size = instruction.OperandSize;
            switch (op)
            {
                case >= 0x50 and <= 0x57:
                    StackPointer -= 8;
                    return;
                case >= 0x58 and <= 0x5F:
                    Clear((op & 7) | ((instruction.Rex & 1) << 3));
                    return;
                case < 0x40 when (op & 7) < 4:
                {
                    int operation = op >> 3;
                    bool byteSized = (op & 1) == 0;
                    bool toRegister = (op & 2) != 0;
                    if (operation == 7)
                        return;
                    if (byteSized)
                    {
                        if (toRegister)
                            ClearByte(instruction, instruction.Reg);
                        else
                            ClearDestination(instruction, 1);
                        return;
                    }
                    if (instruction.Mod != 3)
                    {
                        if (toRegister)
                            Clear(instruction.Reg);
                        else
                            Store(instruction, size, null);
                        return;
                    }
                    int destination = toRegister ? instruction.Reg : instruction.Rm;
                    int source = toRegister ? instruction.Rm : instruction.Reg;
                    if (operation == 6 && destination == source)
                        Set(destination, 0, size);
                    else if (kinds[destination] == Constant && kinds[source] == Constant &&
                        Arithmetic(operation, values[destination], values[source]) is { } result)
                        Set(destination, result, size);
                    else
                        Clear(destination);
                    return;
                }
                case < 0x40 when (op & 7) is 4 or 5:
                    if (op >> 3 != 7)
                        Clear(0);
                    return;
                case 0x80 or 0x81 or 0x83:
                {
                    int operation = instruction.Reg & 7;
                    if (operation == 7)
                        return;
                    if (op == 0x80)
                    {
                        ClearDestination(instruction, 1);
                        return;
                    }
                    if (instruction.Mod != 3)
                    {
                        Store(instruction, size, null);
                        return;
                    }
                    if (instruction.Rm == Rsp)
                    {
                        if (operation == 5)
                            StackPointer -= instruction.Immediate;
                        return;
                    }
                    if (kinds[instruction.Rm] == Constant && Arithmetic(operation, values[instruction.Rm], (ulong)instruction.Immediate) is { } result)
                        Set(instruction.Rm, result, size);
                    else
                        Clear(instruction.Rm);
                    return;
                }
                case 0x84 or 0x85 or 0xA8 or 0xA9:
                case >= 0x70 and <= 0x7F:
                case 0xC2 or 0xC3 or 0xCC or 0x90 or 0xE9 or 0xEB:
                    return;
                case 0x88:
                    if (instruction.Mod == 3)
                        ClearByte(instruction, instruction.Rm);
                    else
                        Store(instruction, 1, Get(instruction.Reg));
                    return;
                case 0x89:
                    if (instruction.Mod == 3)
                        Copy(instruction.Rm, instruction.Reg, size);
                    else
                        Store(instruction, size, kinds[instruction.Reg] == Constant ? values[instruction.Reg] : null);
                    return;
                case 0x8A:
                    ClearByte(instruction, instruction.Reg);
                    return;
                case 0x8B:
                    if (instruction.Mod == 3)
                        Copy(instruction.Reg, instruction.Rm, size);
                    else if (Load(instruction, size) is { } loaded)
                        Set(instruction.Reg, loaded, size);
                    else
                        Clear(instruction.Reg);
                    return;
                case 0x8D:
                    if (instruction.RipRelative)
                        Set(instruction.Reg, (ulong)(next + instruction.Displacement), size);
                    else if (size == 8 && StackOffset(instruction) is { } address && instruction.Reg != Rsp)
                    {
                        kinds[instruction.Reg] = StackAddress;
                        values[instruction.Reg] = (ulong)address;
                    }
                    else
                        Clear(instruction.Reg);
                    return;
                case >= 0xB0 and <= 0xB7:
                    ClearByte(instruction, (op & 7) | ((instruction.Rex & 1) << 3));
                    return;
                case >= 0xB8 and <= 0xBF:
                    Set((op & 7) | ((instruction.Rex & 1) << 3), (ulong)instruction.Immediate, size);
                    return;
                case 0xC6:
                    if (instruction.Mod == 3)
                        ClearByte(instruction, instruction.Rm);
                    else
                        Store(instruction, 1, (ulong)instruction.Immediate);
                    return;
                case 0xC7:
                    if (instruction.Mod == 3)
                        Set(instruction.Rm, (ulong)instruction.Immediate, size);
                    else
                        Store(instruction, size, (ulong)instruction.Immediate);
                    return;
                case 0xE8:
                    foreach (int register in Volatile)
                        kinds[register] = Unknown;
                    return;
                case 0xF6 or 0xF7:
                    if ((instruction.Reg & 7) >= 4)
                    {
                        Clear(0);
                        Clear(2);
                    }
                    else if ((instruction.Reg & 7) >= 2)
                        ClearDestination(instruction, op == 0xF6 ? 1 : size);
                    return;
                case 0xFE or 0xFF:
                    switch (instruction.Reg & 7)
                    {
                        case 0 or 1:
                            ClearDestination(instruction, op == 0xFE ? 1 : size);
                            break;
                        case 2 or 3:
                            foreach (int register in Volatile)
                                kinds[register] = Unknown;
                            break;
                        case 6:
                            StackPointer -= 8;
                            break;
                    }
                    return;
                case 0xC0 or 0xC1 or (>= 0xD0 and <= 0xD3):
                    ClearDestination(instruction, (op & 1) == 0 ? 1 : size);
                    return;
                case 0x63 or 0x69 or 0x6B:
                    Clear(instruction.Reg);
                    return;
                case 0x86 or 0x87:
                    Clear(instruction.Reg);
                    ClearDestination(instruction, op == 0x86 ? 1 : size);
                    return;
                case >= 0x91 and <= 0x97:
                    Clear(0);
                    Clear((op & 7) | ((instruction.Rex & 1) << 3));
                    return;
                case 0x98 or 0x99:
                    Clear(op == 0x98 ? 0 : 2);
                    return;
                default:
                    if (instruction.HasModRm)
                    {
                        Clear(instruction.Reg);
                        ClearDestination(instruction, size);
                    }
                    else
                        foreach (int register in new[] { 0, 1, 2, 6, 7 })
                            Clear(register);
                    return;
            }
        }

        void ExecuteExtended(in X64Instruction instruction)
        {
            byte op = instruction.Opcode;
            if (instruction.Map == 1 && !instruction.Vex)
            {
                switch (op)
                {
                    case (>= 0x80 and <= 0x8F) or 0x1F or 0x0B or 0x18 or 0x0D:
                        return;
                    case (>= 0x40 and <= 0x4F) or 0xAF or 0xB6 or 0xB7 or 0xBE or 0xBF or 0xBC or 0xBD or 0xB8 or 0x2C or 0x2D or 0x50 or 0xD7:
                        Clear(instruction.Reg);
                        return;
                    case >= 0x90 and <= 0x9F:
                        ClearDestination(instruction, 1);
                        return;
                    case 0xA2:
                        for (int register = 0; register < 4; register++)
                            Clear(register);
                        return;
                    case 0x31:
                        Clear(0);
                        Clear(2);
                        return;
                    case >= 0xC8 and <= 0xCF:
                        Clear((op & 7) | ((instruction.Rex & 1) << 3));
                        return;
                    case 0xB0 or 0xB1 or 0xC0 or 0xC1:
                        Clear(0);
                        Clear(instruction.Reg);
                        ClearDestination(instruction, instruction.OperandSize);
                        return;
                    case 0xA3 or 0xAB or 0xB3 or 0xBB or 0xBA or 0xA4 or 0xA5 or 0xAC or 0xAD:
                        if (op != 0xA3 && !(op == 0xBA && (instruction.Reg & 7) == 4))
                            ClearDestination(instruction, instruction.OperandSize);
                        return;
                }
            }
            if (instruction.Map == 1 && op is 0x7E && instruction.MandatoryPrefix == 0x66 && instruction.Mod == 3)
            {
                Clear(instruction.Rm);
                return;
            }
            if (instruction.Map == 1 && op is 0x50 or 0xD7 or 0x2C or 0x2D)
            {
                Clear(instruction.Reg);
                return;
            }
            if (instruction.Map == 3 && op is >= 0x14 and <= 0x17 && instruction.Mod == 3)
            {
                Clear(instruction.Rm);
                return;
            }
            // SSE and AVX stores to the stack.
            bool store = instruction.Map switch
            {
                1 => op is 0x11 or 0x13 or 0x17 or 0x29 or 0x2B or 0x7F or 0xD6 or 0xE7 or 0xC3 ||
                    (op == 0x7E && instruction.MandatoryPrefix != 0xF3),
                3 => op is (>= 0x14 and <= 0x17) or 0x19 or 0x1D or 0x39,
                _ => false,
            };
            if (store && instruction.HasMemory)
                Store(instruction, 32, null);
        }
    }

    /// <summary>The parts of a PE32+ image the search reads: its sections and the exception directory.</summary>
    sealed class PortableExecutable
    {
        public sealed record Section(uint VirtualAddress, uint VirtualSize, uint RawOffset, uint RawSize, uint Characteristics);

        readonly List<Section> sections = [];
        uint exceptionRva, exceptionSize;

        /// <summary>The section holding the code: executable, and the largest such.</summary>
        public Section? CodeSection => sections.Where(section => (section.Characteristics & 0x20000020) != 0).MaxBy(section => section.RawSize);

        public static PortableExecutable? TryRead(FileStream input)
        {
            var header = new byte[4096];
            input.Position = 0;
            if (input.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) < 0x200 ||
                BinaryPrimitives.ReadUInt16LittleEndian(header) != 0x5A4D)
                return null;
            int pe = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(0x3C));
            if (pe <= 0 || pe > header.Length - 0x108 || BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(pe)) != 0x4550 ||
                BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(pe + 4)) != 0x8664)
                return null;
            int sectionCount = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(pe + 6));
            int optionalSize = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(pe + 20));
            int optional = pe + 24;
            if (BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(optional)) != 0x20B || optionalSize < 112 + 4 * 8)
                return null;
            var image = new PortableExecutable
            {
                exceptionRva = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(optional + 112 + 3 * 8)),
                exceptionSize = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(optional + 112 + 3 * 8 + 4)),
            };
            int table = optional + optionalSize;
            if (table + sectionCount * 40 > header.Length)
                return null;
            for (int i = 0; i < sectionCount; i++)
            {
                var entry = header.AsSpan(table + i * 40, 40);
                image.sections.Add(new Section(BinaryPrimitives.ReadUInt32LittleEndian(entry[12..]), BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]),
                    BinaryPrimitives.ReadUInt32LittleEndian(entry[20..]), BinaryPrimitives.ReadUInt32LittleEndian(entry[16..]),
                    BinaryPrimitives.ReadUInt32LittleEndian(entry[36..])));
            }
            return image;
        }

        /// <summary>Reads <paramref name="length"/> bytes at an address; null when they are not all in one section's file data.</summary>
        public byte[]? Read(FileStream input, uint rva, int length)
        {
            var section = sections.FirstOrDefault(section => rva >= section.VirtualAddress && rva - section.VirtualAddress < section.RawSize);
            if (section == null || rva - section.VirtualAddress + (ulong)length > section.RawSize)
                return null;
            var data = new byte[length];
            input.Position = section.RawOffset + (rva - section.VirtualAddress);
            input.ReadExactly(data);
            return data;
        }

        /// <summary>The functions the exception directory lists, as begin and end addresses sorted by begin.</summary>
        public (uint Begin, uint End)[] ReadFunctions(FileStream input)
        {
            var data = Read(input, exceptionRva, (int)exceptionSize) ?? [];
            var functions = new (uint, uint)[data.Length / 12];
            for (int i = 0; i < functions.Length; i++)
                functions[i] = (BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(i * 12)), BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(i * 12 + 4)));
            Array.Sort(functions);
            return functions;
        }

        /// <param name="window">The bytes read.</param>
        /// <param name="rva">The address of the first.</param>
        /// <param name="owned">How many of them start a match in this window; the rest complete those.</param>
        public delegate void WindowAction(ReadOnlySpan<byte> window, uint rva, int owned);

        /// <summary>
        /// Reads a section's file data in chunks. Each window starts where the previous one's owned bytes stopped and
        /// carries up to <paramref name="overlap"/> bytes more, so a match that starts in it is whole.
        /// </summary>
        public void Scan(FileStream input, Section section, int overlap, CancellationToken cancellation, WindowAction action)
        {
            const int chunk = 8 * 1024 * 1024;
            var buffer = new byte[chunk + overlap];
            uint size = Math.Min(section.RawSize, section.VirtualSize);
            for (uint start = 0; start < size; start += chunk)
            {
                cancellation.ThrowIfCancellationRequested();
                int length = (int)Math.Min((uint)buffer.Length, size - start);
                input.Position = section.RawOffset + start;
                input.ReadExactly(buffer, 0, length);
                action(buffer.AsSpan(0, length), section.VirtualAddress + start, (int)Math.Min(chunk, size - start));
            }
        }
    }
}
