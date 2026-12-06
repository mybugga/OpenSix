using System.Buffers.Binary;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>A module this script links against: its name hash, the content hash it was built against, and the range
/// of global type ids its types take in this script.</summary>
/// <param name="Index">Position in the import table; 0 is the script itself.</param>
/// <param name="NameHash">Joaat of the module's name (the archive entry's name), 0 for the script itself.</param>
/// <param name="ContentHash">The imported module's content hash (its header word +0x114) at build time.</param>
/// <param name="FirstType">First global type id of the module's types.</param>
/// <param name="EndType">One past the last.</param>
/// <param name="Slot">A per-import offset whose use is not known (+0x0C).</param>
public sealed record Gta6ScriptImport(int Index, uint NameHash, uint ContentHash, uint FirstType, uint EndType, uint Slot);

/// <summary>A class or struct the script defines (a 136-byte class descriptor, the layout the VM uses for its built-in
/// classes too).</summary>
/// <param name="NameHash">MurmurHash3 x64 (first 64 bits, seed 0) of the full type name, as the built-in
/// <c>System.Object</c> is hashed.</param>
/// <param name="LowerNameHash">Joaat of the full type name in lower case.</param>
/// <param name="BaseType">The base type id: <c>0x80000000 | n</c> for built-in class n.</param>
/// <param name="Flags">Descriptor flags (+0x6C).</param>
/// <param name="ValueSize">Size in bytes of the type's value (+0x70); 0 for a static class.</param>
public sealed record Gta6ScriptType(int Index, ulong NameHash, uint LowerNameHash, uint TypeId, ulong BaseType, int MethodCount, uint Flags,
    ushort ValueSize);

/// <summary>A method record (32 bytes, the layout of the built-in classes' method tables).</summary>
/// <param name="NameHash">Case-sensitive joaat of the method name (<c>.ctor</c>, <c>ToString</c>, ...).</param>
/// <param name="CodeOffset">The method's code offset, or <see cref="uint.MaxValue"/> for one the engine supplies.</param>
/// <param name="Owner">The type id of the class that declares it.</param>
/// <param name="VtableSlot">Its slot in the declaring class's virtual table (+0x12), or 0xFFFF; virtual calls name a
/// method by declaring type and slot.</param>
public sealed record Gta6ScriptMethod(int Index, uint NameHash, uint CodeOffset, ushort Flags, byte Results, byte Arguments, uint ReturnType,
    uint Owner, ushort VtableSlot = ushort.MaxValue)
{
    public bool IsNative => CodeOffset == uint.MaxValue;
}

/// <summary>An entry of the table at header +0x100: a code offset the engine starts, and its name hash (0 for the
/// script's main entry).</summary>
public sealed record Gta6ScriptEntryPoint(uint NameHash, uint CodeOffset, uint Flags);

/// <summary>One decoded instruction: its offset in the code, opcode, and length.</summary>
public readonly record struct Gta6ScriptInstruction(int Offset, int Opcode, int Length);

/// <summary>
/// A GTA VI compiled script (<c>.zscript</c>, RPF9 resource type 89), read from its inflated system section. A script
/// is a module of a typed, object-oriented stack VM: compiled C#-like code with classes, methods, imports of other
/// modules and engine methods bound by hash. Pointers inside the resource are <c>0x50000000 | offset</c>.
/// </summary>
public sealed class Gta6Script
{
    /// <summary>The header's format word (+0x18).</summary>
    public const uint FormatVersion = 0x6F;
    /// <summary>The 64-bit constant after it (+0x1C), the same in every script.</summary>
    public const ulong FormatHash = 0x5936CAB2EADBCE67;

    const int HeaderSize = 0x180;

    readonly byte[] data;
    readonly int codeOffset;
    readonly int dataOffset;
    readonly int typeTable;
    readonly List<int> pointerTargets = [];

