using System.Globalization;

namespace OpenSix.Core.Formats.GtaIv;

public enum ScoAsmRowKind
{
    Instruction,
    SwitchCase,
    SwitchDefault,
}

/// <summary>One row of OpenIV's ASM code list: decimal address, opcode and parameters.</summary>
/// <param name="Target">The code address a jump, call or switch case row leads to.</param>
public sealed record ScoAsmRow(int? Address, string Opcode, string Parameters, int? Target, ScoAsmRowKind Kind = ScoAsmRowKind.Instruction)
{
    /// <summary>The row as OpenIV copies and saves it: "address opcode parameters", or the indented switch rows.</summary>
    public string Text => Kind switch
    {
        ScoAsmRowKind.SwitchCase => " " + Parameters,
        ScoAsmRowKind.SwitchDefault => "  " + Opcode + " " + Parameters,
        _ => (Address is int address ? address.ToString(CultureInfo.InvariantCulture) + " " : "") + Opcode +
             (Parameters.Length == 0 ? "" : " " + Parameters),
    };
}

/// <summary>Builds OpenIV's ASM text for SCO instructions (TRageScriptASMBaseOpcode.AsString and its subclasses).</summary>
internal static class ScoAsmListing
{
    public static IReadOnlyList<ScoAsmRow> Build(ScoProgram program)
    {
        var rows = new List<ScoAsmRow>(program.Ops.Length);
        var ops = program.Ops;
        for (int i = 0; i < ops.Length; i++)
        {
            var op = ops[i];
            if (op.Opcode == 0x2C)
            {
                // TSCOAsm_dropEx folds a run of drops into "drop N".
                int count = 1;
                while (i + count < ops.Length && ops[i + count].Opcode == 0x2C && !program.BranchTargets.Contains(ops[i + count].Offset))
                    count++;
                rows.Add(new ScoAsmRow(op.Offset, "drop", count == 1 ? "" : count.ToString(CultureInfo.InvariantCulture), null));
                i += count - 1;
                continue;
            }
            if (op.Opcode == 0x42)
            {
                var cases = op.Source.Branches;
                rows.Add(new ScoAsmRow(op.Offset, "switch", cases.Count.ToString(CultureInfo.InvariantCulture) + ":", null));
                foreach (var branch in cases)
                    rows.Add(new ScoAsmRow(null, "", FormattableString.Invariant($"| {branch.CaseValue}: @{branch.Address}"),
                        (int)branch.Address, ScoAsmRowKind.SwitchCase));
                // TSCOAsm_switch reads the jump that follows as its default.
                if (i + 1 < ops.Length && ops[i + 1].Opcode == 0x22 && !program.BranchTargets.Contains(ops[i + 1].Offset))
                {
                    var jump = ops[++i];
                    rows.Add(new ScoAsmRow(null, "j", "@" + jump.Target.ToString(CultureInfo.InvariantCulture), (int)jump.Target,
                        ScoAsmRowKind.SwitchDefault));
                }
                continue;
            }
            var (opcode, parameters) = Text(program, op);
            int? target = op.IsJump || op.Opcode == 0x2E ? (int)op.Target : null;
            rows.Add(new ScoAsmRow(op.Offset, opcode, parameters, target));
        }
        return rows;
    }

    /// <summary>The opcode and parameter text OpenIV shows for one instruction.</summary>
    public static (string Opcode, string Parameters) Text(ScoProgram program, ScoOp op)
    {
        if (op.FoldedIntoNext)
            return ("nop", "");
        string number(int value) => value.ToString(CultureInfo.InvariantCulture);
        return op.Opcode switch
        {
            0x22 or 0x23 or 0x24 => (op.Mnemonic, "@" + op.Target.ToString(CultureInfo.InvariantCulture)),
            0x28 or 0x29 or >= 0x50 => (op.Mnemonic, number(op.Value)),
            0x2A => (op.Mnemonic, ScoProgram.FormatFloat(op.FloatValue)),
            0x2D => (op.Mnemonic, $"{program.NativeName(op.Source.NativeHash ?? 0)} {number(op.Arguments)} {number(op.Results)}"),
            0x2E => (op.Mnemonic, "sub_" + op.Target.ToString(CultureInfo.InvariantCulture)),
            0x2F or 0x30 => (op.Mnemonic, $"{number(op.Arguments)} {number(op.Results)}"),
            0x33 or 0x3E or 0x3F or 0x40 => (op.Mnemonic, op.HasFoldedValue ? number(op.Value) : ""),
            0x43 => (op.Mnemonic, ScoScript.QuoteString(op.Text)),
            0x45 or 0x46 or 0x47 or 0x48 => (op.Mnemonic, number(op.Arguments)),
            0x42 => (op.Mnemonic, number(op.Source.Branches.Count) + ":" +
                string.Concat(op.Source.Branches.Select(b => FormattableString.Invariant($" | {b.CaseValue}: @{b.Address}")))),
            _ => (op.Mnemonic, ""),
        };
    }

    /// <summary>"opcode parameters" on one line, as the control flow listing prints instructions.</summary>
    public static string Line(ScoProgram program, ScoOp op)
    {
        var (opcode, parameters) = Text(program, op);
        return parameters.Length == 0 ? opcode : opcode + " " + parameters;
    }
}
