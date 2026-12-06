using System.Buffers.Binary;
using System.Globalization;

namespace OpenSix.Core.Formats.GtaIv;

/// <summary>A decoded SCO instruction with its operands as values rather than display text.</summary>
internal sealed class ScoOp
{
    public required ScoInstruction Source { get; init; }
    public required int Index { get; init; }
    public byte Opcode => Source.Opcode;
    public int Offset => Source.Offset;
    public string Mnemonic => Source.Mnemonic;

    /// <summary>ipush value, or the folded push value of pframe, plocal, pglobal and ppeekset.</summary>
    public int Value { get; set; }
    public float FloatValue { get; init; }
    public string Text { get; init; } = "";
    /// <summary>native or ret arguments, enter parameters, or the string buffer size of scpy, itos, sadd and saddi.</summary>
    public int Arguments { get; init; }
    /// <summary>native or ret return slots, or enter frame size.</summary>
    public int Results { get; init; }
    public uint Target { get; init; }

    /// <summary>The push right before this instruction was folded into <see cref="Value"/>, as OpenIV does.</summary>
    public bool HasFoldedValue { get; set; }
    /// <summary>This push was folded into the following instruction and shows as nop.</summary>
    public bool FoldedIntoNext { get; set; }

    public bool IsPush => Opcode is 0x28 or 0x29 || Opcode >= 0x50;
    public bool IsJump => Opcode is 0x22 or 0x23 or 0x24;
    public bool IsConditional => Opcode is 0x23 or 0x24;
}

internal sealed class ScoFunction
{
    public required int First { get; init; }
    public required int End { get; init; }
    public required int Address { get; init; }
    public int Parameters { get; init; }
    public int FrameSize { get; init; }
    public int Returns { get; set; }
    /// <summary>The type the high level pass found the function returns, so callers can type the value.</summary>
    public ScoType ReturnType { get; set; }

    /// <summary>OpenIV's high level name: main at address 0, otherwise sub_ and the decimal address.</summary>
    public string Name => Address == 0 ? "main" : "sub_" + Address.ToString(CultureInfo.InvariantCulture);
    /// <summary>OpenIV's control flow name, which never special-cases main.</summary>
    public string AsmName => "sub_" + Address.ToString(CultureInfo.InvariantCulture);
}

/// <summary>A GTA IV script prepared for OpenIV's three views: decoded operands, functions and branch targets.</summary>
internal sealed class ScoProgram
{
    readonly Dictionary<int, int> indexByOffset = [];
    readonly Dictionary<int, ScoFunction> functionByAddress = [];

    public ScoScript Script { get; }
    public IReadOnlyDictionary<uint, string>? NativeNames { get; }
    public ScoOp[] Ops { get; }
    public HashSet<int> BranchTargets { get; } = [];
    public List<ScoFunction> Functions { get; } = [];

    public ScoProgram(ScoScript script, IReadOnlyDictionary<uint, string>? nativeNames)
    {
        Script = script;
        NativeNames = nativeNames;
        var code = script.Code.Span;
        Ops = new ScoOp[script.Instructions.Count];
        for (int i = 0; i < Ops.Length; i++)
        {
            var instruction = script.Instructions[i];
            Ops[i] = Decode(instruction, i, code);
            indexByOffset[instruction.Offset] = i;
            foreach (var branch in instruction.Branches)
                BranchTargets.Add((int)branch.Address);
        }
        Fold();
        SplitFunctions();
    }

    public int? IndexOf(uint offset) => offset <= int.MaxValue && indexByOffset.TryGetValue((int)offset, out int index) ? index : null;

    public ScoFunction? FunctionAt(uint address) =>
        address <= int.MaxValue ? functionByAddress.GetValueOrDefault((int)address) : null;

    public string NativeName(uint hash) =>
        ScoScript.NativeName(hash, NativeNames) ?? "N_" + hash.ToString(CultureInfo.InvariantCulture);