    public uint NameHash { get; }
    /// <summary>Hash of the script's contents (+0x114); importing scripts record it for each module they link against.</summary>
    public uint ContentHash { get; }
    /// <summary>A per-script word (+0x24) that keys the native-call base of <c>callcpp</c>.</summary>
    public uint ModuleKey { get; }
    public int CodeSize { get; }
    public int DataSize { get; }
    public IReadOnlyList<Gta6ScriptType> Types { get; }
    public IReadOnlyList<Gta6ScriptMethod> Methods { get; }
    public IReadOnlyList<Gta6ScriptImport> Imports { get; }
    public IReadOnlyList<Gta6ScriptEntryPoint> EntryPoints { get; }
    /// <summary>Records of the table at +0x38 (16 bytes each).</summary>
    public int Table38Count { get; }
    /// <summary>Records of the table at +0x48 (16 bytes each: name hash, type id, offset; fields, apparently).</summary>
    public int FieldCount { get; }
    /// <summary>Records of the table at +0x68 (24 bytes each).</summary>
    public int Table68Count { get; }
    /// <summary>Entries of the two encrypted tables at +0xA8 (8 bytes each) and +0xB0 (4 bytes each).</summary>
    public int EncryptedTableCount { get; }
    /// <summary>Code offsets at +0xBC and +0xC0, or -1 (an initializer, by their place near the end of the code).</summary>
    public int InitializerOffset { get; }
    public int SecondInitializerOffset { get; }

    public ReadOnlySpan<byte> Code => data.AsSpan(codeOffset, CodeSize);
    public ReadOnlySpan<byte> DataSection => data.AsSpan(dataOffset, DataSize);
    public int CodeFileOffset => codeOffset;
    public int DataFileOffset => dataOffset;

    Gta6Script(byte[] data)
    {
        this.data = data;
        for (int at = 0; at < HeaderSize; at += 8)
            if (U64(at) is var value && value >> 28 == 5 && (long)(value & 0x0FFFFFFF) < data.Length)
                pointerTargets.Add((int)(value & 0x0FFFFFFF));
        pointerTargets.Sort();

        NameHash = U32(0x10);
        ModuleKey = U32(0x24);
        ContentHash = U32(0x114);
        codeOffset = Pointer(0xE8);
        dataOffset = Pointer(0xF0, optional: true);
        CodeSize = (int)U32(0xF8);
        DataSize = (int)U32(0xFC);
        if (codeOffset < 0 || CodeSize < 0 || codeOffset > data.Length - CodeSize)
            throw new InvalidDataException("The GTA VI script's code lies outside it.");
        if (dataOffset < 0)
            dataOffset = 0;
        if (DataSize < 0 || dataOffset > data.Length - DataSize)
            throw new InvalidDataException("The GTA VI script's data lies outside it.");
        InitializerOffset = (int)U32(0xBC);
        SecondInitializerOffset = (int)U32(0xC0);
        Table38Count = (int)U32(0x38);
        FieldCount = (int)U32(0x48);
        Table68Count = (int)U32(0x68);
        EncryptedTableCount = (int)U32(0xB8);

        var types = new List<Gta6ScriptType>();
        int typeCount = (int)U32(0x28);
        typeTable = Pointer(0x30, optional: true);
        Check(typeTable, typeCount, 136);
        for (int i = 0; i < typeCount; i++)
        {
            int at = typeTable + 136 * i;
            types.Add(new Gta6ScriptType(i, U64(at + 16), U32(at + 24), U32(at + 28), U64(at + 32), (int)U32(at + 48), U32(at + 108),
                U16(at + 112)));
        }
        Types = types;

        var methods = new List<Gta6ScriptMethod>();
        int methodCount = (int)U32(0x58);
        int methodTable = Pointer(0x60, optional: true);
        Check(methodTable, methodCount, 32);
        for (int i = 0; i < methodCount; i++)
        {
            int at = methodTable + 32 * i;
            methods.Add(new Gta6ScriptMethod(i, U32(at), U32(at + 4), U16(at + 16), data[at + 20], data[at + 21], U32(at + 24), U32(at + 28),
                U16(at + 18)));
        }
        Methods = methods;

        var imports = new List<Gta6ScriptImport>();
        int importCount = (int)U32(0x144);
        int importTable = Pointer(0x148, optional: true);
        Check(importTable, importCount, 24);
        for (int i = 0; i < importCount; i++)
        {
            int at = importTable + 24 * i;
            // The first entry stands for the script itself and is all zero; its types come first.
            imports.Add(i == 0
                ? new Gta6ScriptImport(0, NameHash, ContentHash, 0, (uint)typeCount, 0)
                : new Gta6ScriptImport(i, U32(at + 8), U32(at), U32(at + 16), U32(at + 20), U32(at + 12)));
        }
        Imports = imports;

        var entries = new List<Gta6ScriptEntryPoint>();
        int entryTable = Pointer(0x100, optional: true);
        if (entryTable > 0)
        {
            int end = RegionEnd(entryTable);
            for (int at = entryTable; at + 12 <= end; at += 12)
            {
                uint hash = U32(at), offset = U32(at + 4), flags = U32(at + 8);
                if (hash == 0 && offset == 0 && flags == 0)
                    break;
                entries.Add(new Gta6ScriptEntryPoint(hash, offset, flags));
            }
        }
        EntryPoints = entries;
    }

