using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>One instruction (or, with no offset, one switch case) of a script's code as a list row.</summary>
/// <param name="Target">The code offset a jump, a local call or a case leads to.</param>
public sealed record Gta6ScriptAsmRow(int? Offset, string Opcode, string Operands, int? Target);

/// <summary>
/// Writes a GTA VI script as text: the header (name, hashes, sizes, imports, entry points), its types and methods,
/// then the code disassembled with labels for jump and switch targets and a separator before each function.
/// </summary>
public static class Gta6ScriptListing
{
    /// <summary>Instructions shown by default: the largest scripts hold millions, too many for a text view.</summary>
    public const int DefaultInstructionLimit = 400_000;

    public static string Write(Gta6Script script, Gta6ScriptNames? names = null, int instructionLimit = DefaultInstructionLimit)
    {
        var text = new StringBuilder();
        WriteHeader(text, script, names);
        WriteCode(text, script, names, instructionLimit);
        return text.ToString();
    }

    /// <summary>The header part only, for the preview pane.</summary>
    public static string Summary(Gta6Script script, Gta6ScriptNames? names = null)
    {
        var text = new StringBuilder();
        WriteHeader(text, script, names, typeLimit: 0);
        return text.ToString();
    }

    /// <summary>The code as one row per instruction (and per switch case), for a list view: offset, mnemonic, operands
    /// with their comment, and where a jump, call or case leads within the module.</summary>
    public static IReadOnlyList<Gta6ScriptAsmRow> Rows(Gta6Script script, Gta6ScriptNames? names = null, int instructionLimit = DefaultInstructionLimit)
    {
        var inv = CultureInfo.InvariantCulture;
        var instructions = script.Disassemble(out _);
        var rows = new List<Gta6ScriptAsmRow>(Math.Min(instructions.Count, instructionLimit));
        Span<byte> operands = stackalloc byte[16];
        var text = new StringBuilder();
        var none = new HashSet<int>();
        foreach (var instruction in instructions.Take(instructionLimit))
        {
            var ops = operands[..(instruction.Length - 2)];
            script.ReadOperands(instruction, ops);
            var format = Gta6ScriptOpcodes.Operands(instruction.Opcode);
            int? target = null;
            if (format is Gta6ScriptOperands.Rel8 or Gta6ScriptOperands.Rel32)
                target = Gta6Script.BranchTarget(instruction, ops);
            else if (format is Gta6ScriptOperands.Call32 or Gta6ScriptOperands.Call16 or Gta6ScriptOperands.Function && ops[0] == 0)
                target = format == Gta6ScriptOperands.Call16 ? BinaryPrimitives.ReadUInt16LittleEndian(ops[1..]) : (int)BinaryPrimitives.ReadUInt32LittleEndian(ops[1..]);
            if (format == Gta6ScriptOperands.Switch)
            {
                var targets = script.SwitchTargets(instruction, ops);
                rows.Add(new Gta6ScriptAsmRow(instruction.Offset, Gta6ScriptOpcodes.Name(instruction.Opcode),
                    targets.Length.ToString(inv) + " cases", null));
                for (int i = 0; i < targets.Length; i++)
                    rows.Add(new Gta6ScriptAsmRow(null, "case", i.ToString(inv) + ": " + Label(targets[i]), targets[i]));
                continue;
            }
            text.Clear();
            string? comment = AppendOperands(text, script, names, instruction, ops, none);
            string parameters = text.ToString().TrimStart();
            if (comment != null)
                parameters += "   ; " + comment;
            rows.Add(new Gta6ScriptAsmRow(instruction.Offset, Gta6ScriptOpcodes.Name(instruction.Opcode), parameters, target));
        }
        return rows;
    }

    public static string ModuleName(Gta6Script script, uint hash, Gta6ScriptNames? names) =>
        names?.Module(hash) is { } name ? name : Hex(hash);

