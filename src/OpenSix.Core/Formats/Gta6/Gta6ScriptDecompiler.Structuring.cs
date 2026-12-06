using System.Globalization;

namespace OpenSix.Core.Formats.Gta6;

public sealed partial class Gta6ScriptDecompiler
{
    sealed partial class FunctionLifter
    {
        /// <summary>Where break and continue go inside the innermost loop or switch (block indices, -1 for none).</summary>
        readonly record struct Flow(int Continue, int Break);

        readonly HashSet<string> usedLabels = [];
        bool[] alive = [];
        int[] fallTo = [];
        List<int>[] predecessors = [];
        int gotos;

        /// <summary>Turns the lifted blocks into if/else, loops and switches. Code laid out the way the C# compiler emits it
        /// (if bodies after their test, while loops entered at a condition at the bottom, switch cases in order) becomes
        /// structured; anything else keeps a label and a goto, so no path is lost.</summary>
        List<ScriptStmt> Structure(out bool structured)
        {
            alive = Enumerable.Repeat(true, blocks.Count).ToArray();
            fallTo = Enumerable.Range(1, blocks.Count).ToArray();
            MergeConditions();
            ComputePredecessors();
            var statements = Emit(0, blocks.Count, -1, new Flow(-1, -1));
            statements = Clean(statements);
            structured = gotos == 0;
            return statements;
        }

        IEnumerable<int> Edges(int index)
        {
            var block = blocks[index];
            if (block.Kind is BlockEnd.Fall or BlockEnd.Branch or BlockEnd.Switch && fallTo[index] < blocks.Count)
                yield return fallTo[index];
            if (block.Kind is BlockEnd.Jump or BlockEnd.Branch && block.Target >= 0)
                yield return block.Target;
            if (block.Kind == BlockEnd.Switch)
                foreach (int target in block.Cases.Where(target => target >= 0).Distinct())
                    yield return target;
        }

        void ComputePredecessors()
        {
            predecessors = blocks.Select(_ => new List<int>()).ToArray();
            for (int i = 0; i < blocks.Count; i++)
                if (alive[i])
                    foreach (int successor in Edges(i))
                        predecessors[successor].Add(i);
        }

        /// <summary>
        /// Folds a test that only leads to another test into one condition: <c>a; brfalse X; b; brfalse X</c> becomes
        /// <c>!(a &amp;&amp; b)</c>, and <c>a; brtrue Y; b; brtrue Y</c> becomes <c>a || b</c>.
        /// </summary>
        void MergeConditions()
        {
            bool changed = true;
            while (changed)
            {
                changed = false;
                ComputePredecessors();
                for (int i = blocks.Count - 2; i >= 0; i--)
                {
                    var outer = blocks[i];
                    if (!alive[i] || outer.Kind != BlockEnd.Branch || outer.Condition == null)
                        continue;
                    int second = fallTo[i];
                    if (second >= blocks.Count || !alive[second])
                        continue;
                    var inner = blocks[second];
                    if (inner.Kind != BlockEnd.Branch || inner.Condition == null || inner.Body.Count > 0 || predecessors[second] is not [var only] ||
                        only != i)
                        continue;
                    int x = outer.Target, y = inner.Target, z = fallTo[second];
                    if (x < 0 || y < 0)
                        continue;
                    if (x == y)
                        outer.Condition = new BinaryExpr("||", outer.Condition, inner.Condition);
                    else if (x == z)
                    {
                        outer.Condition = new BinaryExpr("&&", ScriptExpr.Not(outer.Condition), inner.Condition);
                        outer.Target = y;
                        outer.TargetOffset = inner.TargetOffset;
                    }
                    else
                        continue;
                    alive[second] = false;
                    fallTo[i] = z;
                    changed = true;
                    break;
                }
            }
        }

        int NextAlive(int from, int to)
        {
            while (from < to && !alive[from])
                from++;
            return from;
        }

        string LabelName(int block) => "L_" + blocks[block].Offset.ToString("X8", CultureInfo.InvariantCulture);

        /// <summary>The last block of a loop headed by <paramref name="header"/> within the range, or null.</summary>
        int? Latch(int header, int to)
        {
            int latch = -1;
            foreach (int predecessor in predecessors[header])
                if (predecessor >= header && predecessor < to && alive[predecessor])
                    latch = Math.Max(latch, predecessor);
            return latch < 0 ? null : latch;
        }

