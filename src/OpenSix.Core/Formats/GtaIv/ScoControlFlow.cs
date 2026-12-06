namespace OpenSix.Core.Formats.GtaIv;

/// <summary>A pattern the structurer or the expression builder cannot express; the function falls back to ASM comments.</summary>
internal sealed class ScoDecompileException(string message) : Exception(message);

internal enum ScoTerminator
{
    FallThrough,
    Jump,
    Conditional,
    Switch,
    Return,
}

internal sealed class ScoBlock
{
    public required int Id { get; init; }
    public required int First { get; init; }
    public required int Last { get; init; }
    public ScoTerminator Terminator { get; set; }
    /// <summary>The block execution continues in after the last instruction, or -1.</summary>
    public int Next { get; set; } = -1;
    /// <summary>The jump target block, -1 when it lies outside the function, or -2 without a jump.</summary>
    public int Target { get; set; } = -2;
    public List<(int? Value, int Block)> Cases { get; } = [];
    public List<int> Successors { get; } = [];
    public List<int> Predecessors { get; } = [];
    /// <summary>The target leaves the function, so the structurer has to leave it as a jump.</summary>
    public bool ExternalTarget { get; set; }
}

internal abstract class ScoFlowNode;

/// <summary>Straight-line instructions of a block. Jumps the structure absorbed are left out.</summary>
internal sealed class ScoBlockFlow(ScoBlock block, bool includeTerminator) : ScoFlowNode
{
    public ScoBlock Block { get; } = block;
    public bool IncludeTerminator { get; } = includeTerminator;
}

/// <summary>if/else on the condition the block before it leaves on the stack. jf runs Then when it is true.</summary>
internal sealed class ScoIfFlow(ScoOp branch, List<ScoFlowNode> then, List<ScoFlowNode>? otherwise, bool invert) : ScoFlowNode
{
    public ScoOp Branch { get; } = branch;
    public List<ScoFlowNode> Then { get; } = then;
    public List<ScoFlowNode>? Else { get; } = otherwise;
    /// <summary>Then runs when the jump is taken (an early break or continue on the jump target).</summary>
    public bool Invert { get; } = invert;
}

internal sealed class ScoLoopFlow(ScoBlock header, ScoOp? exitBranch, bool exitOnTaken, List<ScoFlowNode> body) : ScoFlowNode
{
    public ScoBlock Header { get; } = header;
    /// <summary>The header's jf or jt that leaves the loop, or null for an endless loop.</summary>
    public ScoOp? ExitBranch { get; } = exitBranch;
    /// <summary>The loop ends when the exit branch is taken (the usual while form), rather than when it falls through.</summary>
    public bool ExitOnTaken { get; } = exitOnTaken;
    public List<ScoFlowNode> Body { get; } = body;
}

internal sealed record ScoSwitchCase(List<int?> Values, List<ScoFlowNode> Body);

internal sealed class ScoSwitchFlow(ScoOp branch, List<ScoSwitchCase> cases) : ScoFlowNode
{
    public ScoOp Branch { get; } = branch;
    public List<ScoSwitchCase> Cases { get; } = cases;
}

internal enum ScoJumpKind
{
    Break,
    Continue,
    Goto,
}

internal sealed class ScoJumpFlow(ScoJumpKind kind, int address) : ScoFlowNode
{
    public ScoJumpKind Kind { get; } = kind;
    public int Address { get; } = address;
}

/// <summary>A block the structure never reached, kept so no code silently disappears.</summary>
internal sealed class ScoOrphanFlow(ScoBlock block) : ScoFlowNode
{
    public ScoBlock Block { get; } = block;
}

/// <summary>
/// Splits a function into basic blocks and recovers if/else, while and switch from them using post-dominators.
/// Jumps that leave every construct become goto nodes, which the printers show as inline ASM comments.
/// </summary>
internal sealed class ScoControlFlow
{
    const int None = -2;
    const int Exit = -1;
    const int MaxDepth = 256;

