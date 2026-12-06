namespace OpenSix.Core.Formats.Gta6;

/// <summary>How an instruction's decoded operand bytes are read.</summary>
public enum Gta6ScriptOperands : byte
{
    /// <summary>Shown as the decoded bytes.</summary>
    Raw,
    None,
    U8,
    I8,
    U16,
    I32,
    F32,
    I64,
    U8U8,
    U16U16,
    I8I8,
    I32I32,
    /// <summary>A signed 8-bit offset from the operand bytes to the target.</summary>
    Rel8,
    /// <summary>A signed 32-bit offset from the operand bytes to the target.</summary>
    Rel32,
    /// <summary>u32 case count, u32 offset of the case table in the data section (s32 offsets like Rel32).</summary>
    Switch,
    /// <summary>u8 import index, u32 code offset in that module.</summary>
    Call32,
    /// <summary>u8 import index, u16 code offset in that module.</summary>
    Call16,
    /// <summary>u8 method index, u8 built-in class index.</summary>
    Native,
    /// <summary>s32 code offset from the program's native base (the executable's image base: the operand is the engine
    /// function's address relative to it), u8 argument slots, u8 result slots.</summary>
    CallCpp,
    /// <summary>A function prologue byte: parameter slots in the high nibble, local slots in the low nibble.</summary>
    Enter,
    /// <summary>u8 argument slots (the object first), u32 declaring type id, u8 slot in its virtual table.</summary>
    Virtual32,
    /// <summary>u8 argument slots, u16 declaring type id, u8 virtual table slot.</summary>
    Virtual16,
    /// <summary>u8 argument slots, u8 built-in class index, u8 virtual table slot.</summary>
    Virtual8,
    /// <summary>u8 argument slots, u32 declaring type id, u16 virtual table slot.</summary>
    Virtual32Wide,
    /// <summary>u32 type id, u8 flags.</summary>
    Type32,
    /// <summary>u8 built-in type index, u8 flags.</summary>
    Type8,
    /// <summary>u32 offset in the data section.</summary>
    Data32,
    /// <summary>u8 import index, u32 code offset: a function reference.</summary>
    Function,
    /// <summary>u32 declaring type id, u8 virtual table slot.</summary>
    Method8,
    /// <summary>u32 declaring type id, u16 virtual table slot.</summary>
    Method16,
    /// <summary>u8 import index, u32 offset in that module's globals.</summary>
    Global,
    /// <summary>A 16-byte vector of four floats.</summary>
    Vector,
    /// <summary>A u32 global type id.</summary>
    TypeToken,
    /// <summary>A 12-byte vector of three floats.</summary>
    Vector3,
}

/// <summary>
/// The GTA VI script VM's instruction set: 530 opcodes stored as <c>op × 0x843D</c> (mod 2¹⁶) and decoded by the
/// interpreter as <c>u16 × 0x3315</c>; operand bytes follow, each stored as <c>(plain × 0x65) XOR key</c>.
/// Lengths come from each handler's program-counter advance in the interpreter (game_scarlett_master.exe 1.0.2.1,
/// <c>sub_143DE2550</c>, dispatch table <c>0x146553900</c>), checked by disassembling every compiled script in the game
/// to the exact end of its code. Names follow the handlers' behaviour and are OpenSix's own; the game has none.
/// </summary>
public static class Gta6ScriptOpcodes
{
    public const int Count = 530;

    static ReadOnlySpan<byte> OperandKey => [0x85, 0x94, 0xA7, 0xB6, 0xC1, 0xD0, 0xE3, 0xF2, 0x0D, 0x1C, 0x2F, 0x3E, 0x49, 0x58, 0x6B, 0x7A];