    /// <summary>True for data that starts with a GTA VI script header.</summary>
    public static bool HasSignature(ReadOnlySpan<byte> data) =>
        data.Length >= HeaderSize && BinaryPrimitives.ReadUInt32LittleEndian(data[0x18..]) == FormatVersion &&
        BinaryPrimitives.ReadUInt64LittleEndian(data[0x1C..]) == FormatHash;

    /// <summary>Reads a script from its inflated resource data.</summary>
    public static Gta6Script Load(byte[] data)
    {
        if (!HasSignature(data))
            throw new InvalidDataException("This is not a GTA VI compiled script.");
        return new Gta6Script(data);
    }

    /// <summary>
    /// Decodes the code from start to end. Stops at the first word that is no instruction, or an instruction that runs
    /// past the end; <paramref name="error"/> then gives its offset.
    /// </summary>
    public List<Gta6ScriptInstruction> Disassemble(out int error)
    {
        var code = Code;
        var result = new List<Gta6ScriptInstruction>(code.Length / 3);
        int pc = 0;
        error = -1;
        while (pc < code.Length)
        {
            if (pc + 2 > code.Length)
            {
                error = pc;
                break;
            }
            int opcode = Gta6ScriptOpcodes.Decode(BinaryPrimitives.ReadUInt16LittleEndian(code[pc..]));
            if (opcode >= Gta6ScriptOpcodes.Count || pc + Gta6ScriptOpcodes.Length(opcode) > code.Length)
            {
                error = pc;
                break;
            }
            int length = Gta6ScriptOpcodes.Length(opcode);
            result.Add(new Gta6ScriptInstruction(pc, opcode, length));
            pc += length;
        }
        return result;
    }

    /// <summary>The instruction's decoded operand bytes.</summary>
    public void ReadOperands(Gta6ScriptInstruction instruction, Span<byte> operands) =>
        Gta6ScriptOpcodes.DecodeOperands(Code.Slice(instruction.Offset + 2, instruction.Length - 2), operands);

    /// <summary>The target of a relative jump: its offset counts from the instruction's operand bytes.</summary>
    public static int BranchTarget(Gta6ScriptInstruction instruction, ReadOnlySpan<byte> operands) =>
        instruction.Offset + 2 + (Gta6ScriptOpcodes.Operands(instruction.Opcode) == Gta6ScriptOperands.Rel8
            ? (sbyte)operands[0]
            : BinaryPrimitives.ReadInt32LittleEndian(operands));