    readonly ScoProgram program;
    readonly ScoFunction function;
    readonly List<ScoBlock> blocks = [];
    readonly int[] blockOfOp;
    int[] postDominator = [];
    bool[] emitted = [];
    int depth;

    public IReadOnlyList<ScoBlock> Blocks => blocks;

    public ScoControlFlow(ScoProgram program, ScoFunction function)
    {
        this.program = program;
        this.function = function;
        blockOfOp = new int[function.End - function.First];
        BuildBlocks();
        ComputePostDominators();
    }

    ScoOp Op(int index) => program.Ops[index];

    int BlockAt(uint address)
    {
        if (program.IndexOf(address) is not int index || index < function.First || index >= function.End)
            return Exit;
        return blockOfOp[index - function.First];
    }

    void BuildBlocks()
    {
        var leaders = new SortedSet<int> { function.First };
        for (int i = function.First; i < function.End; i++)
        {
            var op = Op(i);
            foreach (var branch in op.Source.Branches)
                if (program.IndexOf(branch.Address) is int target && target >= function.First && target < function.End)
                    leaders.Add(target);
            if ((op.IsJump || op.Opcode is 0x30 or 0x42) && i + 1 < function.End)
                leaders.Add(i + 1);
        }
        var starts = leaders.ToList();
        for (int b = 0; b < starts.Count; b++)
        {
            int first = starts[b];
            int last = (b + 1 < starts.Count ? starts[b + 1] : function.End) - 1;
            blocks.Add(new ScoBlock { Id = b, First = first, Last = last });
            for (int i = first; i <= last; i++)
                blockOfOp[i - function.First] = b;
        }
        foreach (var block in blocks)
        {
            var last = Op(block.Last);
            block.Next = block.Id + 1 < blocks.Count ? block.Id + 1 : Exit;
            switch (last.Opcode)
            {
                case 0x22:
                    block.Terminator = ScoTerminator.Jump;
                    block.Target = BlockAt(last.Target);
                    break;
                case 0x23 or 0x24:
                    block.Terminator = ScoTerminator.Conditional;
                    block.Target = BlockAt(last.Target);
                    break;
                case 0x42:
                    block.Terminator = ScoTerminator.Switch;
                    foreach (var branch in last.Source.Branches)
                        block.Cases.Add((branch.CaseValue, BlockAt(branch.Address)));
                    break;
                case 0x30:
                    block.Terminator = ScoTerminator.Return;
                    break;
                default:
                    block.Terminator = ScoTerminator.FallThrough;
                    break;
            }
            if (block.Terminator is ScoTerminator.Jump or ScoTerminator.Conditional && block.Target == Exit)
                block.ExternalTarget = true;
            if (block.Terminator is ScoTerminator.FallThrough or ScoTerminator.Conditional or ScoTerminator.Switch && block.Next >= 0)
                block.Successors.Add(block.Next);
            if (block.Terminator is ScoTerminator.Jump or ScoTerminator.Conditional && block.Target >= 0)
                block.Successors.Add(block.Target);
            foreach (var (_, target) in block.Cases)
            {
                if (target >= 0)
                    block.Successors.Add(target);
                else
                    block.ExternalTarget = true;
            }
        }
        foreach (var block in blocks)
            foreach (int successor in block.Successors.Distinct())
                blocks[successor].Predecessors.Add(block.Id);
    }

