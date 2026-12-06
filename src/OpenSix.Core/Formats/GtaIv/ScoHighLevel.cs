using System.Globalization;

namespace OpenSix.Core.Formats.GtaIv;

/// <summary>
/// Rebuilds C-like statements for one function from its structured control flow by running the stack machine
/// symbolically, in the forms OpenIV's TRageScriptCodeBlock produces.
/// </summary>
internal sealed class ScoHighLevel
{
    static readonly string[] compare = [" == ", " != ", " > ", " >= ", " < ", " <= "];

    readonly ScoProgram program;
    readonly ScoFunction function;
    readonly Dictionary<int, ScoVariable> frame = [];
    readonly Dictionary<int, ScoVariable> statics = [];
    readonly Dictionary<int, ScoVariable> globals = [];
    List<ScoExpression> stack = [];
    ScoType returnType = ScoType.Unknown;

    ScoHighLevel(ScoProgram program, ScoFunction function)
    {
        this.program = program;
        this.function = function;
    }

    /// <summary>The function as OpenIV's re-indented High Level Code, or its instructions as comments when it cannot be rebuilt.</summary>
    public static IReadOnlyList<string> Generate(ScoProgram program, ScoFunction function, out bool fellBack)
    {
        var builder = new ScoHighLevel(program, function);
        try
        {
            var flow = new ScoControlFlow(program, function).Structure();
            var body = new List<ScoStatement>();
            builder.Run(flow, body);
            fellBack = false;
            function.ReturnType = builder.returnType;
            return builder.Render(body);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Whatever the bytecode does, the viewer shows the function as ASM comments rather than failing.
            fellBack = true;
            return builder.RenderFallback(error.Message);
        }
    }

    // ---- variables ----

    ScoVariable Frame(int index)
    {
        if (!frame.TryGetValue(index, out var variable))
        {
            string name = index < function.Parameters ? "Param" : "Var";
            frame[index] = variable = new ScoVariable(ScoVariableKind.Frame, index, name + index.ToString(CultureInfo.InvariantCulture));
        }
        return variable;
    }

    ScoVariable Static(int index) =>
        statics.TryGetValue(index, out var variable) ? variable : statics[index] = new ScoVariable(ScoVariableKind.Static, index, "");

    ScoVariable Global(int index) =>
        globals.TryGetValue(index, out var variable) ? variable : globals[index] = new ScoVariable(ScoVariableKind.Global, index, "");

    static void Infer(ScoExpression expression, ScoType type)
    {
        if (expression is ScoValue { Location: ScoVariableLocation location })
            location.Variable.Infer(type);
        else if (expression is ScoIntConstant constant && type == ScoType.Boolean)
            constant.Boolean = true;
    }

    // ---- the evaluation stack ----

    ScoExpression Pop()
    {
        if (stack.Count == 0)
            throw new ScoDecompileException("The stack is empty.");
        var top = stack[^1];
        stack.RemoveAt(stack.Count - 1);
        return top;
    }

    void Push(ScoExpression expression) => stack.Add(expression);

    /// <summary>Pops values covering <paramref name="slots"/> stack slots, in push order.</summary>
    List<ScoExpression> PopSlots(int slots)
    {
        var values = new List<ScoExpression>();
        int taken = 0;
        while (taken < slots)
        {
            var value = Pop();
            if (taken + value.Size > slots)
                throw new ScoDecompileException("A value spans the end of an argument list.");
            taken += value.Size;
            values.Insert(0, value);
        }
        return values;
    }

    /// <summary>A vector operand: one vector-sized value, or three scalars combined as OpenIV's PopVector does.</summary>
    ScoExpression PopVector()
    {
        if (stack.Count > 0 && stack[^1].Size == 3)
            return Pop();
        var parts = PopSlots(3);
        foreach (var part in parts)
            Infer(part, ScoType.Float);
        return parts.Count == 1 ? parts[0] : parts.Count == 3 ? new ScoVector(parts[0], parts[1], parts[2]) { Size = 3, Type = ScoType.Vector }
            : new ScoRawExpression("{" + string.Join(", ", parts.Select(p => p.Text)) + "}") { Size = 3, Type = ScoType.Vector };
    }