    /// <summary>
    /// A switch's case targets: the case table is <c>count</c> signed offsets in the data section, counted from the
    /// instruction's operand bytes like a jump's; past the last case, execution falls through.
    /// </summary>
    public int[] SwitchTargets(Gta6ScriptInstruction instruction, ReadOnlySpan<byte> operands)
    {
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(operands);
        uint table = BinaryPrimitives.ReadUInt32LittleEndian(operands[4..]);
        if (table > (uint)DataSize || count > ((uint)DataSize - table) / 4)
            return [];
        var targets = new int[count];
        for (int i = 0; i < targets.Length; i++)
            targets[i] = instruction.Offset + 2 + BinaryPrimitives.ReadInt32LittleEndian(DataSection[(int)(table + 4 * i)..]);
        return targets;
    }

    /// <summary>
    /// Slot <paramref name="slot"/> of a type's virtual table (descriptor +88, slot count at +126): <c>import &lt;&lt; 32 |
    /// code offset</c> for a script function (the import index in this module's table), <c>0xFF00000000 | class &lt;&lt; 8 |
    /// method</c> for a built-in class method, or with bit 19 also set an engine method by index; null outside the table.
    /// </summary>
    public ulong? VirtualSlot(int typeIndex, int slot)
    {
        if ((uint)typeIndex >= (uint)Types.Count || slot < 0)
            return null;
        int at = typeTable + 136 * typeIndex;
        ulong table = U64(at + 88);
        if (slot >= U16(at + 126) || table >> 28 != 5 || (long)(table & 0x0FFFFFFF) + 8L * (slot + 1) > data.Length)
            return null;
        return U64((int)(table & 0x0FFFFFFF) + 8 * slot);
    }

    /// <summary>
    /// The types a type derives from or implements, with the virtual table slot their methods start at (descriptor +96,
    /// count at +128): <c>(0x80000000, 0)</c> for System.Object, an interface at the slot its methods begin.
    /// </summary>
    public IEnumerable<(uint TypeId, int Slot)> InterfaceMap(int typeIndex)
    {
        if ((uint)typeIndex >= (uint)Types.Count)
            yield break;
        int at = typeTable + 136 * typeIndex;
        ulong table = U64(at + 96);
        int count = U16(at + 128);
        if (table >> 28 != 5 || (long)(table & 0x0FFFFFFF) + 8L * count > data.Length)
            yield break;
        for (int i = 0; i < count; i++)
        {
            int entry = (int)(table & 0x0FFFFFFF) + 8 * i;
            yield return (U32(entry), (int)U32(entry + 4));
        }
    }

    /// <summary>The import that owns a global type id, or null for a built-in type or an id outside every range.</summary>
    public Gta6ScriptImport? ImportOfType(uint typeId)
    {
        if ((typeId & 0x80000000) != 0)
            return null;
        foreach (var import in Imports)
            if (typeId >= import.FirstType && typeId < import.EndType)
                return import;
        return null;
    }

    int RegionEnd(int start)
    {
        foreach (int target in pointerTargets)
            if (target > start)
                return target;
        return data.Length;
    }

    void Check(int table, int count, int size)
    {
        if (count < 0 || count > 0 && (table < 0 || (long)table + (long)count * size > data.Length))
            throw new InvalidDataException("A GTA VI script table lies outside the script.");
    }

    int Pointer(int at, bool optional = false)
    {
        ulong value = U64(at);
        if (value == 0 && optional)
            return -1;
        if (value >> 28 != 5 || (long)(value & 0x0FFFFFFF) > data.Length)
            throw new InvalidDataException($"Invalid pointer 0x{value:X} in the GTA VI script header.");
        return (int)(value & 0x0FFFFFFF);
    }

    uint U32(int at) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at));
    ushort U16(int at) => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at));
    ulong U64(int at) => BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(at));
}
