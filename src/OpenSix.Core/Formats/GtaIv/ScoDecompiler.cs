using System.Text;

namespace OpenSix.Core.Formats.GtaIv;

/// <summary>A function in a generated listing, with the zero-based line its header starts on.</summary>
public sealed record ScoListingFunction(string Name, int Address, int Line);

/// <summary>A generated code listing: the text with CRLF line breaks and the functions in it.</summary>
public sealed record ScoListing(string Text, IReadOnlyList<ScoListingFunction> Functions, int FallbackFunctions = 0);

/// <summary>
/// OpenSix's GTA IV and EFLC script decompiler. It produces OpenIV's three SCO Viewer views: the ASM code list,
/// the Control Flow ASM code and the High Level Code, using OpenIV's naming and statement forms.
/// </summary>
public sealed class ScoDecompiler
{
    readonly ScoProgram program;

    public ScoDecompiler(ScoScript script, IReadOnlyDictionary<uint, string>? nativeNames = null)
    {
        ArgumentNullException.ThrowIfNull(script);
        program = new ScoProgram(script, nativeNames);
    }

    /// <summary>OpenIV's lnkBuild caption for the script header signature (CBuildManager.GetBuildName).</summary>
    public static string BuildName(uint signature) => signature switch
    {
        0 => "GTA IV / EfLC (common)",
        0x7E204400 => "Grand Theft Auto IV (PC)",
        0x2DFAA53F => "EfLC: The Lost and Damned (PC)",
        0x394BA44A => "EfLC: The Ballad of Gay Tony (PC)",
        0x7DD1E61C => "Grand Theft Auto IV (consoles)",
        0x2DCD2195 => "The Lost and Damned (x360)",
        _ => "",
    };

    /// <summary>The ASM code tab: every instruction with its decimal address, as OpenIV's list box shows it.</summary>
    public IReadOnlyList<ScoAsmRow> Asm() => ScoAsmListing.Build(program);

    /// <summary>The Control Flow ASM code tab: instructions grouped into functions and if/while/switch blocks.</summary>
    public ScoListing ControlFlow()
    {
        var lines = new List<string>();
        var functions = new List<ScoListingFunction>();
        int fallbacks = 0;
        foreach (var function in program.Functions)
        {
            if (lines.Count > 0)
                lines.Add("");
            functions.Add(new ScoListingFunction(function.AsmName, function.Address, lines.Count));
            lines.Add("asm " + function.AsmName + "(...)");
            lines.Add("{");
            try
            {
                var flow = new ScoControlFlow(program, function).Structure();
                ControlFlowLines(flow, 1, lines);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                fallbacks++;
                for (int i = function.First; i < function.End; i++)
                    lines.Add(Indent(1) + ScoAsmListing.Line(program, program.Ops[i]));
            }
            lines.Add("}");
        }
        return new ScoListing(Join(lines), functions, fallbacks);
    }

    /// <summary>The High Level Code tab: C-like source rebuilt from the bytecode.</summary>
    public ScoListing HighLevel()
    {
        // A first pass learns what each function returns, so calls to it type the variables they assign.
        foreach (var function in program.Functions)
            ScoHighLevel.Generate(program, function, out _);
        var lines = new List<string>();
        var functions = new List<ScoListingFunction>();
        int fallbacks = 0;
        foreach (var function in program.Functions)
        {
            if (lines.Count > 0)
                lines.Add("");
            functions.Add(new ScoListingFunction(function.Name, function.Address, lines.Count));
            lines.AddRange(ScoHighLevel.Generate(program, function, out bool fellBack));
            if (fellBack)
                fallbacks++;
        }
        return new ScoListing(Join(lines), functions, fallbacks);
    }

    static string Join(List<string> lines)
    {
        var text = new StringBuilder();
        foreach (var line in lines)
            text.Append(line).Append("\r\n");
        return text.ToString();
    }

    static string Indent(int depth) => new(' ', 4 * depth);

    // The text of TSCOAsm_if_flow, TSCOAsm_while_flow and TSCOAsm_switch_flow, indented as OpenIV's BestView does.
    void ControlFlowLines(List<ScoFlowNode> nodes, int depth, List<string> lines)
    {
        string indent = Indent(depth);
        foreach (var node in nodes)
        {
            switch (node)
            {
                case ScoBlockFlow block:
                    Instructions(block.Block.First, block.IncludeTerminator ? block.Block.Last : block.Block.Last - 1, indent, lines);
                    break;
                case ScoIfFlow branch:
                    // OpenIV names the branch by when its body runs: jf bodies run on a true condition.
                    bool runsOnTrue = (branch.Branch.Opcode == 0x23) != branch.Invert;
                    lines.Add(indent + (runsOnTrue ? "if true (...) " : "if false (...) "));
                    lines.Add(indent + "{");
                    ControlFlowLines(branch.Then, depth + 1, lines);
                    lines.Add(indent + "}");
                    if (branch.Else != null)
                    {
                        lines.Add(indent + "else");
                        lines.Add(indent + "{");
                        ControlFlowLines(branch.Else, depth + 1, lines);
                        lines.Add(indent + "}");
                    }
                    break;
                case ScoLoopFlow loop:
                    Instructions(loop.Header.First, loop.ExitBranch == null ? loop.Header.First - 1 : loop.Header.Last - 1, indent, lines);
                    lines.Add(indent + "while (...) ");
                    lines.Add(indent + "{");
                    ControlFlowLines(loop.Body, depth + 1, lines);
                    lines.Add(indent + "}");
                    break;
                case ScoSwitchFlow choice:
                    lines.Add(indent + "switch  (...) ");
                    lines.Add(indent + "{");
                    foreach (var entry in choice.Cases)
                    {
                        foreach (var value in entry.Values)
                            lines.Add(Indent(depth + 1) + "  " + (value is int number ? FormattableString.Invariant($"case {number}:") : "default:"));
                        ControlFlowLines(entry.Body, depth + 1, lines);
                    }
                    lines.Add(indent + "}");
                    break;
                case ScoJumpFlow { Kind: ScoJumpKind.Break }:
                    lines.Add(indent + "break");
                    break;
                case ScoJumpFlow jump:
                    lines.Add(indent + (jump.Address < 0 ? "j" : FormattableString.Invariant($"j @{jump.Address}")));
                    break;
                case ScoOrphanFlow orphan:
                    lines.Add(indent + FormattableString.Invariant($"; @{program.Ops[orphan.Block.First].Offset}:"));
                    Instructions(orphan.Block.First, orphan.Block.Last, indent, lines);
                    break;
            }
        }
    }

    void Instructions(int first, int last, string indent, List<string> lines)
    {
        for (int i = first; i <= last; i++)
        {
            var op = program.Ops[i];
            // DeleteNops drops the pushes the disassembler folded into the next instruction.
            if (op.FoldedIntoNext || op.Opcode == 0x00)
                continue;
            if (op.Opcode == 0x2C)
            {
                int count = 1;
                while (i + count <= last && program.Ops[i + count].Opcode == 0x2C)
                    count++;
                lines.Add(indent + (count == 1 ? "drop" : FormattableString.Invariant($"drop {count}")));
                i += count - 1;
                continue;
            }
            lines.Add(indent + ScoAsmListing.Line(program, op));
        }
    }
}