    // Cooper, Harvey and Kennedy's iterative dominator algorithm on the reversed graph with a virtual exit node.
    void ComputePostDominators()
    {
        int count = blocks.Count;
        int exit = count;
        var exitPredecessors = blocks.Where(b => b.Successors.Count == 0 || b.ExternalTarget || b.Terminator == ScoTerminator.Return)
            .Select(b => b.Id).ToList();
        // Endless loops never reach the exit: tie the last block that cannot to it, until every block can.
        while (true)
        {
            var reaches = new bool[count];
            var work = new Stack<int>(exitPredecessors);
            foreach (int b in exitPredecessors)
                reaches[b] = true;
            while (work.Count > 0)
                foreach (int p in blocks[work.Pop()].Predecessors)
                    if (!reaches[p])
                    {
                        reaches[p] = true;
                        work.Push(p);
                    }
            int stuck = Array.LastIndexOf(reaches, false);
            if (stuck < 0)
                break;
            exitPredecessors.Add(stuck);
        }

        IEnumerable<int> reverseSuccessors(int node) => node == exit ? exitPredecessors : blocks[node].Predecessors;
        IEnumerable<int> reversePredecessors(int node) =>
            exitPredecessors.Contains(node) ? blocks[node].Successors.Append(exit) : blocks[node].Successors;

        var order = new List<int>(count + 1);
        var visited = new bool[count + 1];
        var stack = new Stack<(int Node, IEnumerator<int> Next)>();
        visited[exit] = true;
        stack.Push((exit, reverseSuccessors(exit).GetEnumerator()));
        while (stack.Count > 0)
        {
            var (node, next) = stack.Peek();
            if (next.MoveNext())
            {
                int child = next.Current;
                if (!visited[child])
                {
                    visited[child] = true;
                    stack.Push((child, reverseSuccessors(child).GetEnumerator()));
                }
            }
            else
            {
                stack.Pop();
                order.Add(node);
            }
        }
        var position = new int[count + 1];
        for (int i = 0; i < order.Count; i++)
            position[order[i]] = i;
        var dominator = Enumerable.Repeat(-1, count + 1).ToArray();
        dominator[exit] = exit;
        bool changed = true;
        while (changed)
        {
            changed = false;
            for (int i = order.Count - 2; i >= 0; i--)
            {
                int node = order[i];
                int candidate = -1;
                foreach (int p in reversePredecessors(node).Distinct())
                {
                    if (dominator[p] < 0)
                        continue;
                    if (candidate < 0)
                    {
                        candidate = p;
                        continue;
                    }
                    int a = p, b = candidate;
                    while (a != b)
                    {
                        while (position[a] < position[b])
                            a = dominator[a];
                        while (position[b] < position[a])
                            b = dominator[b];
                    }
                    candidate = a;
                }
                if (candidate >= 0 && dominator[node] != candidate)
                {
                    dominator[node] = candidate;
                    changed = true;
                }
            }
        }
        postDominator = new int[count];
        for (int b = 0; b < count; b++)
            postDominator[b] = dominator[b] is int d && d >= 0 && d != exit ? d : Exit;
    }

    sealed record Context(int Stop, int LoopHeader, int LoopExit, int SwitchExit, HashSet<int>? CaseTargets);

    /// <summary>The structured body of the function, followed by any blocks the structure did not reach.</summary>
    public List<ScoFlowNode> Structure()
    {
        emitted = new bool[blocks.Count];
        var nodes = blocks.Count == 0 ? [] : Walk(0, new Context(None, None, None, None, null));
        foreach (var block in blocks)
            if (!emitted[block.Id])
                nodes.Add(new ScoOrphanFlow(block));
        return nodes;
    }

    // A block that only jumps on stands for its target, so switch cases and defaults line up with the code they run.
    int Resolve(int block)
    {
        for (int guard = 0; guard < 16 && block >= 0; guard++)
        {
            var b = blocks[block];
            if (b.First != b.Last || b.Terminator != ScoTerminator.Jump || b.Target < 0 || b.Target == block)
                break;
            block = b.Target;
        }
        return block;
    }

    bool IsLoopHeader(int block) => blocks[block].Predecessors.Any(p => p >= block);

    int AddressOf(int block) => block >= 0 ? Op(blocks[block].First).Offset : -1;