    static ScoExpression Group(List<ScoExpression> values, int size) => values.Count == 1 ? values[0]
        : size == 3 && values.Count == 3 ? new ScoVector(values[0], values[1], values[2]) { Size = 3, Type = ScoType.Vector }
        : new ScoRawExpression("{" + string.Join(", ", values.Select(v => v.Text)) + "}") { Size = size };

    static ScoLocation Location(ScoExpression pointer) => pointer is ScoAddress address ? address.Location : new ScoPointerLocation(pointer);

    ScoLocation PopLocation() => Location(Pop());

    // ---- structured flow ----

    void Run(List<ScoFlowNode> nodes, List<ScoStatement> output)
    {
        foreach (var node in nodes)
        {
            switch (node)
            {
                case ScoBlockFlow block:
                    int last = block.IncludeTerminator ? block.Block.Last : block.Block.Last - 1;
                    for (int i = block.Block.First; i <= last; i++)
                        Execute(program.Ops[i], output);
                    break;
                case ScoIfFlow branch:
                    If(branch, output);
                    break;
                case ScoLoopFlow loop:
                    Loop(loop, output);
                    break;
                case ScoSwitchFlow choice:
                    Switch(choice, output);
                    break;
                case ScoJumpFlow { Kind: ScoJumpKind.Break }:
                    output.Add(new ScoBreak());
                    break;
                case ScoJumpFlow { Kind: ScoJumpKind.Continue }:
                    output.Add(new ScoContinue());
                    break;
                case ScoJumpFlow jump:
                    output.Add(new ScoComment(jump.Address < 0 ? "j (outside this function)" : "j @" + jump.Address.ToString(CultureInfo.InvariantCulture)));
                    break;
                case ScoOrphanFlow orphan:
                    output.Add(new ScoComment("@" + program.Ops[orphan.Block.First].Offset.ToString(CultureInfo.InvariantCulture) + ":"));
                    for (int i = orphan.Block.First; i <= orphan.Block.Last; i++)
                        output.Add(new ScoComment(ScoAsmListing.Line(program, program.Ops[i])));
                    break;
            }
        }
    }

    ScoExpression Condition(ScoOp branch, bool runWhenTaken)
    {
        var condition = Pop();
        Infer(condition, ScoType.Boolean);
        // jf falls through when the condition holds, jt when it does not.
        bool holdsOnFallThrough = branch.Opcode == 0x23;
        return holdsOnFallThrough != runWhenTaken ? condition : new ScoNot(condition) { Type = ScoType.Boolean };
    }

    void If(ScoIfFlow branch, List<ScoStatement> output)
    {
        var condition = Condition(branch.Branch, branch.Invert);
        var saved = stack.ToList();
        var then = new List<ScoStatement>();
        Run(branch.Then, then);
        var afterThen = stack;
        List<ScoStatement>? otherwise = null;
        if (branch.Else != null)
        {
            stack = saved.ToList();
            otherwise = [];
            Run(branch.Else, otherwise);
            // A branch that ends in return or break leaves nothing for the code after the if.
            if (EndsTerminal(then) && !EndsTerminal(otherwise))
                afterThen = stack;
        }
        else if (EndsTerminal(then))
            afterThen = saved;
        stack = afterThen;
        output.Add(new ScoIf(condition, then, otherwise));
    }

    static bool EndsTerminal(List<ScoStatement> statements) => statements.Count > 0 && statements[^1] is ScoReturn or ScoBreak or ScoContinue;

