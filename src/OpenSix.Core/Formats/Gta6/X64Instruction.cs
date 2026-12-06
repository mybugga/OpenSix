namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// One decoded x64 instruction: enough of the encoding to know its length and, for the instructions whose values
/// <see cref="Gta6ScriptBuiltIns"/> follows, its registers, memory operand and immediate. General-purpose, SSE and VEX
/// encodings are decoded; EVEX, 3DNow! and the opcodes that do not exist in 64-bit mode are not.
/// </summary>
internal struct X64Instruction
{
    public const int NoRegister = -1;

    public int Length;
    /// <summary>0 for one-byte opcodes, 1 for <c>0F xx</c>, 2 for <c>0F 38 xx</c>, 3 for <c>0F 3A xx</c>.</summary>
    public int Map;
    public bool Vex;
    public byte Opcode;
    /// <summary>The REX prefix (0x40-0x4F), or the same bits from a VEX prefix; 0 when there is none.</summary>
    public byte Rex;
    /// <summary>The 66, F3 or F2 prefix (or VEX's implied one), 0 when there is none.</summary>
    public byte MandatoryPrefix;
    public bool OperandSize16;
    public bool HasModRm;
    public int Mod;
    /// <summary>ModRM's reg field with REX.R.</summary>
    public int Reg;
    /// <summary>The register operand when <see cref="Mod"/> is 3, with REX.B.</summary>
    public int Rm;
    public int Base;
    public int Index;
    public bool RipRelative;
    public long Displacement;
    public long Immediate;
    public int ImmediateSize;

    public readonly bool W => (Rex & 8) != 0;
    public readonly bool HasMemory => HasModRm && Mod != 3;

    /// <summary>The operand size in bytes of a general-purpose instruction that is not a byte operation.</summary>
    public readonly int OperandSize => W ? 8 : OperandSize16 ? 2 : 4;

    /// <summary>Decodes the instruction at the start of <paramref name="code"/>; false when it is cut off or not decoded.</summary>
    public static bool TryDecode(ReadOnlySpan<byte> code, out X64Instruction instruction)
    {
        instruction = new X64Instruction { Base = NoRegister, Index = NoRegister };
        int at = 0;
        // Legacy prefixes, then REX.
        while (true)
        {
            if (at >= code.Length || at > 14)
                return false;
            byte prefix = code[at];
            if (prefix == 0x66)
            {
                instruction.OperandSize16 = true;
                if (instruction.MandatoryPrefix == 0)
                    instruction.MandatoryPrefix = 0x66;
            }
            else if (prefix is 0xF2 or 0xF3)
                instruction.MandatoryPrefix = prefix;
            else if (prefix is not (0x67 or 0xF0 or 0x2E or 0x36 or 0x3E or 0x26 or 0x64 or 0x65))
                break;
            at++;
        }
        if (code[at] is >= 0x40 and <= 0x4F)
        {
            instruction.Rex = code[at++];
            if (at >= code.Length)
                return false;
        }
        byte op = code[at++];
        bool modRm;
        int immediate = 0;
        if (op is 0xC4 or 0xC5)
        {
            // VEX: C5 is R vvvv L pp with map 0F; C4 is R X B mmmmm, then W vvvv L pp.
            if (instruction.Rex != 0 || at + (op == 0xC5 ? 2 : 3) > code.Length)
                return false;
            instruction.Vex = true;
            byte last;
            if (op == 0xC5)
            {
                last = code[at++];
                instruction.Map = 1;
                instruction.Rex = (byte)(0x40 | ((last & 0x80) == 0 ? 4 : 0));
            }
            else
            {
                byte first = code[at++];
                last = code[at++];
                instruction.Map = first & 0x1F;
                instruction.Rex = (byte)(0x40 | ((first & 0x80) == 0 ? 4 : 0) | ((first & 0x40) == 0 ? 2 : 0) | ((first & 0x20) == 0 ? 1 : 0) |
                    ((last & 0x80) != 0 ? 8 : 0));
            }
            instruction.MandatoryPrefix = (last & 3) switch { 1 => 0x66, 2 => 0xF3, 3 => 0xF2, _ => 0 };
            if (instruction.Map is < 1 or > 3)
                return false;
            op = code[at++];
            modRm = !(instruction.Map == 1 && op == 0x77);
            if (instruction.Map == 3 || (instruction.Map == 1 && op is (>= 0x70 and <= 0x73) or 0xC2 or 0xC4 or 0xC5 or 0xC6))
                immediate = 1;
        }
        else if (op == 0x0F)
        {
            if (at >= code.Length)
                return false;
            op = code[at++];
            if (op is 0x38 or 0x3A)
            {
                if (at >= code.Length)
                    return false;
                instruction.Map = op == 0x38 ? 2 : 3;
                op = code[at++];
                modRm = true;
                immediate = instruction.Map == 3 ? 1 : 0;
            }
            else
            {
                instruction.Map = 1;
                if (!TwoByteLayout(op, instruction.OperandSize16, out modRm, out immediate))
                    return false;
            }
        }
        else if (!OneByteLayout(op, instruction, out modRm, out immediate))
            return false;
        instruction.Opcode = op;
        instruction.HasModRm = modRm;
        if (modRm)
        {
            if (at >= code.Length)
                return false;
            byte value = code[at++];
            instruction.Mod = value >> 6;
            instruction.Reg = ((value >> 3) & 7) | ((instruction.Rex & 4) << 1);
            int rm = value & 7;
            if (instruction.Mod == 3)
                instruction.Rm = rm | ((instruction.Rex & 1) << 3);
            else
            {
                int displacement = instruction.Mod == 1 ? 1 : instruction.Mod == 2 ? 4 : 0;
                if (rm == 4)
                {
                    if (at >= code.Length)
                        return false;
                    byte sib = code[at++];
                    int index = ((sib >> 3) & 7) | ((instruction.Rex & 2) << 2);
                    instruction.Index = index == 4 ? NoRegister : index;
                    if ((sib & 7) == 5 && instruction.Mod == 0)
                        displacement = 4;
                    else
                        instruction.Base = (sib & 7) | ((instruction.Rex & 1) << 3);
                }
                else if (rm == 5 && instruction.Mod == 0)
                {
                    instruction.RipRelative = true;
                    displacement = 4;
                }
                else
                    instruction.Base = rm | ((instruction.Rex & 1) << 3);
                if (at + displacement > code.Length)
                    return false;
                instruction.Displacement = displacement == 1 ? (sbyte)code[at] : displacement == 4 ? BitConverter.ToInt32(code[at..]) : 0;
                at += displacement;
            }
            // F6 and F7 carry an immediate only as test (/0 and /1).
            if (instruction.Map == 0 && !instruction.Vex && op is 0xF6 or 0xF7 && (instruction.Reg & 7) < 2)
                immediate = op == 0xF6 ? 1 : instruction.OperandSize16 ? 2 : 4;
        }
        if (at + immediate > code.Length)
            return false;
        instruction.ImmediateSize = immediate;
        instruction.Immediate = immediate switch
        {
            1 => (sbyte)code[at],
            2 => BitConverter.ToInt16(code[at..]),
            4 => BitConverter.ToInt32(code[at..]),
            8 => BitConverter.ToInt64(code[at..]),
            _ => 0,
        };
        at += immediate;
        instruction.Length = at;
        return true;
    }

