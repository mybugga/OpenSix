using System.Globalization;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.GtaIv;

namespace OpenSix.App.Viewers;

/// <summary>
/// A GTA VI compiled script in the script viewer: the ASM code list, the disassembly listing as the Control Flow page and
/// the decompiled C#-like code as High Level Code.
/// </summary>
/// <param name="imports">Finds an imported module by the joaat of its name, so calls into it are decompiled with the right
/// arguments; null when it can't be found.</param>
public sealed class Gta6ScriptViewerSource(Gta6Script script, Gta6ScriptNames names, Func<uint, Gta6Script?> imports) : IScriptViewerSource
{
    /// <summary>The largest decompiled text shown, in characters: <c>shared</c> alone decompiles to over 100 MB.</summary>
    public const int HighLevelLimit = 24_000_000;

    public string BuildName => "Grand Theft Auto VI (Xbox Series)";

    public IReadOnlyList<ScoAsmRow> Asm() => Gta6ScriptListing.Rows(script, names).Select(row => new ScoAsmRow(row.Offset, row.Opcode,
        row.Operands, row.Target, row.Offset == null ? ScoAsmRowKind.SwitchCase : ScoAsmRowKind.Instruction)).ToArray();

    public ScoListing ControlFlow()
    {
        string text = Gta6ScriptListing.Write(script, names);
        var functions = new List<ScoListingFunction>();
        int line = 0;
        foreach (var row in text.Split('\n'))
        {
            if (row.StartsWith("func_", StringComparison.Ordinal) && row.IndexOf(':') is var colon and > 5 &&
                int.TryParse(row.AsSpan(5, colon - 5), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int offset))
                functions.Add(new ScoListingFunction(row[..colon], offset, line));
            line++;
        }
        return new ScoListing(text.Replace("\n", "\r\n"), functions);
    }

    public ScoListing HighLevel()
    {
        var decompiled = new Gta6ScriptDecompiler(script, names, imports).Decompile(HighLevelLimit);
        return new ScoListing(decompiled.Text.Replace("\n", "\r\n"),
            decompiled.Functions.Select(function => new ScoListingFunction(function.Name, function.Offset, function.Line)).ToArray());
    }
}
