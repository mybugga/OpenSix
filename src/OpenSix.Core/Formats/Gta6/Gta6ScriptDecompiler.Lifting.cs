using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace OpenSix.Core.Formats.Gta6;

public sealed partial class Gta6ScriptDecompiler
{
    /// <summary>A basic block: its instructions, the statements they became and how it ends.</summary>
    sealed class Block(int index, int first, int end, int offset)
    {
        public int Index { get; } = index;
        public int First { get; } = first;
        public int End { get; } = end;
        public int Offset { get; } = offset;
        public List<ScriptStmt> Body { get; } = [];
        public BlockEnd Kind { get; set; } = BlockEnd.Fall;
        /// <summary>For <see cref="BlockEnd.Branch"/>: the jump is taken when this holds.</summary>
        public ScriptExpr? Condition { get; set; }
        public ScriptExpr? SwitchValue { get; set; }
        /// <summary>The jump target (or each switch case's), as block indices; -1 for a target outside the function.</summary>
        public int Target { get; set; } = -1;
        public int TargetOffset { get; set; }
        public int[] Cases { get; set; } = [];
        public int[] CaseOffsets { get; set; } = [];
        public List<int> Predecessors { get; } = [];
        /// <summary>Slot widths of the values the stack holds on entry (named s_depth), or null when not yet known.</summary>
        public List<int>? EntryLayout { get; set; }
        public bool Lifted { get; set; }
    }

    enum BlockEnd
    {
        /// <summary>Runs on into the next block.</summary>
        Fall,
        /// <summary>Always jumps to the target.</summary>
        Jump,
        /// <summary>Jumps to the target when the condition holds, else runs on.</summary>
        Branch,
        /// <summary>Jumps to case n; out of range runs on.</summary>
        Switch,
        /// <summary>Returns (the return is a statement in the body).</summary>
        Exit,
    }

    /// <summary>A value on the evaluation stack and the slots it takes; an elastic one takes as many as its consumer.</summary>
    sealed class Entry(ScriptExpr value, int slots, bool elastic = false)
    {
        public ScriptExpr Value { get; set; } = value;
        public int Slots { get; set; } = slots;
        public bool Elastic { get; set; } = elastic;
    }

    /// <summary>A decompiled function, ready to print.</summary>
    sealed class FunctionText(string name, string signature, List<string> notes, List<ScriptStmt> body, bool structured)
    {
        public string Name { get; } = name;
        public bool Structured { get; } = structured;

        public void Write(StringBuilder text)
        {
            foreach (var note in notes)
                text.Append("    // ").Append(note).Append('\n');
            text.Append("    ").Append(signature).Append('\n');
            IfStmt.WriteBlock(text, body, 1);
            text.Append('\n');
        }
    }

    FunctionText DecompileFunction(int startOffset, int endOffset)
    {
        int first = indexOfOffset[startOffset];
        int end = first;
        while (end < code.Count && code[end].Offset < endOffset)
            end++;
        var function = new FunctionLifter(this, first, end);
        return function.Run();
    }

    /// <summary>Lifts one function: blocks, stack simulation, then structuring.</summary>
    sealed partial class FunctionLifter
    {
        readonly Gta6ScriptDecompiler owner;
        readonly Gta6Script script;
        readonly int first, end;
        readonly List<Block> blocks = [];
        readonly Dictionary<int, int> blockAt = [];
        readonly byte[] ops = new byte[16];
        readonly List<Entry> stack = [];
        List<ScriptStmt> body = [];
        Block current = null!;
        int temps, parameters, locals, results;
        bool hasThis;

        public FunctionLifter(Gta6ScriptDecompiler owner, int first, int end)
        {
            this.owner = owner;
            script = owner.script;
            this.first = first;
            this.end = end;
        }

        List<Gta6ScriptInstruction> Code => owner.code;

        public FunctionText Run()
        {
            int startOffset = Code[first].Offset;
            ReadPrologue();
            BuildBlocks();
            // Blocks are lifted in the order control reaches them, so each knows the stack it starts with (a loop body
            // laid out before its condition is reached through the condition).
            var queue = new Queue<int>();
            var queued = new bool[blocks.Count];
            for (int start = 0; start < blocks.Count; start++)
            {
                if (queued[start])
                    continue;
                queued[start] = true;
                queue.Enqueue(start);
                while (queue.Count > 0)
                {
                    var block = blocks[queue.Dequeue()];
                    Lift(block);
                    foreach (int successor in Successors(block))
                        if (!queued[successor])
                        {
                            queued[successor] = true;
                            queue.Enqueue(successor);
                        }
                }
            }
            var statements = Structure(out bool structured);
            string name = owner.FunctionName(startOffset);
            var signature = new StringBuilder();
            signature.Append(results == 0 ? "void " : "var ").Append(name).Append('(');
            // An instance method's first slot is its object, this.
            for (int i = hasThis ? 1 : 0; i < parameters; i++)
                signature.Append(i == (hasThis ? 1 : 0) ? "" : ", ").Append("var arg_").Append(i.ToString(CultureInfo.InvariantCulture));
            signature.Append(')');
            return new FunctionText(name, signature.ToString(), [owner.Describe(startOffset, parameters, locals, results)], statements, structured);
        }

