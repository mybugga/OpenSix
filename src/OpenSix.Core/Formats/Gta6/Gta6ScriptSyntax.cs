using System.Globalization;
using System.Text;

namespace OpenSix.Core.Formats.Gta6;

// The decompiler's small C#-like syntax tree: expressions with C# operator precedence, and statements printed with
// four-space indentation.

/// <summary>A pseudo-code expression.</summary>
abstract class ScriptExpr
{
    // C# precedence, higher binds tighter.
    public const int Assignment = 2, Conditional = 3, OrElse = 4, AndAlso = 5, Or = 6, Xor = 7, And = 8, Equality = 9, Relational = 10,
        Shift = 11, Additive = 12, Multiplicative = 13, Unary = 14, Primary = 15;

    public abstract int Precedence { get; }

    /// <summary>True when evaluating it has an effect (a call, an allocation, an increment).</summary>
    public virtual bool HasEffects => false;

    /// <summary>True when it reads memory a store or a call could change: fields, statics, array elements, pointers.</summary>
    public virtual bool ReadsMemory => false;

    /// <summary>True when it reads the named variable.</summary>
    public virtual bool Reads(string variable) => false;

    /// <summary>True for a value that may be copied freely: a constant or a variable.</summary>
    public virtual bool IsSimple => false;

    /// <summary>Marks a constant as a float (the instruction consuming it works on floats).</summary>
    public virtual void HintFloat()
    {
    }

    public abstract void Write(StringBuilder text);

    public void Write(StringBuilder text, int minimum)
    {
        if (Precedence < minimum)
        {
            text.Append('(');
            Write(text);
            text.Append(')');
        }
        else
            Write(text);
    }

    public override string ToString()
    {
        var text = new StringBuilder();
        Write(text);
        return text.ToString();
    }

    public static ScriptExpr Not(ScriptExpr value) => value switch
    {
        UnaryExpr { Operator: "!" } not => not.Operand,
        BinaryExpr binary when Negated(binary.Operator) is { } inverse => new BinaryExpr(inverse, binary.Left, binary.Right, binary.Float),
        _ => new UnaryExpr("!", value),
    };

    static string? Negated(string op) => op switch
    {
        "==" => "!=", "!=" => "==", "<" => ">=", ">=" => "<", ">" => "<=", "<=" => ">",
        _ => null,
    };
}

/// <summary>A variable, keyword or other name that needs no parentheses.</summary>
sealed class NameExpr(string name, bool simple = true, bool memory = false) : ScriptExpr
{
    public string Name { get; } = name;
    public override int Precedence => Primary;
    public override bool IsSimple => simple;
    public override bool ReadsMemory => memory;
    public override bool Reads(string variable) => Name == variable;
    public override void Write(StringBuilder text) => text.Append(Name);
}

/// <summary>An integer constant, shown as a float when the code uses it as one, and as joaat("name") for a known hash.</summary>
sealed class ConstantExpr(long value, int size, string? hashName = null) : ScriptExpr
{
    bool isFloat;
    public long Value { get; } = value;
    public override int Precedence => Value < 0 && !isFloat ? Unary : Primary;
    public override bool IsSimple => true;
    public override void HintFloat() => isFloat = size == 4;

    public override void Write(StringBuilder text)
    {
        var inv = CultureInfo.InvariantCulture;
        if (isFloat)
        {
            text.Append(Gta6ScriptDecompiler.Float(BitConverter.Int32BitsToSingle((int)Value)));
            return;
        }
        if (hashName != null)
        {
            text.Append("joaat(\"").Append(hashName).Append("\")");
            return;
        }
        if (size == 8)
            text.Append(Value is > -0x10000 and < 0x10000 ? Value.ToString(inv) : "0x" + Value.ToString("X", inv));
        else if (Value is > -0x10000 and < 0x10000)
            text.Append(Value.ToString(inv));
        else if (LooksLikeFloat((int)Value))
            text.Append(Gta6ScriptDecompiler.Float(BitConverter.Int32BitsToSingle((int)Value)));
        else
            text.Append("0x").Append(((uint)Value).ToString("X8", inv));
    }