    void Loop(ScoLoopFlow loop, List<ScoStatement> output)
    {
        var header = new List<ScoStatement>();
        if (loop.ExitBranch is not { } exit)
        {
            var body = new List<ScoStatement>();
            Run(loop.Body, body);
            output.Add(new ScoWhile(null, body));
            return;
        }
        for (int i = loop.Header.First; i < loop.Header.Last; i++)
            Execute(program.Ops[i], header);
        // The loop runs while the exit branch is not taken.
        var condition = Condition(exit, runWhenTaken: !loop.ExitOnTaken);
        var saved = stack.ToList();
        var inner = new List<ScoStatement>();
        Run(loop.Body, inner);
        stack = saved;
        if (header.Count == 0)
        {
            output.Add(new ScoWhile(condition, inner));
            return;
        }
        // Statements ahead of the test run on every pass: keep them inside an endless loop that breaks out.
        var negated = condition is ScoNot not ? not.Operand : new ScoNot(condition) { Type = ScoType.Boolean };
        header.Add(new ScoIf(negated, [new ScoBreak()], null));
        header.AddRange(inner);
        output.Add(new ScoWhile(null, header));
    }

    void Switch(ScoSwitchFlow choice, List<ScoStatement> output)
    {
        var value = Pop();
        Infer(value, ScoType.Int);
        var saved = stack.ToList();
        var cases = new List<(List<string>, List<ScoStatement>)>();
        foreach (var entry in choice.Cases)
        {
            stack = saved.ToList();
            var body = new List<ScoStatement>();
            Run(entry.Body, body);
            var labels = entry.Values.Select(v => v is int number ? "case " + number.ToString(CultureInfo.InvariantCulture) + ":" : "default:").ToList();
            cases.Add((labels, body));
        }
        stack = saved;
        output.Add(new ScoSwitch(value, cases));
    }

    // ---- instructions ----