        void ReadPrologue()
        {
            var instruction = Code[first];
            if (instruction.Opcode is 131 or 132 or 398)
            {
                Read(instruction);
                parameters = instruction.Opcode == 398 ? ops[0] : ops[0] >> 4;
                locals = instruction.Opcode == 398 ? U16(1) : ops[0] & 15;
            }
            for (int i = first; i < end; i++)
            {
                int opcode = Code[i].Opcode;
                if (opcode is 61 or 63 or 85 or 87)
                    hasThis = true;
                if (opcode is 144 or 145 or 146 && results == 0)
                {
                    Read(Code[i]);
                    results = opcode == 145 ? 1 : opcode == 146 ? ops[0] : 0;
                }
            }
            if (parameters == 0)
                hasThis = false;
        }

        void BuildBlocks()
        {
            var leaders = new SortedSet<int> { first };
            for (int i = first; i < end; i++)
            {
                var instruction = Code[i];
                int opcode = instruction.Opcode;
                bool branch = Gta6ScriptOpcodes.IsBranch(opcode);
                if (branch || opcode == 158)
                {
                    Read(instruction);
                    foreach (int target in Targets(instruction))
                        if (owner.indexOfOffset.TryGetValue(target, out int index) && index >= first && index < end)
                            leaders.Add(index);
                }
                if ((branch || opcode == 158 || Gta6ScriptOpcodes.EndsBlock(opcode)) && i + 1 < end)
                    leaders.Add(i + 1);
            }
            var starts = leaders.ToArray();
            for (int b = 0; b < starts.Length; b++)
            {
                var block = new Block(b, starts[b], b + 1 < starts.Length ? starts[b + 1] : end, Code[starts[b]].Offset);
                blocks.Add(block);
                blockAt[block.Offset] = b;
            }
            // Ends and edges.
            foreach (var block in blocks)
            {
                var last = Code[block.End - 1];
                int opcode = last.Opcode;
                Read(last);
                if (opcode is 156 or 157)
                    SetTarget(block, BlockEnd.Jump, Gta6Script.BranchTarget(last, ops));
                else if (Gta6ScriptOpcodes.IsBranch(opcode))
                    SetTarget(block, BlockEnd.Branch, Gta6Script.BranchTarget(last, ops));
                else if (opcode == 158)
                {
                    block.Kind = BlockEnd.Switch;
                    block.CaseOffsets = script.SwitchTargets(last, ops.AsSpan(0, last.Length - 2));
                    block.Cases = block.CaseOffsets.Select(offset => blockAt.GetValueOrDefault(offset, -1)).ToArray();
                }
                else if (Gta6ScriptOpcodes.EndsBlock(opcode))
                    block.Kind = BlockEnd.Exit;
            }
            foreach (var block in blocks)
                foreach (int successor in Successors(block))
                    blocks[successor].Predecessors.Add(block.Index);
        }

        void SetTarget(Block block, BlockEnd kind, int offset)
        {
            block.Kind = kind;
            block.TargetOffset = offset;
            block.Target = blockAt.GetValueOrDefault(offset, -1);
        }

        IEnumerable<int> Targets(Gta6ScriptInstruction instruction) => instruction.Opcode == 158
            ? script.SwitchTargets(instruction, ops.AsSpan(0, instruction.Length - 2))
            : [Gta6Script.BranchTarget(instruction, ops)];

        /// <summary>Blocks control can go to from the end of <paramref name="block"/>.</summary>
        IEnumerable<int> Successors(Block block)
        {
            if (block.Kind is BlockEnd.Fall or BlockEnd.Branch or BlockEnd.Switch && block.Index + 1 < blocks.Count)
                yield return block.Index + 1;
            if (block.Kind is BlockEnd.Jump or BlockEnd.Branch && block.Target >= 0)
                yield return block.Target;
            if (block.Kind == BlockEnd.Switch)
                foreach (int target in block.Cases.Where(target => target >= 0).Distinct())
                    yield return target;
        }

        void Read(Gta6ScriptInstruction instruction)
        {
            Array.Clear(ops);
            script.ReadOperands(instruction, ops.AsSpan(0, instruction.Length - 2));
        }