    // A 32-bit constant whose bits read as a short decimal float (1.5f, -200f, 0.25f) is very likely a float: hashes and
    // flags almost never do.
    static bool LooksLikeFloat(int bits)
    {
        float value = BitConverter.Int32BitsToSingle(bits);
        if (!float.IsFinite(value) || Math.Abs(value) < 1e-3f || Math.Abs(value) > 1e7f)
            return false;
        string text = value.ToString("R", CultureInfo.InvariantCulture).TrimStart('-');
        int digits = text.Count(char.IsDigit) - (text.StartsWith("0.") ? 1 : 0);
        return digits <= 5 && !text.Contains('E');
    }
}

/// <summary>A float constant.</summary>
sealed class FloatExpr(float value) : ScriptExpr
{
    public override int Precedence => value < 0 ? Unary : Primary;
    public override bool IsSimple => true;
    public override void Write(StringBuilder text) => text.Append(Gta6ScriptDecompiler.Float(value));
}

/// <summary>Text the decompiler assembled itself (a string literal, a type name): primary, no effects.</summary>
sealed class TextExpr(string text) : ScriptExpr
{
    public override int Precedence => Primary;
    public override bool IsSimple => true;
    public override void Write(StringBuilder builder) => builder.Append(text);
}

sealed class UnaryExpr(string op, ScriptExpr operand, bool effects = false, bool postfix = false) : ScriptExpr
{
    public string Operator { get; } = op;
    public ScriptExpr Operand { get; } = operand;
    public override int Precedence => postfix ? Primary : Unary;
    public override bool HasEffects => effects || Operand.HasEffects;
    public override bool ReadsMemory => Operator == "*" || Operand.ReadsMemory;
    public override bool Reads(string variable) => Operand.Reads(variable);
    public override void HintFloat() => Operand.HintFloat();

    public override void Write(StringBuilder text)
    {
        if (postfix)
        {
            Operand.Write(text, Primary);
            text.Append(Operator);
            return;
        }
        text.Append(Operator);
        // Keep "- -x" and "&*p" readable.
        if (Operand is UnaryExpr { Operator: var inner } && !inner.EndsWith(')') && (inner == Operator || inner is "-" or "*" or "&"))
            text.Append(' ');
        Operand.Write(text, Unary);
    }
}

/// <summary>A cast: <c>(float)x</c>.</summary>
sealed class CastExpr(string type, ScriptExpr operand) : ScriptExpr
{
    public override int Precedence => Unary;
    public override bool HasEffects => operand.HasEffects;
    public override bool ReadsMemory => operand.ReadsMemory;
    public override bool Reads(string variable) => operand.Reads(variable);

    public override void Write(StringBuilder text)
    {
        text.Append('(').Append(type).Append(')');
        operand.Write(text, Unary);
    }
}

sealed class BinaryExpr(string op, ScriptExpr left, ScriptExpr right, bool isFloat = false) : ScriptExpr
{
    public string Operator { get; } = op;
    public ScriptExpr Left { get; } = left;
    public ScriptExpr Right { get; } = right;
    public bool Float { get; } = isFloat;

    public override int Precedence => Operator switch
    {
        "*" or "/" or "%" => Multiplicative,
        "+" or "-" => Additive,
        "<<" or ">>" or ">>>" => Shift,
        "<" or ">" or "<=" or ">=" or "as" => Relational,
        "==" or "!=" => Equality,
        "&" => And,
        "^" => Xor,
        "|" => Or,
        "&&" => AndAlso,
        "||" => OrElse,
        _ => Assignment,
    };

    public override bool HasEffects => Left.HasEffects || Right.HasEffects;
    public override bool ReadsMemory => Left.ReadsMemory || Right.ReadsMemory;
    public override bool Reads(string variable) => Left.Reads(variable) || Right.Reads(variable);

    public override void Write(StringBuilder text)
    {
        int precedence = Precedence;
        Left.Write(text, precedence);
        text.Append(' ').Append(Operator).Append(' ');
        // Left associative: a right operand of the same precedence needs parentheses.
        Right.Write(text, precedence + 1);
    }
}

sealed class ConditionalExpr(ScriptExpr condition, ScriptExpr whenTrue, ScriptExpr whenFalse) : ScriptExpr
{
    public override int Precedence => Conditional;
    public override bool HasEffects => condition.HasEffects || whenTrue.HasEffects || whenFalse.HasEffects;
    public override bool ReadsMemory => condition.ReadsMemory || whenTrue.ReadsMemory || whenFalse.ReadsMemory;
    public override bool Reads(string variable) => condition.Reads(variable) || whenTrue.Reads(variable) || whenFalse.Reads(variable);