        /// <summary>A transfer of control to <paramref name="target"/> when the code would otherwise go to
        /// <paramref name="next"/>: nothing, break, continue or goto.</summary>
        void Jump(List<ScriptStmt> list, int target, int targetOffset, int next, Flow flow)
        {
            if (target >= 0 && target == next)
                return;
            if (target >= 0 && target == flow.Continue)
                list.Add(new LineStmt("continue;", true));
            else if (target >= 0 && target == flow.Break)
                list.Add(new LineStmt("break;", true));
            else
            {
                string label = target >= 0 ? LabelName(target) : "L_" + targetOffset.ToString("X8", CultureInfo.InvariantCulture);
                usedLabels.Add(label);
                gotos++;
                list.Add(new LineStmt("goto " + label + ";", true));
            }
        }

        /// <summary>Emits the blocks in [<paramref name="from"/>, <paramref name="to"/>); control leaving the last one
        /// goes to <paramref name="exit"/> without a statement.</summary>
        List<ScriptStmt> Emit(int from, int to, int exit, Flow flow, int loopHeader = -1)
        {
            var list = new List<ScriptStmt>();
            int i = NextAlive(from, to);
            while (i < to)
            {
                var block = blocks[i];
                int next = NextAlive(i + 1, to);
                int following = next < to ? next : exit;

                // A while loop the compiler enters by jumping down to its condition.
                if (block.Kind == BlockEnd.Jump && next < to && next != loopHeader && block.Target > next && block.Target < to &&
                    Latch(next, to) is int bottom && block.Target <= bottom)
                {
                    list.Add(new LabelStmt(LabelName(i)));
                    list.AddRange(block.Body);
                    i = Loop(list, next, bottom, block.Target, to, exit, flow);
                    continue;
                }
                if (i != loopHeader && Latch(i, to) is int latch)
                {
                    i = Loop(list, i, latch, i, to, exit, flow);
                    continue;
                }

                list.Add(new LabelStmt(LabelName(i)));
                list.AddRange(block.Body);
                switch (block.Kind)
                {
                    case BlockEnd.Fall:
                        if (fallTo[i] < blocks.Count)
                            Jump(list, fallTo[i], 0, following, flow);
                        break;
                    case BlockEnd.Jump:
                        Jump(list, block.Target, block.TargetOffset, following, flow);
                        break;
                    case BlockEnd.Branch:
                        i = If(list, i, to, exit, following, flow);
                        continue;
                    case BlockEnd.Switch:
                        i = Switch(list, i, to, exit, flow);
                        continue;
                }
                i = next;
            }
            return list;
        }

        /// <summary>Emits the loop [header, latch] entered at <paramref name="entry"/>; returns where the range goes on.</summary>
        int Loop(List<ScriptStmt> list, int header, int latch, int entry, int to, int exit, Flow outer)
        {
            // Leaving the loop goes to the block after the latch, wherever the enclosing range goes on.
            int after = NextAlive(latch + 1, to);
            int breakTarget = NextAlive(latch + 1, blocks.Count);
            if (breakTarget >= blocks.Count)
                breakTarget = exit;
            var flow = new Flow(entry, breakTarget);
            List<ScriptStmt> body;
            if (entry == header)
                body = Emit(header, latch + 1, header, flow, header);
            else
            {
                // Rotated so the condition comes first: entry..latch, then header..entry.
                body = Emit(entry, latch + 1, header, flow);
                body.AddRange(Emit(header, entry, entry, flow, header));
            }
            list.Add(new LoopStmt(null, body));
            if (after >= to && breakTarget != exit)
                Jump(list, breakTarget, 0, exit, outer);
            return after;
        }