        int U16(int at) => BinaryPrimitives.ReadUInt16LittleEndian(ops.AsSpan(at));
        int I32(int at) => BinaryPrimitives.ReadInt32LittleEndian(ops.AsSpan(at));
        uint U32(int at) => BinaryPrimitives.ReadUInt32LittleEndian(ops.AsSpan(at));
        float F32(int at) => BinaryPrimitives.ReadSingleLittleEndian(ops.AsSpan(at));
        static int SlotsOf(int bytes) => Math.Max(1, (bytes + 7) / 8);

        // ---- the stack ----

        int Depth => stack.Sum(entry => entry.Slots);

        void Push(ScriptExpr value, int slots = 1, bool elastic = false) => stack.Add(new Entry(value, slots, elastic));

        /// <summary>Takes values worth <paramref name="slots"/> slots off the stack, in the order they were pushed.</summary>
        List<ScriptExpr> PopEntries(int slots, bool arguments = false) => TakeEntries(slots, arguments).ConvertAll(entry => entry.Value);

        /// <summary>Takes stack entries worth <paramref name="slots"/> slots, splitting a wider one if the count ends inside it.</summary>
        /// <param name="arguments">The slots are a call's arguments, so a value of unknown width shares them with the values under it.</param>
        List<Entry> TakeEntries(int slots, bool arguments = false)
        {
            var taken = new List<Entry>();
            int remaining = slots;
            bool empty = false;
            while (remaining > 0)
            {
                if (stack.Count == 0)
                {
                    empty = true;
                    taken.Add(new Entry(new NameExpr("__stack_empty"), 1));
                    remaining--;
                    continue;
                }
                var top = stack[^1];
                if (top.Elastic)
                {
                    // A value of unknown width takes what the consumer needs beyond the values under it (the stack is
                    // usually empty under a call's arguments).
                    int below = 0;
                    if (arguments)
                        for (int i = 0; i < stack.Count - 1; i++)
                            below += stack[i].Slots;
                    top.Slots = Math.Max(1, remaining - below);
                    top.Elastic = false;
                }
                if (top.Slots <= remaining)
                {
                    stack.RemoveAt(stack.Count - 1);
                    taken.Add(top);
                    remaining -= top.Slots;
                    continue;
                }
                // The consumer takes the upper part of a wider value.
                Materialize(stack.Count - 1);
                int keep = top.Slots - remaining;
                taken.Add(new Entry(Slice(top.Value, keep, remaining), remaining));
                top.Value = Slice(top.Value, 0, keep);
                top.Slots = keep;
                remaining = 0;
            }
            if (empty)
                Issue("a value is taken from an empty stack");
            taken.Reverse();
            return taken;
        }