    /// <summary>Instruction lengths in bytes, opcode included.</summary>
    static ReadOnlySpan<byte> Lengths =>
    [
        2, 3, 2, 2, 2, 2, 2, 4, 4, 3, 4, 3, 3, 2, 2, 2, 2, 2, 2, 2, 4, 4, 3, 3, 2, 2, 2, 2, 2, 2, 2, 4,
        3, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 3, 6, 6, 10, 6, 18, 3, 6, 2, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3,
        4, 3, 3, 3, 3, 3, 3, 3, 4, 4, 4, 4, 4, 4, 4, 5, 3, 3, 3, 3, 3, 3, 3, 3, 4, 3, 4, 4, 4, 4, 4, 4,
        5, 4, 3, 3, 3, 3, 3, 3, 4, 4, 4, 3, 3, 3, 3, 3, 4, 3, 3, 3, 3, 3, 4, 4, 4, 4, 4, 4, 4, 5, 7, 7,
        2, 3, 3, 3, 4, 7, 5, 8, 6, 5, 4, 8, 6, 7, 4, 3, 2, 2, 3, 3, 2, 3, 6, 7, 2, 6, 2, 2, 6, 3, 10, 6,
        3, 6, 6, 3, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6,
        6, 6, 6, 6, 6, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2,
        2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 4, 10, 18, 2, 2, 2, 2, 2, 2, 4, 2, 2, 2, 2, 2, 3, 2, 2, 2, 2, 2, 2,
        2, 2, 2, 3, 3, 3, 3, 3, 3, 2, 3, 3, 3, 3, 3, 3, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2,
        2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2,
        2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2,
        2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 4, 4, 4, 3, 6, 2, 4, 7, 6, 3, 4, 4, 6, 2, 2, 2, 2,
        2, 2, 2, 2, 2, 2, 2, 2, 3, 4, 6, 4, 4, 6, 6, 9, 8, 4, 5, 4, 4, 4, 4, 4, 4, 6, 4, 6, 6, 6, 6, 6,
        6, 8, 4, 4, 4, 4, 4, 4, 6, 4, 7, 7, 7, 7, 7, 7, 9, 7, 4, 4, 4, 4, 4, 6, 4, 4, 4, 4, 4, 6, 7, 7,
        7, 7, 9, 7, 7, 7, 7, 7, 7, 9, 7, 9, 2, 6, 6, 6, 6, 4, 4, 2, 3, 2, 3, 3, 3, 2, 2, 2, 2, 2, 2, 2,
        2, 2, 2, 2, 2, 2, 2, 2, 2, 14, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 7, 7, 4, 7, 18, 2, 7, 7, 8, 8, 4,
        4, 4, 4, 2, 6, 8, 7, 7, 6, 2, 6, 6, 2, 2, 2, 6, 6, 7,
    ];

    static readonly string[] Names = BuildNames();
    static readonly Gta6ScriptOperands[] Formats = BuildFormats();

    /// <summary>The opcode a stored 16-bit word encodes; 530 or more is not an instruction.</summary>
    public static int Decode(ushort stored) => (ushort)(stored * 0x3315);

    /// <summary>The 16-bit word that stores <paramref name="opcode"/>.</summary>
    public static ushort Encode(int opcode) => (ushort)(opcode * 0x843D);

    public static int Length(int opcode) => Lengths[opcode];

    public static string Name(int opcode) => Names[opcode];

    public static Gta6ScriptOperands Operands(int opcode) => Formats[opcode];

    /// <summary>Decodes an instruction's operand bytes: <c>((stored XOR key[i]) × 0x6D) &amp; 0xFF</c>.</summary>
    public static void DecodeOperands(ReadOnlySpan<byte> stored, Span<byte> plain)
    {
        for (int i = 0; i < stored.Length; i++)
            plain[i] = (byte)((stored[i] ^ OperandKey[i]) * 0x6D);
    }

    /// <summary>True for a relative jump, conditional or not.</summary>
    public static bool IsBranch(int opcode) => Formats[opcode] is Gta6ScriptOperands.Rel8 or Gta6ScriptOperands.Rel32;

    /// <summary>Returns, and jumps that never fall through.</summary>
    public static bool EndsBlock(int opcode) => opcode is 144 or 145 or 146 or 156 or 157 or 158 or 505;