    static void WriteHeader(StringBuilder text, Gta6Script script, Gta6ScriptNames? names, int typeLimit = int.MaxValue)
    {
        var inv = CultureInfo.InvariantCulture;
        string Count(int value) => value.ToString("N0", inv);
        text.Append("; GTA VI compiled script (zscript, format ").Append(Gta6Script.FormatVersion.ToString(inv)).Append(")\n");
        text.Append("; Name           ").Append(names?.Module(script.NameHash) ?? "(unknown)").Append("  joaat ").Append(Hex(script.NameHash)).Append('\n');
        text.Append("; Content hash   ").Append(Hex(script.ContentHash)).Append('\n');
        text.Append("; Module key     ").Append(Hex(script.ModuleKey)).Append('\n');
        text.Append("; Code           ").Append(Count(script.CodeSize)).Append(" bytes at 0x").Append(script.CodeFileOffset.ToString("X", inv)).Append('\n');
        text.Append("; Data           ").Append(Count(script.DataSize)).Append(" bytes at 0x").Append(script.DataFileOffset.ToString("X", inv)).Append('\n');
        text.Append("; Types          ").Append(Count(script.Types.Count)).Append('\n');
        text.Append("; Methods        ").Append(Count(script.Methods.Count)).Append(" records, ")
            .Append(Count(script.Methods.Count(m => m.IsNative))).Append(" supplied by the engine\n");
        text.Append("; Fields         ").Append(Count(script.FieldCount)).Append('\n');
        text.Append("; Other tables   +0x38: ").Append(Count(script.Table38Count)).Append(", +0x68: ").Append(Count(script.Table68Count))
            .Append(", encrypted +0xA8/+0xB0: ").Append(Count(script.EncryptedTableCount)).Append('\n');
        if (script.InitializerOffset >= 0)
            text.Append("; Initializer    ").Append(Label(script.InitializerOffset)).Append('\n');
        if (script.SecondInitializerOffset >= 0)
            text.Append("; Initializer 2  ").Append(Label(script.SecondInitializerOffset)).Append('\n');

        text.Append(";\n; Imports (").Append(script.Imports.Count.ToString(inv)).Append(")\n");
        foreach (var import in script.Imports)
        {
            text.Append(";   [").Append(import.Index.ToString(inv)).Append("] ");
            text.Append((import.Index == 0 ? "(this script)" : ModuleName(script, import.NameHash, names)).PadRight(40));
            text.Append(" types ").Append(import.FirstType.ToString(inv)).Append('-').Append(((long)import.EndType - 1).ToString(inv));
            if (import.Index != 0)
                text.Append("  content ").Append(Hex(import.ContentHash));
            text.Append('\n');
        }
        if (script.EntryPoints.Count > 0)
        {
            text.Append(";\n; Entry points\n");
            foreach (var entry in script.EntryPoints)
                text.Append(";   ").Append(Label((int)entry.CodeOffset)).Append("  ")
                    .Append(entry.NameHash == 0 ? "main" : names?.Method(entry.NameHash) ?? Hex(entry.NameHash)).Append('\n');
        }
        if (typeLimit == 0)
            return;

        text.Append(";\n; Types\n");
        foreach (var type in script.Types.Take(typeLimit))
        {
            text.Append(";   type ").Append(type.Index.ToString(inv).PadRight(6)).Append(' ').Append(type.NameHash.ToString("X16", inv))
                .Append("  base ").Append(TypeName(script, (uint)type.BaseType, names)).Append("  size ").Append(type.ValueSize.ToString(inv))
                .Append("  flags 0x").Append(type.Flags.ToString("X", inv));
            if (type.MethodCount > 0)
                text.Append("  methods ").Append(type.MethodCount.ToString(inv));
            text.Append('\n');
        }
        if (script.Methods.Count > 0)
        {
            text.Append(";\n; Methods\n");
            foreach (var method in script.Methods)
            {
                text.Append(";   ").Append(method.IsNative ? "engine    " : Label((int)method.CodeOffset)).Append("  ")
                    .Append(TypeName(script, method.Owner, names)).Append("::").Append(names?.Method(method.NameHash) ?? Hex(method.NameHash))
                    .Append("  args ").Append(method.Arguments.ToString(inv)).Append(" results ").Append(method.Results.ToString(inv)).Append('\n');
            }
        }
        text.Append('\n');
    }

    /// <summary>A built-in class by name, or a script type as <c>module:type#n</c>; 0xFFFFFFFF is no type (an interface's base).</summary>
    public static string TypeName(Gta6Script script, uint typeId, Gta6ScriptNames? names)
    {
        if (typeId == uint.MaxValue)
            return "(none)";
        if ((typeId & 0x80000000) != 0)
        {
            int index = (int)(typeId & 0x3FFF);
            return (typeId & 0x40000000) == 0 && Gta6ScriptNames.BuiltInType(index) is { } builtIn ? builtIn : "builtin#" + index.ToString(CultureInfo.InvariantCulture);
        }
        if (script.ImportOfType(typeId) is not { } import)
            return "type#" + typeId.ToString(CultureInfo.InvariantCulture);
        string module = import.Index == 0 ? "" : ModuleName(script, import.NameHash, names) + ":";
        return module + "type#" + (typeId - import.FirstType).ToString(CultureInfo.InvariantCulture);
    }