    void Execute(ScoOp op, List<ScoStatement> output)
    {
        switch (op.Opcode)
        {
            case 0x00:
                break;
            case >= 0x01 and <= 0x05:
                IntegerMath(op);
                break;
            case 0x06:
                {
                    var operand = Pop();
                    Infer(operand, ScoType.Boolean);
                    Push(new ScoNot(operand) { Type = ScoType.Boolean });
                    break;
                }
            case 0x07:
                {
                    var operand = Pop();
                    Infer(operand, ScoType.Int);
                    Push(new ScoNegate(operand) { Type = ScoType.Int });
                    break;
                }
            case >= 0x08 and <= 0x0D:
                Compare(op.Opcode - 0x08, ScoType.Int);
                break;
            case >= 0x0E and <= 0x12:
                {
                    var right = Pop();
                    var left = Pop();
                    Infer(left, ScoType.Float);
                    Infer(right, ScoType.Float);
                    string symbol = op.Opcode switch { 0x0E => " + ", 0x0F => " - ", 0x10 => " * ", 0x11 => " / ", _ => " mod " };
                    Push(new ScoBinary(symbol, left, right) { Type = ScoType.Float });
                    break;
                }
            case 0x13:
                {
                    var operand = Pop();
                    Infer(operand, ScoType.Float);
                    Push(new ScoNegate(operand) { Type = ScoType.Float });
                    break;
                }
            case >= 0x14 and <= 0x19:
                Compare(op.Opcode - 0x14, ScoType.Float);
                break;
            case >= 0x1A and <= 0x1D:
                {
                    var right = PopVector();
                    var left = PopVector();
                    string symbol = op.Opcode switch { 0x1A => " + ", 0x1B => " - ", 0x1C => " * ", _ => " / " };
                    Push(new ScoBinary(symbol, left, right) { Size = 3, Type = ScoType.Vector });
                    break;
                }
            case 0x1E:
                Push(new ScoNegate(PopVector()) { Size = 3, Type = ScoType.Vector });
                break;
            case 0x1F or 0x20 or 0x21:
                {
                    var right = Pop();
                    var left = Pop();
                    string symbol = op.Opcode switch { 0x1F => ") AND (", 0x20 => ") || (", _ => ") XOR (" };
                    Push(new ScoLogical(symbol, left, right) { Type = ScoType.Boolean });
                    break;
                }
            case 0x22 or 0x23 or 0x24 or 0x42:
                // Every branch belongs to a flow node; one left here means the structure could not place it.
                throw new ScoDecompileException($"Unplaced branch at {op.Offset}.");
            case 0x25:
                {
                    var operand = Pop();
                    Infer(operand, ScoType.Int);
                    Push(new ScoConvert(operand) { Type = ScoType.Float });
                    break;
                }
            case 0x26:
                {
                    var operand = Pop();
                    Infer(operand, ScoType.Float);
                    Push(new ScoConvert(operand) { Type = ScoType.Int });
                    break;
                }
            case 0x27:
                {
                    var operand = Pop();
                    Infer(operand, ScoType.Float);
                    Push(new ScoConvert(operand) { Size = 3, Type = ScoType.Vector });
                    break;
                }
            case 0x28 or 0x29 or >= 0x50:
                if (!op.FoldedIntoNext)
                    Push(new ScoIntConstant(op.Value) { Type = ScoType.Int });
                break;
            case 0x2A:
                Push(new ScoFloatConstant(op.FloatValue) { Type = ScoType.Float });
                break;
            case 0x2B:
                {
                    if (stack.Count == 0)
                        throw new ScoDecompileException("dup on an empty stack.");
                    Push(stack[^1]);
                    break;
                }
            case 0x2C:
                Drop(output);
                break;
            case 0x2D:
                Call(program.NativeName(op.Source.NativeHash ?? 0), op.Arguments, op.Results, output);
                break;
            case 0x2E:
                {
                    var callee = program.FunctionAt(op.Target)
                        ?? throw new ScoDecompileException($"call to {op.Target}, where no function starts.");
                    Call(callee.Name, callee.Parameters, callee.Returns, output, callee.ReturnType);
                    break;
                }
            case 0x2F:
                if (op.Index != function.First)
                    throw new ScoDecompileException($"enter inside a function at {op.Offset}.");
                break;
            case 0x30:
                Return(op, output);
                break;
            case 0x31:
                Push(new ScoValue(PopLocation()));
                break;
            case 0x32:
                {
                    var target = PopLocation();
                    var value = Pop();
                    target.Variable?.Infer(value.Type);
                    if (target.Variable is { Type: ScoType.Boolean })
                        Infer(value, ScoType.Boolean);
                    output.Add(new ScoAssign(target, value));
                    break;
                }
            case 0x33:
                {
                    var count = op.HasFoldedValue ? new ScoIntConstant(op.Value) : Pop();
                    var target = PopLocation();
                    if (target.Variable is { } array && count is ScoIntConstant { Value: >= 0 } size && target is ScoVariableLocation)
                    {
                        array.IsArray = true;
                        array.Size = size.Value + 1;
                    }
                    // OpenIV's TCodeCreateArray: the address stays on the stack until it is dropped.
                    Push(new ScoRawExpression("array(" + target.Text + ", " + count.Text + ")", pure: false));
                    break;
                }
            case 0x34:
                {
                    var source = PopLocation();
                    int count = PopCount();
                    if (count == 3 && source is ScoVariableLocation vector)
                    {
                        vector.Variable.Infer(ScoType.Vector);
                        vector.Variable.Size = Math.Max(vector.Variable.Size, 3);
                    }
                    Push(new ScoValue(source) { Size = count, Type = count == 3 ? ScoType.Vector : ScoType.Unknown });
                    break;
                }
            case 0x35:
                {
                    var target = PopLocation();
                    int count = PopCount();
                    var values = PopSlots(count);
                    var value = Group(values, count);
                    if (count == 3 && target is ScoVariableLocation vector && (value.Type == ScoType.Vector || values.All(v => v.Type == ScoType.Float)))
                    {
                        vector.Variable.Infer(ScoType.Vector);
                        vector.Variable.Size = Math.Max(vector.Variable.Size, 3);
                    }
                    output.Add(new ScoAssign(target, value));
                    break;
                }
            case >= 0x36 and <= 0x3D:
                Push(new ScoAddress(new ScoVariableLocation(Frame(op.Opcode - 0x36))) { Type = ScoType.Pointer });
                break;
            case 0x3E or 0x3F or 0x40:
                {
                    var index = op.HasFoldedValue ? new ScoIntConstant(op.Value) : Pop();
                    ScoLocation location = index is ScoIntConstant { Value: >= 0 } slot
                        ? new ScoVariableLocation(op.Opcode switch { 0x3E => Frame(slot.Value), 0x3F => Static(slot.Value), _ => Global(slot.Value) })
                        : new ScoIndexedLocation(op.Opcode switch { 0x3E => "Var", 0x3F => "l_U", _ => "g_U" }, index);
                    Push(new ScoAddress(location) { Type = ScoType.Pointer });
                    break;
                }
            case 0x41:
                {
                    var array = PopLocation();
                    Pop(); // element size in slots
                    var index = Pop();
                    Infer(index, ScoType.Int);
                    if (array is ScoVariableLocation owner && !owner.Variable.IsArray)
                        owner.Variable.IsArray = true;
                    Push(new ScoAddress(new ScoElementLocation(array, index)) { Type = ScoType.Pointer });
                    break;
                }
            case 0x43:
                Push(new ScoStringConstant(op.Text) { Type = ScoType.String });
                break;
            case 0x44:
                Push(new ScoRawExpression("nil") { Type = ScoType.Pointer });
                break;
            case 0x45 or 0x46 or 0x47 or 0x48:
                StringOperation(op, output);
                break;
            case 0x4B:
                {
                    var target = PopLocation();
                    var c = Pop();
                    var b = Pop();
                    var a = Pop();
                    output.Add(new ScoExpressionStatement($"StrCopy( {target.Text}, {a.Text}, {b.Text}, {c.Text})"));
                    break;
                }
            case 0x4C:
                Push(new ScoRawExpression("ProtectedGet(" + PopLocation().Text + ")"));
                break;
            case 0x4D:
                {
                    var target = PopLocation();
                    var value = Pop();
                    output.Add(new ScoExpressionStatement("ProtectedSet(" + target.Text + ", " + value.Text + ")"));
                    break;
                }
            case 0x4E:
                break;
            default:
                // catch, throw and anything OpenIV never wrote out stay as ASM.
                output.Add(new ScoComment(ScoAsmListing.Line(program, op)));
                break;
        }
    }