    static string[] BuildNames()
    {
        var names = new string[Count];
        for (int i = 0; i < Count; i++)
            names[i] = $"op_{i}";
        void Set(int op, string name) => names[op] = name;
        void Run(int first, params string[] run)
        {
            for (int i = 0; i < run.Length; i++)
                names[first + i] = run[i];
        }

        foreach (int op in new[] { 0, 349, 352, 515, 521, 525, 526 })
            Set(op, "nop");
        Run(1, "ldarg", "ldarg.0", "ldarg.1", "ldarg.2", "ldarg.3", "ldarg.4", "ldargs", "ldarg.x", "starg", "stargs", "ldarga");
        Run(12, "ldloc", "ldloc.0", "ldloc.1", "ldloc.2", "ldloc.3", "ldloc.4", "ldloc.5", "ldloc.6", "ldlocs", "ldloc.x", "ldloca");
        Run(23, "stloc", "stloc.0", "stloc.1", "stloc.2", "stloc.3", "stloc.4", "stloc.5", "stloc.6", "stlocs", "stloc.x");
        for (int i = 0; i <= 9; i++)
            Set(33 + i, $"ldc.i4.{i}");
        Run(43, "ldc.i4.m1", "ldc.r4.1", "ldc.i4.s", "ldc.i4", "ldtoken", "ldc.i8", "ldc.3b", "ldc.v", "ldc.bit", "ldsdata", "dup", "dupn", "pick");
        Run(56, "ldfld.i1", "ldfld.u1", "ldfld.i2", "ldfld.u2", "ldfld.i4", "ldthis.i4", "ldfld.i8", "ldthis.i8", "ldfld.x", "ldflda");
        Run(66, "ldfld24.i1", "ldfld24.u1", "ldfld24.i2", "ldfld24.u2", "ldfld24.i4", "ldfld24.i8");
        Run(85, "ldthisraw.i4", "ldraw.i8", "ldthisraw.i8", "op_88", "addptr.s");
        for (int i = 90; i <= 97; i++)
            Set(i, $"ldsfld.imp.{i - 90}");
        Run(98, "ldconst", "stfld.1", "stfld.2", "stfld.4", "stfld.8", "stfld.x", "stfld.blk", "stfld.x2", "stfld.x3");
        Run(107, "stfld24.1", "stfld24.2", "stfld24.4", "stfld24.8", "stfld24.x", "stfld24.y");
        Run(113, "stfldraw.1", "stfldraw.2", "stfldraw.4", "stfldraw.8", "stfldraw.x", "stfldraw.y", "stfld.multi", "stfld.multi2");
        for (int i = 121; i <= 125; i++)
            Set(i, $"stsfld.imp.{i - 121}");
        Run(126, "ldftn", "ldvirtftn", "pop", "popn", "popkeep", "enter", "enter.w", "call", "call.s", "callvirt", "callvirt.s", "callvirt.b",
            "callnative", "callcpp", "calli", "isinst", "isinst.b", "op_143", "ret", "ret.1", "ret.n", "newarr.b", "op_148", "box.b", "box",
            "box.x", "newobj.b46", "newobj", "castclass", "castclass.x", "br", "br.s", "switch");
        Run(159, "brfalse", "brfalse.s", "brfalse.i8", "brtrue", "brtrue.s", "brtrue.i8");
        string[] types = ["i4", "i8", "r4", "r8"];
        for (int i = 0; i < 4; i++)
        {
            Set(165 + i, "beq." + types[i]);
            Set(169 + i, "bne." + types[i]);
        }
        string[] ordered = ["i4", "un.i4", "i8", "un.i8", "r4", "r8"];
        string[] branches = ["bgt", "bge", "blt", "ble"];
        for (int b = 0; b < 4; b++)
            for (int i = 0; i < 6; i++)
                Set(173 + b * 6 + i, branches[b] + "." + ordered[i]);
        Run(197, "ceqz.i4", "ceqz.i8", "cnez.i4", "cnez.i8", "ceq.i4", "ceq.i8", "ceq.r4", "ceq.r8");
        string[] compares = ["cgt", "clt"];
        for (int c = 0; c < 2; c++)
            for (int i = 0; i < 6; i++)
                Set(205 + c * 6 + i, compares[c] + "." + ordered[i]);
        Run(217, "cne.i4", "cne.i8", "cne.r4", "cne.r8");
        string[] compares2 = ["cge", "cle"];
        for (int c = 0; c < 2; c++)
            for (int i = 0; i < 6; i++)
                Set(221 + c * 6 + i, compares2[c] + "." + ordered[i]);
        Run(233, "select", "select.i1", "select.i4", "op_236");
        Run(237, "ldind.i1", "ldind.u1", "ldind.i2", "ldind.u2", "ldind.u4", "ldind.i8", "op_243", "stind.1", "stind.2", "stind.4", "stind.8",
            "stind.ref", "ldind.n");
        for (int i = 0; i < 4; i++)
        {
            Set(250 + i, "add." + types[i]);
            Set(254 + i, "sub." + types[i]);
            Set(272 + i, "mul." + types[i]);
        }
        Run(258, "inc", "incarg", "incloc", "incfld", "incfldraw", "incarg.i8", "incloc.i8", "dec", "decarg", "decloc", "decfld", "decfldraw",
            "decarg.i8", "decloc.i8");
        Run(276, "div.i4", "div.un.i4", "div.i8", "div.un.i8", "div.r4", "div.r8", "rem.i4", "rem.un.i4", "rem.i8", "rem.un.i8", "rem.r4", "rem.r8",
            "and.i4", "and.i8", "or.i4", "or.i8", "xor.i4", "xor.i8", "not.i4", "not.i8", "shl.i4", "shl.i8", "shr.i4", "shr.un.i4", "shr.i8",
            "shr.un.i8", "neg.i4", "neg.i8", "neg.r4", "neg.r8", "abs.i4", "abs.i8", "abs.r4", "sqrt.r4");
        for (int i = 310; i <= 320; i++)
            Set(i, $"fmath.{i - 310}");
        Run(321, "max.i4", "max.un.i4", "max.i8", "max.un.i8", "max.r4", "min.i4", "min.un.i4", "min.i8", "min.un.i8", "min.r4", "round.r4",
            "floor.r4", "ceil.r4", "clamp.i4", "clamp.i8", "clamp.r4", "op_337", "sign.i4", "sign.i8", "sign.r4");
        Run(341, "conv.i1.i4", "conv.u1.i4", "conv.i2.i4", "conv.u2.i4", "conv.i1.i8", "conv.u1.i8", "conv.i2.i8", "conv.u2.i8");
        Run(350, "conv.i4.r4", "conv.i4.r8");
        Run(353, "conv.i8.i4", "conv.i8.r4", "conv.i8.r8", "conv.i8.u4", "conv.r4.i4", "conv.r4.u4", "conv.r4.i8", "conv.r4.u8", "conv.r4.r8",
            "conv.r8.i4", "conv.r8.u4", "conv.r8.i8", "conv.r8.u8", "conv.r8.r4", "callnative.w", "op_368", "callnative.w2", "unbox.b", "unbox",
            "unbox.ptr", "box.1", "box.2", "box.3", "box.4", "initblk", "cpblk", "newarr", "arrinit", "ldlen");
        for (int i = 382; i <= 387; i++)
            Set(i, $"ldelem.{i - 382}");
        for (int i = 388; i <= 392; i++)
            Set(i, $"stelem.{i - 388}");
        Run(393, "ldloc.w", "ldlocs.w", "ldloca.w", "stloc.w", "stlocs.w", "enter.x", "callvirt.w", "ldvirtftn.w", "callnative.chk", "op_402");
        Run(403, "ldfld.w.i1", "ldfld.w.u1", "ldfld.w.i2", "ldfld.w.u2", "ldfld.w.i4", "ldfld.w.i8", "op_409", "ldflda.w");
        for (int i = 411; i <= 416; i++)
            Set(i, $"ldstk.{i - 411}");
        Run(418, "ldfldraw.w.i1", "ldfldraw.w.u1", "ldfldraw.w.i2", "ldfldraw.w.u2", "ldfldraw.w.i4", "ldfldraw.w.i8", "op_424", "addptr");
        for (int i = 426; i <= 433; i++)
            Set(i, $"ldsfld.imp.w.{i - 426}");
        Run(434, "stfld.w.1", "stfld.w.2", "stfld.w.4", "stfld.w.8", "stfld.w.x", "stfld.w.y");
        Run(440, "stfldraw.w.1", "stfldraw.w.2", "stfldraw.w.4", "stfldraw.w.8", "stfldraw.w.x", "stfldraw.w.y");
        for (int i = 446; i <= 450; i++)
            Set(i, $"stsfld.imp.w.{i - 446}");
        Run(451, "ldglob.i1", "ldglob.u1", "ldglob.i2", "ldglob.u2", "ldglob.i4", "ldglob.i8", "cpglob", "ldgloba", "op_459", "ldlen.x");
        Run(471, "ldelema", "ldstka", "add.v", "sub.v", "mul.v", "mul.vs", "min.v", "max.v", "clamp.v");
        Run(489, "ldc.v3");
        Run(503, "ldstk.v", "ldglob.v", "call.long");
        Run(523, "pop.x", "pop.y");
        Set(528, "ldnull.v");
        // Read from the handlers for the decompiler: array element loads and stores, a zeroed value with its address
        // (a struct being constructed), and a block compare.
        Set(148, "stelem.ref");
        Set(154, "ldelem.ref");
        Set(155, "ldelema.ref");
        Set(368, "newval");
        Set(378, "cmpblk");
        Set(402, "newval.w");
        return names;
    }