    static void WriteCode(StringBuilder text, Gta6Script script, Gta6ScriptNames? names, int instructionLimit)
    {
        var inv = CultureInfo.InvariantCulture;
        var instructions = script.Disassemble(out int error);
        Span<byte> operands = stackalloc byte[16];

        // First pass: jump and switch targets get labels; prologues, local calls, methods and entries start functions.
        var labels = new HashSet<int>();
        var functions = new HashSet<int>();
        foreach (var method in script.Methods)
            if (!method.IsNative)
                functions.Add((int)method.CodeOffset);
        foreach (var entry in script.EntryPoints)
            functions.Add((int)entry.CodeOffset);
        foreach (var instruction in instructions)
        {
            var format = Gta6ScriptOpcodes.Operands(instruction.Opcode);
            if (instruction.Opcode is 131 or 132 or 398)
                functions.Add(instruction.Offset);
            if (format is Gta6ScriptOperands.Rel8 or Gta6ScriptOperands.Rel32 or Gta6ScriptOperands.Switch or Gta6ScriptOperands.Call32
                or Gta6ScriptOperands.Call16 or Gta6ScriptOperands.Function)
            {
                var ops = operands[..(instruction.Length - 2)];
                script.ReadOperands(instruction, ops);
                if (format is Gta6ScriptOperands.Rel8 or Gta6ScriptOperands.Rel32)
                    labels.Add(Gta6Script.BranchTarget(instruction, ops));
                else if (format == Gta6ScriptOperands.Switch)
                    labels.UnionWith(script.SwitchTargets(instruction, ops));
                else if (ops[0] == 0)
                    functions.Add(format == Gta6ScriptOperands.Call16 ? BinaryPrimitives.ReadUInt16LittleEndian(ops[1..])
                        : (int)BinaryPrimitives.ReadUInt32LittleEndian(ops[1..]));
            }
        }
        var entryNames = new Dictionary<int, string>();
        foreach (var method in script.Methods)
            if (!method.IsNative)
                entryNames.TryAdd((int)method.CodeOffset, TypeName(script, method.Owner, names) + "::" + (names?.Method(method.NameHash) ?? Hex(method.NameHash)));
        foreach (var entry in script.EntryPoints)
            entryNames.TryAdd((int)entry.CodeOffset, entry.NameHash == 0 ? "main" : "entry " + (names?.Method(entry.NameHash) ?? Hex(entry.NameHash)));

        text.Append("; Code (").Append(instructions.Count.ToString("N0", inv)).Append(" instructions)\n");
        int shown = Math.Min(instructions.Count, instructionLimit);
        for (int i = 0; i < shown; i++)
        {
            var instruction = instructions[i];
            if (functions.Contains(instruction.Offset))
            {
                text.Append('\n').Append(FunctionName(instruction.Offset)).Append(':');
                if (entryNames.TryGetValue(instruction.Offset, out var described))
                    text.Append("   ; ").Append(described);
                text.Append('\n');
            }
            if (labels.Contains(instruction.Offset))
                text.Append(Label(instruction.Offset)).Append(":\n");
            var ops = operands[..(instruction.Length - 2)];
            script.ReadOperands(instruction, ops);
            int lineStart = text.Length;
            text.Append(instruction.Offset.ToString("X8", inv)).Append("  ").Append(Gta6ScriptOpcodes.Name(instruction.Opcode));
            string? comment = AppendOperands(text, script, names, instruction, ops, functions);
            if (comment != null)
            {
                int width = text.Length - lineStart;
                text.Append(' ', Math.Max(1, 48 - width)).Append("; ").Append(comment);
            }
            text.Append('\n');
        }
        if (shown < instructions.Count)
            text.Append("\n; ... ").Append((instructions.Count - shown).ToString("N0", inv)).Append(" more instructions not shown\n");
        if (error >= 0)
            text.Append("\n; ").Append(error.ToString("X8", inv)).Append("  not an instruction; the listing stops here\n");
    }