    public override void Write(StringBuilder text)
    {
        condition.Write(text, OrElse);
        text.Append(" ? ");
        whenTrue.Write(text, Conditional);
        text.Append(" : ");
        whenFalse.Write(text, Conditional);
    }
}

/// <summary>A call: <c>name(args)</c>, <c>target.name(args)</c> or an allocation <c>new T(args)</c>.</summary>
sealed class CallExpr(string name, IReadOnlyList<ScriptExpr> arguments, ScriptExpr? target = null, bool effects = true) : ScriptExpr
{
    public string Name { get; } = name;
    public IReadOnlyList<ScriptExpr> Arguments { get; } = arguments;
    public override int Precedence => Primary;
    public override bool HasEffects => effects || (target?.HasEffects ?? false) || Arguments.Any(argument => argument.HasEffects);
    public override bool ReadsMemory => effects || (target?.ReadsMemory ?? false) || Arguments.Any(argument => argument.ReadsMemory);
    public override bool Reads(string variable) => (target?.Reads(variable) ?? false) || Arguments.Any(argument => argument.Reads(variable));

    public override void Write(StringBuilder text)
    {
        if (target != null)
        {
            target.Write(text, Primary);
            text.Append('.');
        }
        text.Append(Name).Append('(');
        for (int i = 0; i < Arguments.Count; i++)
        {
            if (i > 0)
                text.Append(", ");
            Arguments[i].Write(text, Assignment + 1);
        }
        text.Append(')');
    }
}

/// <summary>Member access <c>obj.name</c>, pointer access <c>ptr->name</c> or an element <c>array[index]</c>.</summary>
sealed class MemberExpr(ScriptExpr target, string member, string separator = ".", ScriptExpr? index = null, bool memory = true) : ScriptExpr
{
    public ScriptExpr Target { get; } = target;
    public override int Precedence => Primary;
    public override bool HasEffects => Target.HasEffects || (index?.HasEffects ?? false);
    public override bool ReadsMemory => memory || Target.ReadsMemory || (index?.ReadsMemory ?? false);
    public override bool Reads(string variable) => Target.Reads(variable) || (index?.Reads(variable) ?? false);
    public override bool IsSimple => false;

    public override void Write(StringBuilder text)
    {
        Target.Write(text, Primary);
        if (index != null)
        {
            text.Append('[');
            index.Write(text);
            text.Append(']');
        }
        else
            text.Append(separator).Append(member);
    }
}

/// <summary>A pseudo-code statement.</summary>
abstract class ScriptStmt
{
    public abstract void Write(StringBuilder text, int indent);

    protected static StringBuilder Indent(StringBuilder text, int indent) => text.Append(' ', indent * 4);

    /// <summary>True for a statement after which control never reaches the next one.</summary>
    public virtual bool EndsFlow => false;
}

sealed class ExprStmt(ScriptExpr value) : ScriptStmt
{
    public ScriptExpr Value { get; } = value;

    public override void Write(StringBuilder text, int indent)
    {
        Indent(text, indent);
        Value.Write(text);
        text.Append(";\n");
    }
}

sealed class AssignStmt(ScriptExpr target, ScriptExpr value, string op = "=") : ScriptStmt
{
    public ScriptExpr Target { get; } = target;
    public ScriptExpr Value { get; } = value;

    public override void Write(StringBuilder text, int indent)
    {
        Indent(text, indent);
        Target.Write(text, ScriptExpr.Unary);
        text.Append(' ').Append(op).Append(' ');
        Value.Write(text, ScriptExpr.Assignment);
        text.Append(";\n");
    }
}

sealed class ReturnStmt(ScriptExpr? value) : ScriptStmt
{
    public override bool EndsFlow => true;

    public override void Write(StringBuilder text, int indent)
    {
        Indent(text, indent).Append("return");
        if (value != null)
        {
            text.Append(' ');
            value.Write(text);
        }
        text.Append(";\n");
    }
}