    List<ScoFlowNode> Walk(int start, Context context, bool loopEntry = false)
    {
        if (++depth > MaxDepth)
            throw new ScoDecompileException("The control flow nests too deeply.");
        try
        {
            var nodes = new List<ScoFlowNode>();
            int b = start;
            bool first = true;
            while (b >= 0)
            {
                if (!(first && loopEntry))
                {
                    if (b == context.Stop)
                        break;
                    if (b == context.LoopHeader)
                    {
                        nodes.Add(new ScoJumpFlow(ScoJumpKind.Continue, AddressOf(b)));
                        break;
                    }
                    if (b == context.LoopExit || b == context.SwitchExit)
                    {
                        nodes.Add(new ScoJumpFlow(ScoJumpKind.Break, AddressOf(b)));
                        break;
                    }
                    if (context.CaseTargets?.Contains(b) == true)
                        break;
                    if (emitted[b])
                    {
                        nodes.Add(new ScoJumpFlow(ScoJumpKind.Goto, AddressOf(b)));
                        break;
                    }
                    if (IsLoopHeader(b))
                    {
                        var (loop, after) = BuildLoop(b, context);
                        nodes.Add(loop);
                        b = after;
                        first = false;
                        continue;
                    }
                }
                first = false;
                emitted[b] = true;
                var block = blocks[b];
                switch (block.Terminator)
                {
                    case ScoTerminator.Return:
                        nodes.Add(new ScoBlockFlow(block, includeTerminator: true));
                        return nodes;
                    case ScoTerminator.FallThrough:
                        nodes.Add(new ScoBlockFlow(block, includeTerminator: true));
                        b = block.Next;
                        break;
                    case ScoTerminator.Jump:
                        nodes.Add(new ScoBlockFlow(block, includeTerminator: false));
                        if (block.Target < 0)
                        {
                            nodes.Add(new ScoJumpFlow(ScoJumpKind.Goto, (int)Op(block.Last).Target));
                            return nodes;
                        }
                        b = block.Target;
                        break;
                    case ScoTerminator.Conditional:
                        nodes.Add(new ScoBlockFlow(block, includeTerminator: false));
                        b = Conditional(block, context, nodes);
                        break;
                    case ScoTerminator.Switch:
                        nodes.Add(new ScoBlockFlow(block, includeTerminator: false));
                        b = Switch(block, context, nodes);
                        break;
                }
            }
            return nodes;
        }
        finally
        {
            depth--;
        }
    }

    int Conditional(ScoBlock block, Context context, List<ScoFlowNode> nodes)
    {
        var branch = Op(block.Last);
        if (block.Target < 0)
        {
            nodes.Add(new ScoIfFlow(branch, [new ScoJumpFlow(ScoJumpKind.Goto, (int)branch.Target)], null, invert: true));
            return block.Next;
        }
        int taken = block.Target, fallThrough = block.Next;
        // A jump straight to the loop exit, loop header or switch end is an early break or continue.
        if (taken != context.Stop && (taken == context.LoopExit || taken == context.SwitchExit || taken == context.LoopHeader))
        {
            var kind = taken == context.LoopHeader ? ScoJumpKind.Continue : ScoJumpKind.Break;
            nodes.Add(new ScoIfFlow(branch, [new ScoJumpFlow(kind, AddressOf(taken))], null, invert: true));
            return fallThrough;
        }
        int follow = postDominator[block.Id];
        var inner = context with { Stop = follow };
        var then = Walk(fallThrough, inner);
        if (taken == follow)
        {
            nodes.Add(new ScoIfFlow(branch, then, null, invert: false));
            return follow;
        }
        if (follow == Exit && EndsTerminal(then) && !emitted[taken])
        {
            // The then branch returns: what follows it is the rest of the function rather than an else.
            nodes.Add(new ScoIfFlow(branch, then, null, invert: false));
            return taken;
        }
        var otherwise = Walk(taken, inner);
        nodes.Add(new ScoIfFlow(branch, then, otherwise, invert: false));
        return follow;
    }