    static Gta6ScriptOperands[] BuildFormats()
    {
        var formats = new Gta6ScriptOperands[Count];
        void Set(Gta6ScriptOperands format, params int[] ops)
        {
            foreach (int op in ops)
                formats[op] = format;
        }
        void Range(Gta6ScriptOperands format, int first, int last)
        {
            for (int op = first; op <= last; op++)
                formats[op] = format;
        }

        Set(Gta6ScriptOperands.U8, 1, 9, 11, 12, 22, 23, 51, 54, 55, 65, 85, 86, 87, 89, 98, 129, 130, 146, 147, 259, 260, 266, 267);
        Range(Gta6ScriptOperands.U8, 56, 63);
        Range(Gta6ScriptOperands.U8, 66, 71);
        Range(Gta6ScriptOperands.U8, 99, 103);
        Range(Gta6ScriptOperands.U8, 107, 118);
        Set(Gta6ScriptOperands.U8U8, 7, 10, 20, 31, 132);
        Set(Gta6ScriptOperands.I8, 45);
        Set(Gta6ScriptOperands.I32, 46);
        Set(Gta6ScriptOperands.TypeToken, 47);
        Set(Gta6ScriptOperands.I64, 48);
        Set(Gta6ScriptOperands.Vector, 50);
        Set(Gta6ScriptOperands.Vector3, 489);
        Set(Gta6ScriptOperands.Data32, 52);
        Set(Gta6ScriptOperands.Function, 126);
        Set(Gta6ScriptOperands.Method8, 127);
        Set(Gta6ScriptOperands.Method16, 400);
        Set(Gta6ScriptOperands.Enter, 131);
        Set(Gta6ScriptOperands.Call32, 133);
        Set(Gta6ScriptOperands.Call16, 134);
        Set(Gta6ScriptOperands.Virtual32, 135);
        Set(Gta6ScriptOperands.Virtual16, 136);
        Set(Gta6ScriptOperands.Virtual8, 137);
        Set(Gta6ScriptOperands.Virtual32Wide, 399);
        Set(Gta6ScriptOperands.Native, 138);
        Set(Gta6ScriptOperands.CallCpp, 139);
        Set(Gta6ScriptOperands.U16U16, 140);
        Set(Gta6ScriptOperands.Type32, 141);
        Set(Gta6ScriptOperands.Type8, 142);
        Set(Gta6ScriptOperands.Rel32, 156);
        Set(Gta6ScriptOperands.Rel8, 157);
        Set(Gta6ScriptOperands.Switch, 158);
        Set(Gta6ScriptOperands.I8I8, 234);
        Set(Gta6ScriptOperands.I32I32, 235);
        Set(Gta6ScriptOperands.U16, 377, 378, 393, 395, 396, 425);
        Range(Gta6ScriptOperands.U16, 403, 410);
        Range(Gta6ScriptOperands.Global, 426, 431);
        Set(Gta6ScriptOperands.Global, 433, 446, 447, 448, 449);
        Range(Gta6ScriptOperands.Global, 451, 456);
        Set(Gta6ScriptOperands.Global, 458);
        for (int op = 159; op <= 196; op++)
            formats[op] = Lengths[op] == 3 ? Gta6ScriptOperands.Rel8 : Gta6ScriptOperands.Rel32;
        // A format that does not fill the instruction exactly is shown as raw bytes instead.
        for (int op = 0; op < Count; op++)
        {
            if (Lengths[op] == 2)
                formats[op] = Gta6ScriptOperands.None;
            else if (formats[op] != Gta6ScriptOperands.Raw && Size(formats[op]) != Lengths[op] - 2)
                formats[op] = Gta6ScriptOperands.Raw;
        }
        return formats;
    }