    int PopCount() => Pop() is ScoIntConstant { Value: >= 0 and <= 4096 } count
        ? count.Value
        : throw new ScoDecompileException("A structure copy has no constant size.");

    void IntegerMath(ScoOp op)
    {
        var right = Pop();
        var left = Pop();
        // iadd of a constant to an address is a field access (OpenIV's TCodePointerToField / TCodeFieldFromPointer).
        if (op.Opcode == 0x01 && right is ScoIntConstant offset)
        {
            if (left is ScoAddress address)
            {
                Push(new ScoAddress(new ScoFieldLocation(address.Location, offset.Value)) { Type = ScoType.Pointer });
                return;
            }
            if (left.Type == ScoType.Pointer)
            {
                Push(new ScoAddress(new ScoPointerLocation(left, offset.Value)) { Type = ScoType.Pointer });
                return;
            }
        }
        Infer(left, ScoType.Int);
        Infer(right, ScoType.Int);
        string symbol = op.Opcode switch { 0x01 => " + ", 0x02 => " - ", 0x03 => " * ", 0x04 => " / ", _ => " mod " };
        Push(new ScoBinary(symbol, left, right) { Type = ScoType.Int });
    }

    void Compare(int kind, ScoType operands)
    {
        var right = Pop();
        var left = Pop();
        Infer(left, operands);
        Infer(right, operands);
        Push(new ScoBinary(compare[kind], left, right) { Type = ScoType.Boolean });
    }

