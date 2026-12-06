using System.Globalization;

namespace OpenSix.Core.Formats.GtaIv;

/// <summary>OpenIV's variable types, in the order of its type name table (Rage.Script.Code.Constants).</summary>
internal enum ScoType : byte
{
    Unknown,
    Void,
    Structure,
    Int,
    Boolean,
    Pointer,
    String,
    Char,
    Float,
    Vector,
}

internal enum ScoVariableKind
{
    Frame,
    Static,
    Global,
}

internal sealed class ScoVariable(ScoVariableKind kind, int index, string baseName)
{
    public ScoVariableKind Kind { get; } = kind;
    public int Index { get; } = index;
    public ScoType Type { get; set; }
    /// <summary>Slots the variable covers: 3 for vectors, the element count plus one for arrays.</summary>
    public int Size { get; set; } = 1;
    public bool IsArray { get; set; }
    /// <summary>A name that replaces the generated one, such as Result for the returned local.</summary>
    public string? FixedName { get; set; }

    public static string TypeName(ScoType type) => type switch
    {
        ScoType.Void => "void",
        ScoType.Structure => "structure",
        ScoType.Int => "int",
        ScoType.Boolean => "boolean",
        ScoType.Pointer => "pointer",
        ScoType.String => "string",
        ScoType.Char => "char",
        ScoType.Float => "float",
        ScoType.Vector => "vector",
        _ => "unknown",
    };

    static string Prefix(ScoType type) => type switch
    {
        ScoType.Unknown => "u",
        ScoType.Int => "i",
        ScoType.Boolean => "b",
        ScoType.Pointer => "p",
        ScoType.String => "s",
        ScoType.Char => "c",
        ScoType.Float => "f",
        ScoType.Vector => "v",
        _ => "",
    };

    /// <summary>Frame variables carry a type prefix (iVar3, fParam0); statics are l_U and globals g_U with their index.</summary>
    public string Name => FixedName ?? Kind switch
    {
        ScoVariableKind.Static => "l_U" + Index.ToString(CultureInfo.InvariantCulture),
        ScoVariableKind.Global => "g_U" + Index.ToString(CultureInfo.InvariantCulture),
        _ => Prefix(Type) + baseName,
    };

    /// <summary>"type name" with OpenIV's array suffix on the type: "char[16] cVar3", "unknown[4] uVar5".</summary>
    public string Declaration
    {
        get
        {
            string type = TypeName(Type);
            if (Type == ScoType.Char)
                type += "[" + (4 * Size).ToString(CultureInfo.InvariantCulture) + "]";
            else if (IsArray)
                type += "[" + (Size - 1).ToString(CultureInfo.InvariantCulture) + "]";
            return type + " " + Name;
        }
    }

    public void Infer(ScoType type)
    {
        if (Type == ScoType.Unknown && type >= ScoType.Int)
            Type = type;
    }
}

// ---- Locations: what a pointer on the stack refers to ----

internal abstract class ScoLocation
{
    public abstract string Text { get; }
    public virtual ScoVariable? Variable => null;
}

internal sealed class ScoVariableLocation(ScoVariable variable) : ScoLocation
{
    public override ScoVariable Variable { get; } = variable;
    public override string Text => Variable.Name;
}

/// <summary>A frame, static or global slot whose index is only known at run time.</summary>
internal sealed class ScoIndexedLocation(string area, ScoExpression index) : ScoLocation
{
    public override string Text => area + "[" + index.Text + "]";
}

internal sealed class ScoElementLocation(ScoLocation array, ScoExpression index) : ScoLocation
{
    public override ScoVariable? Variable => array.Variable;
    public override string Text => array.Text + "[" + index.Text + "]";
}

/// <summary>A field at a byte offset: .x .y .z on vectors, otherwise OpenIV's "._fU" plus the offset.</summary>
internal sealed class ScoFieldLocation(ScoLocation owner, int offset) : ScoLocation
{
    public override string Text => owner.Variable is { Type: ScoType.Vector } && offset is 0 or 4 or 8 && owner is ScoVariableLocation
        ? owner.Text + (offset == 0 ? ".x" : offset == 4 ? ".y" : ".z")
        : owner.Text + "._fU" + offset.ToString(CultureInfo.InvariantCulture);
}

/// <summary>What a computed pointer points at: "(*p)", or "p->_fU8" for a field of it.</summary>
internal sealed class ScoPointerLocation(ScoExpression pointer, int? offset = null) : ScoLocation
{
    public override string Text => offset is int fieldOffset
        ? Wrap(pointer.Text) + "->_fU" + fieldOffset.ToString(CultureInfo.InvariantCulture)
        : "(*" + pointer.Text + ")";

    static string Wrap(string text) => text.Contains(' ') ? "(" + text + ")" : text;
}

// ---- Expressions ----

internal abstract class ScoExpression
{
    public int Size { get; init; } = 1;
    public ScoType Type { get; init; }
    /// <summary>False for calls, whose value cannot be dropped without losing the call.</summary>
    public virtual bool Pure => true;
    public abstract string Text { get; }