    static int Size(Gta6ScriptOperands format) => format switch
    {
        Gta6ScriptOperands.None => 0,
        Gta6ScriptOperands.U8 or Gta6ScriptOperands.I8 or Gta6ScriptOperands.Rel8 or Gta6ScriptOperands.Enter => 1,
        Gta6ScriptOperands.U16 or Gta6ScriptOperands.U8U8 or Gta6ScriptOperands.I8I8 or Gta6ScriptOperands.Native or Gta6ScriptOperands.Type8 => 2,
        Gta6ScriptOperands.Call16 or Gta6ScriptOperands.Virtual8 => 3,
        Gta6ScriptOperands.I32 or Gta6ScriptOperands.F32 or Gta6ScriptOperands.TypeToken or Gta6ScriptOperands.Rel32 or Gta6ScriptOperands.U16U16 or Gta6ScriptOperands.Data32
            or Gta6ScriptOperands.Virtual16 => 4,
        Gta6ScriptOperands.Call32 or Gta6ScriptOperands.Type32 or Gta6ScriptOperands.Function or Gta6ScriptOperands.Method8
            or Gta6ScriptOperands.Global => 5,
        Gta6ScriptOperands.CallCpp or Gta6ScriptOperands.Virtual32 or Gta6ScriptOperands.Method16 => 6,
        Gta6ScriptOperands.Virtual32Wide => 7,
        Gta6ScriptOperands.I64 or Gta6ScriptOperands.I32I32 or Gta6ScriptOperands.Switch => 8,
        Gta6ScriptOperands.Vector3 => 12,
        Gta6ScriptOperands.Vector => 16,
        _ => -1,
    };
}