/// <summary>break, continue, goto label, or a comment line.</summary>
sealed class LineStmt(string line, bool endsFlow = false) : ScriptStmt
{
    public string Line { get; } = line;
    public override bool EndsFlow => endsFlow;
    public override void Write(StringBuilder text, int indent) => Indent(text, indent).Append(Line).Append('\n');
}

sealed class LabelStmt(string label) : ScriptStmt
{
    public string Label { get; } = label;
    public override void Write(StringBuilder text, int indent) => Indent(text, Math.Max(0, indent - 1)).Append(Label).Append(":\n");
}

sealed class IfStmt(ScriptExpr condition, List<ScriptStmt> then, List<ScriptStmt>? otherwise) : ScriptStmt
{
    public ScriptExpr Condition { get; set; } = condition;
    public List<ScriptStmt> Then { get; } = then;
    public List<ScriptStmt>? Else { get; set; } = otherwise;
    public override bool EndsFlow => Else != null && Ends(Then) && Ends(Else);

    public static bool Ends(List<ScriptStmt> block) => block.Count > 0 && block[^1].EndsFlow;

    public override void Write(StringBuilder text, int indent)
    {
        Indent(text, indent).Append("if (");
        Condition.Write(text);
        text.Append(")\n");
        WriteBlock(text, Then, indent);
        var otherwise = Else;
        while (otherwise != null)
        {
            // else if chains stay flat.
            if (otherwise is [IfStmt nested])
            {
                Indent(text, indent).Append("else if (");
                nested.Condition.Write(text);
                text.Append(")\n");
                WriteBlock(text, nested.Then, indent);
                otherwise = nested.Else;
                continue;
            }
            Indent(text, indent).Append("else\n");
            WriteBlock(text, otherwise, indent);
            break;
        }
    }

    public static void WriteBlock(StringBuilder text, List<ScriptStmt> block, int indent)
    {
        Indent(text, indent).Append("{\n");
        foreach (var statement in block)
            statement.Write(text, indent + 1);
        Indent(text, indent).Append("}\n");
    }
}

/// <summary><c>while (cond) { }</c>, <c>while (true) { }</c> or <c>do { } while (cond);</c>.</summary>
sealed class LoopStmt(ScriptExpr? condition, List<ScriptStmt> body, bool doWhile = false) : ScriptStmt
{
    public ScriptExpr? Condition => condition;
    public List<ScriptStmt> Body => body;
    public bool DoWhile => doWhile;
    public override bool EndsFlow => condition == null && !ContainsBreak(body);

    static bool ContainsBreak(List<ScriptStmt> block) => block.Any(statement => statement switch
    {
        LineStmt { Line: "break;" } => true,
        IfStmt nested => ContainsBreak(nested.Then) || (nested.Else != null && ContainsBreak(nested.Else)),
        LineStmt { Line: var line } => line.StartsWith("goto ", StringComparison.Ordinal),
        _ => false,
    });

    public override void Write(StringBuilder text, int indent)
    {
        if (doWhile)
        {
            Indent(text, indent).Append("do\n");
            IfStmt.WriteBlock(text, body, indent);
            Indent(text, indent).Append("while (");
            condition!.Write(text);
            text.Append(");\n");
            return;
        }
        Indent(text, indent).Append("while (");
        if (condition == null)
            text.Append("true");
        else
            condition.Write(text);
        text.Append(")\n");
        IfStmt.WriteBlock(text, body, indent);
    }
}

sealed class SwitchStmt(ScriptExpr value, List<(List<string> Labels, List<ScriptStmt> Body)> sections) : ScriptStmt
{
    public List<(List<string> Labels, List<ScriptStmt> Body)> Sections => sections;

    /// <summary>The same switch with each section's statements changed.</summary>
    public SwitchStmt With(Func<List<ScriptStmt>, List<ScriptStmt>> change) =>
        new(value, sections.Select(section => (section.Labels, change(section.Body))).ToList());

    public override void Write(StringBuilder text, int indent)
    {
        Indent(text, indent).Append("switch (");
        value.Write(text);
        text.Append(")\n");
        Indent(text, indent).Append("{\n");
        foreach (var (labels, body) in sections)
        {
            foreach (var label in labels)
                Indent(text, indent + 1).Append(label).Append(":\n");
            foreach (var statement in body)
                statement.Write(text, indent + 2);
        }
        Indent(text, indent).Append("}\n");
    }
}