    /// <summary>OpenIV wraps an operand in parentheses when its text contains a space.</summary>
    public static string OperandText(ScoExpression expression) => Wrap(expression.Text);
    public static string Wrap(string text) => text.Contains(' ') ? "(" + text + ")" : text;
}

internal sealed class ScoIntConstant(int value) : ScoExpression
{
    public int Value { get; } = value;
    /// <summary>Set when the value meets a boolean: 0 and 1 then print as false and true.</summary>
    public bool Boolean { get; set; }
    public override string Text => Boolean && Value is 0 or 1 ? (Value == 1 ? "true" : "false") : Value.ToString(CultureInfo.InvariantCulture);
}

internal sealed class ScoFloatConstant(float value) : ScoExpression
{
    public override string Text => ScoProgram.FormatFloat(value);
}

internal sealed class ScoStringConstant(string value) : ScoExpression
{
    public override string Text => ScoScript.QuoteString(value);
}

internal sealed class ScoRawExpression(string text, bool pure = true) : ScoExpression
{
    public override bool Pure => pure;
    public override string Text => text;
}

/// <summary>A pointer to a location: "ref name" when it is passed on rather than read or written.</summary>
internal sealed class ScoAddress(ScoLocation location) : ScoExpression
{
    public ScoLocation Location { get; } = location;
    public override string Text => "ref " + Location.Text;
}

internal sealed class ScoValue(ScoLocation location) : ScoExpression
{
    public ScoLocation Location { get; } = location;
    public override string Text => Location.Text;
}

internal sealed class ScoBinary(string symbol, ScoExpression left, ScoExpression right) : ScoExpression
{
    public string Symbol { get; } = symbol;
    public ScoExpression Left { get; } = left;
    public ScoExpression Right { get; } = right;
    public override bool Pure => Left.Pure && Right.Pure;
    public override string Text => OperandText(Left) + Symbol + OperandText(Right);
}

/// <summary>and, or and xor: OpenIV prints "(a) AND (b)", "(a) || (b)", "(a) XOR (b)".</summary>
internal sealed class ScoLogical(string symbol, ScoExpression left, ScoExpression right) : ScoExpression
{
    public override bool Pure => left.Pure && right.Pure;
    public override string Text => "(" + left.Text + symbol + right.Text + ")";
}

internal sealed class ScoNot(ScoExpression operand) : ScoExpression
{
    public ScoExpression Operand { get; } = operand;
    public override bool Pure => Operand.Pure;
    public override string Text => Operand.Text.Contains(' ') ? "NOT (" + Operand.Text + ")" : "NOT " + Operand.Text;
}

internal sealed class ScoNegate(ScoExpression operand) : ScoExpression
{
    public override bool Pure => operand.Pure;
    public override string Text => "-" + operand.Text;
}

/// <summary>itof, ftoi and ftov: OpenIV leaves conversions out of the text.</summary>
internal sealed class ScoConvert(ScoExpression operand) : ScoExpression
{
    public override bool Pure => operand.Pure;
    public override string Text => operand.Text;
}

internal sealed class ScoCall(string name, IReadOnlyList<ScoExpression> arguments) : ScoExpression
{
    public override bool Pure => false;
    public override string Text => arguments.Count == 0 ? name + "()" : name + "( " + string.Join(", ", arguments.Select(a => a.Text)) + " )";
}

internal sealed class ScoVector(ScoExpression x, ScoExpression y, ScoExpression z) : ScoExpression
{
    public override bool Pure => x.Pure && y.Pure && z.Pure;
    public override string Text => "vector( " + x.Text + ", " + y.Text + ", " + z.Text + " )";
}

// ---- Statements ----

internal abstract class ScoStatement;

internal sealed class ScoAssign(ScoLocation target, ScoExpression value) : ScoStatement
{
    public ScoLocation Target { get; } = target;
    public ScoExpression Value { get; } = value;
}

internal sealed class ScoExpressionStatement(string text) : ScoStatement
{
    public string Text { get; } = text;
}

internal sealed class ScoReturn(ScoExpression? value) : ScoStatement
{
    public ScoExpression? Value { get; } = value;
}

internal sealed class ScoComment(string text) : ScoStatement
{
    public string Text { get; } = text;
}

internal sealed class ScoIf(ScoExpression condition, List<ScoStatement> then, List<ScoStatement>? otherwise) : ScoStatement
{
    public ScoExpression Condition { get; } = condition;
    public List<ScoStatement> Then { get; } = then;
    public List<ScoStatement>? Else { get; } = otherwise;
}

internal sealed class ScoWhile(ScoExpression? condition, List<ScoStatement> body) : ScoStatement
{
    public ScoExpression? Condition { get; } = condition;
    public List<ScoStatement> Body { get; } = body;
}

internal sealed class ScoSwitch(ScoExpression value, List<(List<string> Labels, List<ScoStatement> Body)> cases) : ScoStatement
{
    public ScoExpression Value { get; } = value;
    public List<(List<string> Labels, List<ScoStatement> Body)> Cases { get; } = cases;
}

internal sealed class ScoBreak : ScoStatement;

internal sealed class ScoContinue : ScoStatement;