    static ScoOp Decode(ScoInstruction instruction, int index, ReadOnlySpan<byte> code)
    {
        var bytes = code.Slice(instruction.Offset, instruction.Length);
        byte op = instruction.Opcode;
        int value = 0, arguments = 0, results = 0;
        float number = 0;
        uint target = instruction.Branches.Count == 1 ? instruction.Branches[0].Address : 0;
        string text = "";
        switch (op)
        {
            case 0x28:
                value = BinaryPrimitives.ReadUInt16LittleEndian(bytes[1..]);
                break;
            case 0x29:
                value = BinaryPrimitives.ReadInt32LittleEndian(bytes[1..]);
                break;
            case 0x2A:
                number = BinaryPrimitives.ReadSingleLittleEndian(bytes[1..]);
                break;
            case 0x2D:
                arguments = bytes[1];
                results = bytes[2];
                break;
            case 0x2E:
                target = BinaryPrimitives.ReadUInt32LittleEndian(bytes[1..]);
                break;
            case 0x2F:
                arguments = bytes[1];
                results = BinaryPrimitives.ReadUInt16LittleEndian(bytes[2..]);
                break;
            case 0x30:
                arguments = bytes[1];
                results = bytes[2];
                break;
            case 0x43:
                var characters = bytes.Slice(2, bytes[1]);
                if (!characters.IsEmpty && characters[^1] == 0)
                    characters = characters[..^1];
                text = ScoScript.StringEncoding.GetString(characters);
                break;
            case 0x45 or 0x46 or 0x47 or 0x48:
                arguments = bytes[1];
                break;
            case >= 0x50:
                value = op - 0x60;
                break;
        }
        return new ScoOp
        {
            Source = instruction, Index = index, Value = value, FloatValue = number, Text = text,
            Arguments = arguments, Results = results, Target = target,
        };
    }

    // OpenIV's disassembler (TRageScriptAsmCodeBlock.Disassemble) moves a push into the following pframe, plocal,
    // pglobal or ppeekset and leaves a nop in its place. OpenSix skips the fold when something jumps between the two.
    void Fold()
    {
        for (int i = 1; i < Ops.Length; i++)
        {
            var op = Ops[i];
            var previous = Ops[i - 1];
            if (op.Opcode is 0x33 or 0x3E or 0x3F or 0x40 && previous.IsPush && !previous.FoldedIntoNext &&
                !BranchTargets.Contains(op.Offset))
            {
                op.Value = previous.Value;
                op.HasFoldedValue = true;
                previous.FoldedIntoNext = true;
            }
        }
    }

    // OpenIV starts a function at every enter. Code before the first enter (none in compiled scripts) forms its own.
    void SplitFunctions()
    {
        var starts = new List<int>();
        for (int i = 0; i < Ops.Length; i++)
            if (Ops[i].Opcode == 0x2F)
                starts.Add(i);
        if (Ops.Length > 0 && (starts.Count == 0 || starts[0] != 0))
            starts.Insert(0, 0);
        for (int s = 0; s < starts.Count; s++)
        {
            int first = starts[s];
            int end = s + 1 < starts.Count ? starts[s + 1] : Ops.Length;
            var enter = Ops[first];
            var function = new ScoFunction
            {
                First = first, End = end, Address = enter.Offset,
                Parameters = enter.Opcode == 0x2F ? enter.Arguments : 0,
                FrameSize = enter.Opcode == 0x2F ? enter.Results : 0,
            };
            for (int i = first; i < end; i++)
                if (Ops[i].Opcode == 0x30)
                {
                    function.Returns = Ops[i].Results;
                    break;
                }
            Functions.Add(function);
            functionByAddress[function.Address] = function;
        }
    }

    /// <summary>OpenIV's float text: FloatToStrF(value, ffFixed, 7, 8), such as 1.00000000.</summary>
    public static string FormatFloat(float value)
    {
        double number = value;
        if (double.IsNaN(number) || double.IsInfinity(number))
            return number.ToString(CultureInfo.InvariantCulture);
        double rounded = double.Parse(number.ToString("G7", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        return Math.Abs(rounded) >= 1e7
            ? rounded.ToString("0.000000E+000", CultureInfo.InvariantCulture)
            : rounded.ToString("F8", CultureInfo.InvariantCulture);
    }
}