    static string? AppendOperands(StringBuilder text, Gta6Script script, Gta6ScriptNames? names, Gta6ScriptInstruction instruction,
        ReadOnlySpan<byte> ops, HashSet<int> functions)
    {
        var inv = CultureInfo.InvariantCulture;
        var format = Gta6ScriptOpcodes.Operands(instruction.Opcode);
        if (format == Gta6ScriptOperands.None)
            return null;
        text.Append(' ');
        switch (format)
        {
            case Gta6ScriptOperands.U8:
                text.Append(ops[0].ToString(inv));
                return null;
            case Gta6ScriptOperands.I8:
                text.Append(((sbyte)ops[0]).ToString(inv));
                return null;
            case Gta6ScriptOperands.U16:
                text.Append(BinaryPrimitives.ReadUInt16LittleEndian(ops).ToString(inv));
                return null;
            case Gta6ScriptOperands.U8U8:
                text.Append(ops[0].ToString(inv)).Append(", ").Append(ops[1].ToString(inv));
                return null;
            case Gta6ScriptOperands.I8I8:
                text.Append(((sbyte)ops[0]).ToString(inv)).Append(", ").Append(((sbyte)ops[1]).ToString(inv));
                return null;
            case Gta6ScriptOperands.U16U16:
                text.Append(BinaryPrimitives.ReadUInt16LittleEndian(ops).ToString(inv)).Append(", ")
                    .Append(BinaryPrimitives.ReadUInt16LittleEndian(ops[2..]).ToString(inv));
                return null;
            case Gta6ScriptOperands.I32:
            {
                int value = BinaryPrimitives.ReadInt32LittleEndian(ops);
                text.Append(value.ToString(inv));
                // Script names are pushed as joaat hashes, as the scripts that start or query other scripts do.
                if ((value < -0xFFFF || value > 0xFFFF) && names?.Module((uint)value) is { } module)
                    return "joaat(\"" + module + "\")";
                return value is < -0xFFFF or > 0xFFFF ? "0x" + ((uint)value).ToString("X8", inv) : null;
            }
            case Gta6ScriptOperands.I32I32:
                text.Append(BinaryPrimitives.ReadInt32LittleEndian(ops).ToString(inv)).Append(", ")
                    .Append(BinaryPrimitives.ReadInt32LittleEndian(ops[4..]).ToString(inv));
                return null;
            case Gta6ScriptOperands.TypeToken:
                text.Append(TypeName(script, BinaryPrimitives.ReadUInt32LittleEndian(ops), names));
                return null;
            case Gta6ScriptOperands.F32:
                text.Append(Float(BinaryPrimitives.ReadSingleLittleEndian(ops)));
                return null;
            case Gta6ScriptOperands.I64:
                text.Append("0x").Append(BinaryPrimitives.ReadUInt64LittleEndian(ops).ToString("X", inv));
                return null;
            case Gta6ScriptOperands.Vector:
                text.Append(Float(BinaryPrimitives.ReadSingleLittleEndian(ops))).Append(", ").Append(Float(BinaryPrimitives.ReadSingleLittleEndian(ops[4..])))
                    .Append(", ").Append(Float(BinaryPrimitives.ReadSingleLittleEndian(ops[8..]))).Append(", ")
                    .Append(Float(BinaryPrimitives.ReadSingleLittleEndian(ops[12..])));
                return null;
            case Gta6ScriptOperands.Vector3:
                text.Append(Float(BinaryPrimitives.ReadSingleLittleEndian(ops))).Append(", ").Append(Float(BinaryPrimitives.ReadSingleLittleEndian(ops[4..])))
                    .Append(", ").Append(Float(BinaryPrimitives.ReadSingleLittleEndian(ops[8..])));
                return null;
            case Gta6ScriptOperands.Rel8:
            case Gta6ScriptOperands.Rel32:
                text.Append(Label(Gta6Script.BranchTarget(instruction, ops)));
                return null;
            case Gta6ScriptOperands.Switch:
            {
                var targets = script.SwitchTargets(instruction, ops);
                text.Append(targets.Length.ToString(inv)).Append(" cases");
                for (int i = 0; i < targets.Length; i++)
                    text.Append("\n          case ").Append(i.ToString(inv)).Append(": ").Append(Label(targets[i]));
                return null;
            }
            case Gta6ScriptOperands.Call32:
            case Gta6ScriptOperands.Call16:
            case Gta6ScriptOperands.Function:
            {
                int offset = format == Gta6ScriptOperands.Call16 ? BinaryPrimitives.ReadUInt16LittleEndian(ops[1..])
                    : (int)BinaryPrimitives.ReadUInt32LittleEndian(ops[1..]);
                if (ops[0] == 0)
                {
                    text.Append(FunctionName(offset));
                    return null;
                }
                string module = ops[0] < script.Imports.Count ? ModuleName(script, script.Imports[ops[0]].NameHash, names) : "import#" + ops[0].ToString(inv);
                text.Append(module).Append(':').Append(FunctionName(offset));
                return null;
            }
            case Gta6ScriptOperands.Native:
            {
                string type = Gta6ScriptNames.BuiltInType(ops[1]) ?? "builtin#" + ops[1].ToString(inv);
                var method = Gta6ScriptNatives.Shared.BuiltIn(ops[1], ops[0]);
                text.Append(type).Append("::").Append(method?.Name ?? "method#" + ops[0].ToString(inv));
                return method == null ? null : "args " + method.Arguments.ToString(inv) + ", results " + method.Results.ToString(inv);
            }
            case Gta6ScriptOperands.CallCpp:
            {
                // The operand is the engine function's address relative to the executable's image base.
                uint rva = BinaryPrimitives.ReadUInt32LittleEndian(ops);
                var native = Gta6ScriptNatives.Shared.Find(rva);
                text.Append(native?.DisplayName ?? "0x" + rva.ToString("X8", inv)).Append(", ").Append(ops[4].ToString(inv)).Append(", ")
                    .Append(ops[5].ToString(inv));
                return native == null ? "engine function at +0x" + rva.ToString("X", inv) + ", args, results"
                    : native.Signature + " at +0x" + rva.ToString("X", inv);
            }
            case Gta6ScriptOperands.Enter:
                text.Append("0x").Append(ops[0].ToString("X2", inv));
                return (ops[0] >> 4).ToString(inv) + " params, " + (ops[0] & 15).ToString(inv) + " locals";
            case Gta6ScriptOperands.Virtual32:
            case Gta6ScriptOperands.Virtual32Wide:
            {
                // The declaring type and the slot in its virtual table.
                uint type = BinaryPrimitives.ReadUInt32LittleEndian(ops[1..]);
                int slot = format == Gta6ScriptOperands.Virtual32 ? ops[5] : BinaryPrimitives.ReadUInt16LittleEndian(ops[5..]);
                text.Append(TypeName(script, type, names)).Append(" slot ").Append(slot.ToString(inv)).Append(", args ").Append(ops[0].ToString(inv));
                return null;
            }
            case Gta6ScriptOperands.Virtual16:
                text.Append(TypeName(script, BinaryPrimitives.ReadUInt16LittleEndian(ops[1..]), names)).Append(" slot ").Append(ops[3].ToString(inv))
                    .Append(", args ").Append(ops[0].ToString(inv));
                return null;
            case Gta6ScriptOperands.Virtual8:
                text.Append(Gta6ScriptNames.BuiltInType(ops[1]) ?? "builtin#" + ops[1].ToString(inv)).Append(" slot ").Append(ops[2].ToString(inv))
                    .Append(", args ").Append(ops[0].ToString(inv));
                return null;
            case Gta6ScriptOperands.Method8:
            case Gta6ScriptOperands.Method16:
            {
                int slot = format == Gta6ScriptOperands.Method8 ? ops[4] : BinaryPrimitives.ReadUInt16LittleEndian(ops[4..]);
                text.Append(TypeName(script, BinaryPrimitives.ReadUInt32LittleEndian(ops), names)).Append(" slot ").Append(slot.ToString(inv));
                return null;
            }
            case Gta6ScriptOperands.Type32:
                text.Append(TypeName(script, BinaryPrimitives.ReadUInt32LittleEndian(ops), names)).Append(", ").Append(ops[4].ToString(inv));
                return null;
            case Gta6ScriptOperands.Type8:
                text.Append(Gta6ScriptNames.BuiltInType(ops[0]) ?? "builtin#" + ops[0].ToString(inv)).Append(", ").Append(ops[1].ToString(inv));
                return null;
            case Gta6ScriptOperands.Data32:
                text.Append("data+0x").Append(BinaryPrimitives.ReadUInt32LittleEndian(ops).ToString("X", inv));
                return null;
            case Gta6ScriptOperands.Global:
            {
                string module = ops[0] == 0 ? "" : (ops[0] < script.Imports.Count ? ModuleName(script, script.Imports[ops[0]].NameHash, names) : "import#" + ops[0].ToString(inv)) + ":";
                text.Append(module).Append("global+0x").Append(BinaryPrimitives.ReadUInt32LittleEndian(ops[1..]).ToString("X", inv));
                return null;
            }
            default:
                for (int i = 0; i < ops.Length; i++)
                    text.Append(i == 0 ? "" : " ").Append(ops[i].ToString("X2", inv));
                return null;
        }
    }

    static string Float(float value) => value.ToString("R", CultureInfo.InvariantCulture) + "f";
    static string Hex(uint value) => "0x" + value.ToString("X8", CultureInfo.InvariantCulture);
    static string Label(int offset) => "L_" + offset.ToString("X8", CultureInfo.InvariantCulture);
    static string FunctionName(int offset) => "func_" + offset.ToString("X8", CultureInfo.InvariantCulture);
}