    void Drop(List<ScoStatement> output)
    {
        var value = Pop();
        if (!value.Pure)
            output.Add(new ScoExpressionStatement(value.Text));
        // Dropping one slot of a vector-sized value leaves the rest of it.
        if (value.Size > 1)
            Push(new ScoRawExpression(value.Text) { Size = value.Size - 1, Type = value.Type });
    }

    void Call(string name, int arguments, int results, List<ScoStatement> output, ScoType type = ScoType.Unknown)
    {
        var values = PopSlots(arguments);
        if (type == ScoType.Unknown && results == 3)
            type = ScoType.Vector;
        var call = new ScoCall(name, values) { Size = Math.Max(results, 1), Type = type };
        if (results == 0)
            output.Add(new ScoExpressionStatement(call.Text));
        else
            Push(call);
    }

    void Return(ScoOp op, List<ScoStatement> output)
    {
        if (op.Results == 0)
        {
            output.Add(new ScoReturn(null));
            return;
        }
        var value = Group(PopSlots(op.Results), op.Results);
        if (value is ScoValue { Location: ScoVariableLocation { Variable: { Kind: ScoVariableKind.Frame } local } } &&
            local.Index >= function.Parameters && local.FixedName == null && frame.Values.All(v => v.FixedName != "Result"))
            local.FixedName = "Result";
        var type = value is ScoValue { Location: ScoVariableLocation located } ? located.Variable.Type : value.Type;
        if (returnType == ScoType.Unknown && type >= ScoType.Int)
            returnType = type;
        output.Add(new ScoReturn(value));
    }

    void StringOperation(ScoOp op, List<ScoStatement> output)
    {
        var target = PopLocation();
        var source = Pop();
        int size = op.Arguments;
        if (target is ScoVariableLocation buffer && buffer.Variable.Kind == ScoVariableKind.Frame && buffer.Variable.Type is ScoType.Unknown or ScoType.Char)
        {
            buffer.Variable.Type = ScoType.Char;
            buffer.Variable.Size = Math.Max(buffer.Variable.Size, Math.Max(1, size >> 2));
        }
        string number = size.ToString(CultureInfo.InvariantCulture);
        output.Add(new ScoExpressionStatement(op.Opcode switch
        {
            0x45 => $"StrCopy( {target.Text}, {source.Text}, {number} )",
            0x46 => $"string({target.Text}, {source.Text}, {number})",
            _ => $"ConcatString({target.Text}, {source.Text}, {number})",
        }));
        if (op.Opcode == 0x46)
            Infer(source, ScoType.Int);
    }

    // ---- text ----

    string Header()
    {
        var parameters = Enumerable.Range(0, function.Parameters).Select(i => Frame(i).Declaration);
        string returns = function.Returns == 0 ? "void" : ScoVariable.TypeName(returnType == ScoType.Unknown && function.Returns == 3 ? ScoType.Vector : returnType);
        return returns + " " + function.Name + "(" + string.Join(", ", parameters) + ")";
    }

    IReadOnlyList<string> Render(List<ScoStatement> body)
    {
        var lines = new List<string> { Header(), "{" };
        var locals = new List<string>();
        for (int slot = function.Parameters + 2; slot < function.FrameSize; slot++)
        {
            var variable = Frame(slot);
            locals.Add(Indent(1) + variable.Declaration + ";");
            slot += Math.Max(variable.Size, 1) - 1;
        }
        if (locals.Count > 0)
        {
            lines.AddRange(locals);
            lines.Add("");
        }
        Statements(body, 1, lines);
        lines.Add("}");
        return lines;
    }