        /// <summary>Part of a multi-slot value: for a variable, the variable of that slot (local_5's second slot is
        /// local_6).</summary>
        static ScriptExpr Slice(ScriptExpr value, int from, int count)
        {
            if (value is NameExpr { Name: var name } && name.LastIndexOf('_') is var underscore and > 0 &&
                name[..underscore] is "local" or "arg" &&
                int.TryParse(name.AsSpan(underscore + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int slot))
                return new NameExpr(name[..(underscore + 1)] + (slot + from).ToString(CultureInfo.InvariantCulture));
            return new CallExpr("slots", [value, new ConstantExpr(from, 4), new ConstantExpr(count, 4)], effects: false);
        }

        ScriptExpr Pop() => PopValue(1);

        /// <summary>One value of <paramref name="slots"/> slots; several narrower values are shown as pack(...).</summary>
        ScriptExpr PopValue(int slots)
        {
            var values = PopEntries(slots);
            return values.Count == 1 ? values[0] : new CallExpr("pack", values, effects: false);
        }

        /// <summary>Replaces a stack value that has effects or is costly to repeat with a temporary.</summary>
        ScriptExpr Materialize(int index)
        {
            var entry = stack[index];
            if (entry.Value.IsSimple)
                return entry.Value;
            var temp = NewTemp();
            body.Add(new AssignStmt(temp, entry.Value));
            entry.Value = temp;
            return temp;
        }

        NameExpr NewTemp() => new("t_" + (temps++).ToString(CultureInfo.InvariantCulture));

        /// <summary>Adds a statement, first saving stack values it could change or that must be evaluated before it.</summary>
        void Emit(ScriptStmt statement, string? writesVariable = null, bool writesMemory = true)
        {
            int highest = -1;
            for (int i = 0; i < stack.Count; i++)
            {
                var value = stack[i].Value;
                if (value.HasEffects || (writesMemory && value.ReadsMemory) || (writesVariable != null && value.Reads(writesVariable)))
                    highest = i;
            }
            for (int i = 0; i <= highest; i++)
                Materialize(i);
            body.Add(statement);
        }

        void Issue(string message)
        {
            // Code nothing reaches (padding after a return) is shown as it is, without counting its stack.
            if (current.Index > 0 && current.Predecessors.Count == 0)
                return;
            owner.stackIssues++;
            body.Add(new LineStmt("/* stack: " + message + " */"));
        }

        // ---- per block ----

        void Lift(Block block)
        {
            current = block;
            body = block.Body;
            stack.Clear();
            if (block.EntryLayout is { } layout)
            {
                int depth = 0;
                foreach (int slots in layout)
                {
                    Push(new NameExpr(StackName(depth)), slots);
                    depth += slots;
                }
            }
            for (int i = block.First; i < block.End; i++)
            {
                Read(Code[i]);
                LiftInstruction(i);
            }
            if (block.Index > 0 && block.Predecessors.Count == 0 && body.Count > 0)
                body.Insert(0, new LineStmt("// not reached from the code before it"));
            block.Lifted = true;
            CarryStack(block);
        }

        static string StackName(int depth) => "s_" + depth.ToString(CultureInfo.InvariantCulture);

        /// <summary>Values left on the stack at the end of a block go to the s_depth variables its successors start with.</summary>
        void CarryStack(Block block)
        {
            if (block.Kind == BlockEnd.Exit)
            {
                stack.Clear();
                return;
            }
            // A value of unknown width takes the width that makes this path meet the stack another path brought.
            if (stack.Count(entry => entry.Elastic) == 1 &&
                Successors(block).Select(successor => blocks[successor].EntryLayout?.Sum()).FirstOrDefault(sum => sum != null) is int expected)
            {
                var elastic = stack.First(entry => entry.Elastic);
                elastic.Slots = Math.Max(1, expected - stack.Where(entry => entry != elastic).Sum(entry => entry.Slots));
                elastic.Elastic = false;
            }
            var layout = stack.Select(entry => entry.Slots).ToList();
            if (stack.Count > 0)
            {
                // The branch condition is evaluated after these assignments: keep it from seeing the new values.
                int depth = 0;
                var assigned = new List<(string Name, ScriptExpr Value)>();
                foreach (var entry in stack)
                {
                    string name = StackName(depth);
                    if (entry.Value is not NameExpr { Name: var existing } || existing != name)
                        assigned.Add((name, entry.Value));
                    depth += entry.Slots;
                }
                foreach (var condition in new[] { block.Condition, block.SwitchValue })
                    if (condition != null && assigned.Any(pair => condition.Reads(pair.Name)))
                    {
                        var temp = NewTemp();
                        body.Add(new AssignStmt(temp, condition));
                        if (block.Condition == condition)
                            block.Condition = temp;
                        else
                            block.SwitchValue = temp;
                    }
                foreach (var (name, value) in assigned)
                    body.Add(new AssignStmt(new NameExpr(name), value));
                stack.Clear();
            }
            foreach (int successor in Successors(block))
            {
                var next = blocks[successor];
                if (next.EntryLayout == null && !next.Lifted)
                    next.EntryLayout = layout.Count == 0 ? null : layout;
                else if ((next.EntryLayout?.Sum() ?? 0) != layout.Sum())
                    Issue("paths meet with " + (next.EntryLayout?.Sum() ?? 0).ToString(CultureInfo.InvariantCulture) + " and " +
                        layout.Sum().ToString(CultureInfo.InvariantCulture) + " values at L_" + next.Offset.ToString("X8", CultureInfo.InvariantCulture));
            }
        }
    }

    /// <summary>The comment above a function: where it is, its frame, and what the method record says.</summary>
    string Describe(int offset, int parameters, int locals, int results)
    {
        var inv = CultureInfo.InvariantCulture;
        var text = new StringBuilder();
        text.Append(offset.ToString("X8", inv)).Append(": ").Append(parameters.ToString(inv)).Append(parameters == 1 ? " parameter slot, " : " parameter slots, ")
            .Append(locals.ToString(inv)).Append(locals == 1 ? " local slot" : " local slots");
        if (results > 1)
            text.Append(", returns ").Append(results.ToString(inv)).Append(" slots");
        if (methodAt.TryGetValue(offset, out var method))
            text.Append("; method ").Append(TypeName(method.Owner)).Append("::").Append(names?.Method(method.NameHash) ?? Hex(method.NameHash));
        if (entryNames.TryGetValue(offset, out var entry))
            text.Append("; entry point ").Append(entry);
        return text.ToString();
    }
}