        int If(List<ScriptStmt> list, int i, int to, int exit, int following, Flow flow)
        {
            var block = blocks[i];
            var condition = block.Condition ?? new NameExpr("__condition");
            int target = block.Target, fall = fallTo[i];

            // The jump goes where the code would continue anyway: the test guards the fall-through path instead.
            if (target >= 0 && target == following)
            {
                var then = new List<ScriptStmt>();
                Jump(then, fall < blocks.Count ? fall : -1, 0, following, flow);
                AddIf(list, ScriptExpr.Not(condition), then, null);
                return NextAlive(i + 1, to);
            }

            // if (!cond) { fall-through blocks } [else { blocks from the target up to where the then part jumps }]. A jump
            // to where the range continues skips the rest of the range.
            int thenEnd = target > i && target < to ? target : target > i && target == exit ? to : -1;
            if (thenEnd > fall && fall == NextAlive(i + 1, to))
            {
                int last = thenEnd - 1;
                while (last > i && !alive[last])
                    last--;
                var lastBlock = blocks[last];
                int join = lastBlock.Target;
                if (thenEnd == target && last > i && lastBlock.Kind == BlockEnd.Jump && join > target && (join < to || join == exit) &&
                    Latch(target, to) == null)
                {
                    int elseEnd = join < to ? join : to;
                    var then = Emit(fall, target, join, flow);
                    var otherwise = Emit(target, elseEnd, join, flow);
                    AddIf(list, ScriptExpr.Not(condition), then, otherwise);
                    return elseEnd;
                }
                var body = Emit(fall, thenEnd, thenEnd < to ? thenEnd : exit, flow);
                AddIf(list, ScriptExpr.Not(condition), body, null);
                return thenEnd;
            }

            var jump = new List<ScriptStmt>();
            Jump(jump, target, block.TargetOffset, -2, flow);
            AddIf(list, condition, jump, null);
            Jump(list, fall < blocks.Count ? fall : -1, 0, following, flow);
            return NextAlive(i + 1, to);
        }

        static void AddIf(List<ScriptStmt> list, ScriptExpr condition, List<ScriptStmt> then, List<ScriptStmt>? otherwise)
        {
            if (otherwise is { Count: 0 })
                otherwise = null;
            if (then.Count == 0 && otherwise == null)
            {
                if (condition.HasEffects)
                    list.Add(new ExprStmt(condition));
                return;
            }
            if (then.Count == 0)
            {
                list.Add(new IfStmt(ScriptExpr.Not(condition), otherwise!, null));
                return;
            }
            list.Add(new IfStmt(condition, then, otherwise));
        }

        int Switch(List<ScriptStmt> list, int i, int to, int exit, Flow flow)
        {
            var block = blocks[i];
            var value = block.SwitchValue ?? new NameExpr("__switch");
            int fall = fallTo[i];
            // The compiler follows a switch with a jump to the default case or past the switch.
            int defaultStart = fall;
            if (fall < to && alive[fall] && blocks[fall].Body.Count == 0 && blocks[fall].Kind == BlockEnd.Jump && blocks[fall].Target > i)
                defaultStart = blocks[fall].Target;
            var starts = block.Cases.Where(target => target > i && target < to).Append(defaultStart).Where(start => start > i && start < to)
                .Distinct().OrderBy(start => start).ToList();

            // The switch ends where most cases jump past the last case start (inside the range, or where it goes on).
            int follow = to;
            if (starts.Count > 0)
            {
                int lastStart = starts[^1];
                var jumps = new Dictionary<int, int>();
                // The cases may also all jump to the default target: then that is where the switch ends.
                for (int b = starts[0]; b < to; b++)
                    if (alive[b] && blocks[b].Kind == BlockEnd.Jump && (blocks[b].Target > lastStart || (blocks[b].Target == defaultStart && b < defaultStart)) &&
                        (blocks[b].Target < to || blocks[b].Target == exit))
                        jumps[blocks[b].Target] = jumps.GetValueOrDefault(blocks[b].Target) + 1;
                if (jumps.Count > 0)
                    follow = jumps.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key).First().Key;
                if (defaultStart > lastStart && defaultStart < follow)
                    follow = defaultStart;
                if (follow == defaultStart)
                    starts.Remove(defaultStart);
            }
            // Past the range, the switch's sections end at the range's end; falling out of the last one goes to the
            // block after it, which needs a jump unless that is where the range goes on.
            int physicalFollow = follow < to ? follow : NextAlive(to, blocks.Count);
            int followExit = follow < to ? follow : follow == exit ? exit : physicalFollow < blocks.Count ? physicalFollow : exit;
            if (follow > to)
                follow = to;
            var inner = new Flow(flow.Continue, followExit);
            var sections = new List<(List<string>, List<ScriptStmt>)>();
            var sectionStarts = starts.Where(start => start < follow).ToList();
            for (int s = 0; s < sectionStarts.Count; s++)
            {
                int start = sectionStarts[s];
                int stop = s + 1 < sectionStarts.Count ? sectionStarts[s + 1] : follow;
                var labels = new List<string>();
                for (int c = 0; c < block.Cases.Length; c++)
                    if (block.Cases[c] == start)
                        labels.Add("case " + c.ToString(CultureInfo.InvariantCulture));
                if (defaultStart == start)
                    labels.Add("default");
                var section = Emit(start, stop, followExit, inner);
                if (section.Count == 0 || !section[^1].EndsFlow)
                    section.Add(new LineStmt("break;", true));
                sections.Add((labels, section));
            }
            // Cases that go past the switch or elsewhere.
            for (int c = 0; c < block.Cases.Length; c++)
            {
                int target = block.Cases[c];
                if (sectionStarts.Contains(target))
                    continue;
                var section = new List<ScriptStmt>();
                if (target == followExit || (target == follow && follow == to))
                    section.Add(new LineStmt("break;", true));
                else
                    Jump(section, target, block.CaseOffsets[c], -2, inner);
                sections.Add(([ "case " + c.ToString(CultureInfo.InvariantCulture) ], section));
            }
            if (!sectionStarts.Contains(defaultStart) && defaultStart != followExit && defaultStart < blocks.Count)
            {
                var section = new List<ScriptStmt>();
                Jump(section, defaultStart, 0, -2, inner);
                sections.Add((["default"], section));
            }
            list.Add(new SwitchStmt(value, sections));
            if (follow >= to && followExit != exit)
                Jump(list, followExit, 0, exit, flow);
            return follow < to ? follow : to;
        }