    IReadOnlyList<string> RenderFallback(string reason)
    {
        var lines = new List<string> { Header(), "{", Indent(1) + "// " + reason };
        for (int i = function.First; i < function.End; i++)
        {
            var op = program.Ops[i];
            if (program.BranchTargets.Contains(op.Offset))
                lines.Add(Indent(1) + "// @" + op.Offset.ToString(CultureInfo.InvariantCulture) + ":");
            lines.Add(Indent(1) + "// " + ScoAsmListing.Line(program, op));
        }
        lines.Add("}");
        return lines;
    }

    static string Indent(int depth) => new(' ', 4 * depth);

    // An empty block prints a lone ";" as OpenIV's TRageBaseCodeBlock.GeneratedText does.
    static void Statements(List<ScoStatement> statements, int depth, List<string> lines)
    {
        if (statements.Count == 0)
            lines.Add(Indent(depth) + ";");
        foreach (var statement in statements)
            Statement(statement, depth, lines, "");
    }

    static void Statement(ScoStatement statement, int depth, List<string> lines, string prefix)
    {
        string indent = Indent(depth);
        switch (statement)
        {
            case ScoComment comment:
                lines.Add(indent + "// " + comment.Text);
                break;
            case ScoIf branch:
                lines.Add(indent + prefix + "if (" + branch.Condition.Text + ")");
                Block(branch.Then, depth, lines);
                if (branch.Else is { } otherwise)
                {
                    if (otherwise is [ScoIf chained])
                        Statement(chained, depth, lines, "else ");
                    else
                    {
                        lines.Add(indent + "else");
                        Block(otherwise, depth, lines);
                    }
                }
                break;
            case ScoWhile loop:
                lines.Add(indent + "while (" + (loop.Condition?.Text ?? "true") + ")");
                Block(loop.Body, depth, lines);
                break;
            case ScoSwitch choice:
                lines.Add(indent + "switch (" + choice.Value.Text + ")");
                lines.Add(indent + "{");
                foreach (var (labels, body) in choice.Cases)
                {
                    for (int i = 0; i < labels.Count - 1; i++)
                        lines.Add(Indent(depth + 1) + labels[i]);
                    string label = labels[^1];
                    if (body.Count == 1 && Simple(body[0]) is { } single)
                        lines.Add(Indent(depth + 1) + label + " " + single + ";");
                    else
                    {
                        lines.Add(Indent(depth + 1) + label);
                        if (body.Count == 0)
                            continue;
                        foreach (var inner in body)
                            Statement(inner, depth + 1, lines, "");
                    }
                }
                lines.Add(indent + "}");
                break;
            default:
                lines.Add(indent + Simple(statement) + ";");
                break;
        }
    }

    static void Block(List<ScoStatement> body, int depth, List<string> lines)
    {
        lines.Add(Indent(depth) + "{");
        Statements(body, depth + 1, lines);
        lines.Add(Indent(depth) + "}");
    }

    /// <summary>One-line statements; null for blocks and comments.</summary>
    static string? Simple(ScoStatement statement) => statement switch
    {
        ScoAssign assign => Assignment(assign),
        ScoExpressionStatement expression => expression.Text,
        ScoReturn { Value: null } => "return",
        ScoReturn value => "return " + value.Value!.Text,
        ScoBreak => "break",
        ScoContinue => "continue",
        _ => null,
    };

    // OpenIV's TCodePointerSet.Text: x++ and x-- for a step of 1, compound operators when the left side is the target.
    static string Assignment(ScoAssign assign)
    {
        string target = assign.Target.Text;
        if (assign.Value is ScoBinary { Symbol: " + " or " - " or " * " or " / " } math && math.Left.Text == target)
        {
            if (math.Right.Text == "1" && math.Symbol is " + " or " - ")
                return target + (math.Symbol == " + " ? "++" : "--");
            return target + " " + math.Symbol.Trim() + "= " + math.Right.Text;
        }
        return target + " = " + assign.Value.Text;
    }
}