    static bool OneByteLayout(byte op, in X64Instruction instruction, out bool modRm, out int immediate)
    {
        int full = instruction.OperandSize16 ? 2 : 4;
        modRm = false;
        immediate = 0;
        switch (op)
        {
            case < 0x40 when (op & 7) < 4:
                modRm = true;
                return true;
            case < 0x40 when (op & 7) == 4:
                immediate = 1;
                return true;
            case < 0x40 when (op & 7) == 5:
                immediate = full;
                return true;
            case < 0x40:
                return false;
            case >= 0x50 and <= 0x5F:
            case >= 0x90 and <= 0x99:
            case 0x9C or 0x9D or 0x9E or 0x9F:
            case >= 0xA4 and <= 0xA7:
            case >= 0xAA and <= 0xAF:
            case 0xC3 or 0xC9 or 0xCB or 0xCC or 0xCF:
            case >= 0xEC and <= 0xEF:
            case 0xF1 or 0xF4 or 0xF5:
            case >= 0xF8 and <= 0xFD:
            case >= 0x6C and <= 0x6F:
                return true;
            case 0x63 or 0x8C or 0x8E or 0x8F or 0xFE or 0xFF:
            case >= 0x84 and <= 0x8B:
            case 0x8D:
            case >= 0xD0 and <= 0xD3:
            case >= 0xD8 and <= 0xDF:
            case 0xF6 or 0xF7:
                modRm = true;
                return true;
            case 0x68:
                immediate = 4;
                return true;
            case 0x69:
                modRm = true;
                immediate = full;
                return true;
            case 0x6A:
                immediate = 1;
                return true;
            case 0x6B or 0x80 or 0x83 or 0xC0 or 0xC1 or 0xC6:
                modRm = true;
                immediate = 1;
                return true;
            case 0x81 or 0xC7:
                modRm = true;
                immediate = full;
                return true;
            case >= 0x70 and <= 0x7F:
            case >= 0xE0 and <= 0xE7:
            case 0xEB or 0xA8 or 0xCD:
            case >= 0xB0 and <= 0xB7:
                immediate = 1;
                return true;
            case 0xA9:
                immediate = full;
                return true;
            case >= 0xB8 and <= 0xBF:
                immediate = (instruction.Rex & 8) != 0 ? 8 : full;
                return true;
            case 0xA0 or 0xA1 or 0xA2 or 0xA3:
                immediate = 8;
                return true;
            case 0xC2 or 0xCA:
                immediate = 2;
                return true;
            case 0xC8:
                immediate = 3;
                return true;
            case 0xE8 or 0xE9:
                immediate = 4;
                return true;
            default:
                return false;
        }
    }

    static bool TwoByteLayout(byte op, bool operandSize16, out bool modRm, out int immediate)
    {
        modRm = true;
        immediate = 0;
        switch (op)
        {
            case 0x04 or 0x0A or 0x0C or 0x0F or 0x24 or 0x25 or 0x26 or 0x27 or 0x36 or 0x39 or (>= 0x3B and <= 0x3F) or 0xFF:
                return false;
            case 0x05 or 0x06 or 0x07 or 0x08 or 0x09 or 0x0B or 0x0E or (>= 0x30 and <= 0x37) or 0x77 or 0xA0 or 0xA1 or 0xA2 or 0xA8
                or 0xA9 or 0xAA or (>= 0xC8 and <= 0xCF):
                modRm = false;
                return true;
            case >= 0x80 and <= 0x8F:
                modRm = false;
                immediate = 4;
                return true;
            case (>= 0x70 and <= 0x73) or 0xA4 or 0xAC or 0xBA or 0xC2 or 0xC4 or 0xC5 or 0xC6:
                immediate = 1;
                return true;
            default:
                return true;
        }
    }
}