        /// <summary>Tidies the structured statements: drops unused labels, turns while (true) { if (x) break; ... } into
        /// while (!x) { ... } and a loop ending in its test into do { } while, and joins nested ifs.</summary>
        List<ScriptStmt> Clean(List<ScriptStmt> list)
        {
            var result = new List<ScriptStmt>(list.Count);
            foreach (var statement in list)
            {
                switch (statement)
                {
                    case LabelStmt label when !usedLabels.Contains(label.Label):
                        break;
                    case IfStmt branch:
                    {
                        var then = Clean(branch.Then);
                        var otherwise = branch.Else == null ? null : Clean(branch.Else);
                        var condition = branch.Condition;
                        if (otherwise == null && then is [IfStmt { Else: null } nested])
                        {
                            condition = new BinaryExpr("&&", condition, nested.Condition);
                            then = nested.Then;
                        }
                        AddIf(result, condition, then, otherwise);
                        break;
                    }
                    case LoopStmt loop:
                        result.Add(CleanLoop(loop));
                        break;
                    case SwitchStmt choice:
                        result.Add(choice.With(Clean));
                        break;
                    default:
                        result.Add(statement);
                        break;
                }
            }
            return result;
        }

        ScriptStmt CleanLoop(LoopStmt loop)
        {
            var body = Clean(loop.Body);
            if (loop.Condition != null || loop.DoWhile)
                return new LoopStmt(loop.Condition, body, loop.DoWhile);
            if (body.Count > 0 && body[^1] is LineStmt { Line: "continue;" })
                body.RemoveAt(body.Count - 1);
            // while (true) { if (x) break; ... }
            if (body.Count > 1 && body[0] is IfStmt { Else: null, Then: [LineStmt { Line: "break;" }] } test)
                return new LoopStmt(ScriptExpr.Not(test.Condition), body.Skip(1).ToList());
            // while (true) { ...; if (x) break; } with no continue: do { ... } while (!x);
            if (body.Count > 1 && body[^1] is IfStmt { Else: null, Then: [LineStmt { Line: "break;" }] } bottom && !HasContinue(body))
                return new LoopStmt(ScriptExpr.Not(bottom.Condition), body.Take(body.Count - 1).ToList(), doWhile: true);
            return new LoopStmt(null, body);
        }

        static bool HasContinue(List<ScriptStmt> list) => list.Any(statement => statement switch
        {
            LineStmt { Line: "continue;" } => true,
            IfStmt branch => HasContinue(branch.Then) || (branch.Else != null && HasContinue(branch.Else)),
            SwitchStmt choice => choice.Sections.Any(section => HasContinue(section.Body)),
            _ => false,
        });
    }
}