    static bool EndsTerminal(List<ScoFlowNode> nodes) => nodes.Count > 0 && nodes[^1] switch
    {
        ScoBlockFlow flow => flow.Block.Terminator == ScoTerminator.Return,
        ScoJumpFlow => true,
        ScoIfFlow { Else: { } otherwise } branch => EndsTerminal(branch.Then) && EndsTerminal(otherwise),
        _ => false,
    };

    int Switch(ScoBlock block, Context context, List<ScoFlowNode> nodes)
    {
        var branch = Op(block.Last);
        int follow = postDominator[block.Id];
        int fallThrough = block.Next >= 0 ? Resolve(block.Next) : Exit;
        var groups = new List<(int Block, List<int?> Values)>();
        foreach (var (value, target) in block.Cases)
        {
            int resolved = Resolve(target);
            var group = groups.FindIndex(g => g.Block == resolved);
            if (group < 0)
                groups.Add((resolved, [value]));
            else
                groups[group].Values.Add(value);
        }
        if (fallThrough >= 0 && fallThrough != follow)
        {
            int group = groups.FindIndex(g => g.Block == fallThrough);
            if (group < 0)
                groups.Add((fallThrough, [null]));
            else
                groups[group].Values.Add(null);
        }
        // The jump-only default block belongs to the switch once its target stands in for it.
        if (block.Next >= 0 && fallThrough != block.Next)
            emitted[block.Next] = true;
        var ordered = groups.Where(g => g.Values.Any(v => v != null)).OrderBy(g => g.Block < 0 ? int.MaxValue : g.Block)
            .Concat(groups.Where(g => g.Values.All(v => v == null))).ToList();
        var targets = ordered.Select(g => g.Block).Where(t => t >= 0).ToHashSet();
        var cases = new List<ScoSwitchCase>();
        foreach (var (target, values) in ordered)
        {
            List<ScoFlowNode> body;
            if (target < 0)
                body = [new ScoJumpFlow(ScoJumpKind.Goto, -1)];
            else if (target == follow)
                body = [new ScoJumpFlow(ScoJumpKind.Break, AddressOf(follow))];
            else
                body = Walk(target, new Context(None, context.LoopHeader, None, follow, targets.Where(t => t != target).ToHashSet()));
            cases.Add(new ScoSwitchCase(values, body));
        }
        nodes.Add(new ScoSwitchFlow(branch, cases));
        return follow;
    }

    (ScoFlowNode Loop, int After) BuildLoop(int header, Context context)
    {
        var block = blocks[header];
        int latch = block.Predecessors.Where(p => p >= header).Max();
        bool inside(int b) => b >= header && b <= latch;
        if (block.Terminator == ScoTerminator.Conditional && block.Target >= 0 && inside(block.Next) != inside(block.Target))
        {
            emitted[header] = true;
            bool exitOnTaken = !inside(block.Target);
            int exit = exitOnTaken ? block.Target : block.Next;
            int entry = exitOnTaken ? block.Next : block.Target;
            var body = Walk(entry, new Context(header, header, exit, None, null));
            return (new ScoLoopFlow(block, Op(block.Last), exitOnTaken, body), exit);
        }
        // An endless loop leaves through jumps: the first block after it that a jump inside reaches is its exit.
        int after = Exit;
        var exits = blocks.Where(b => inside(b.Id)).SelectMany(b => b.Successors).Where(s => !inside(s)).ToList();
        if (exits.Count > 0)
            after = exits.Contains(latch + 1) ? latch + 1 : exits.Where(s => s > latch).DefaultIfEmpty(exits.Min()).Min();
        var loopBody = Walk(header, new Context(header, header, after, None, null), loopEntry: true);
        return (new ScoLoopFlow(block, null, true, loopBody), after);
    }
}
