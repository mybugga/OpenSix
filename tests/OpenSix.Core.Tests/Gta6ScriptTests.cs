using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

public class Gta6ScriptTests
{
    static string Gta6Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    const string StoryScripts = @"pack\story000\story000_script.rpf";

    sealed class Gta6DataFactAttribute : FactAttribute
    {
        public Gta6DataFactAttribute()
        {
            if (!File.Exists(Path.Combine(Gta6Folder, StoryScripts)) || !File.Exists(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName)))
                Skip = "The GTA VI Xbox Series files are not available.";
        }
    }

    static readonly Lazy<Rpf9Keys> Keys = new(() => Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!);

    static readonly Lazy<IReadOnlyList<Gta6ScriptBuiltInMethod>> BuiltIns =
        new(() => Gta6ScriptBuiltIns.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!);

    /// <summary>Gives the shared tables the built-in methods read from the test executable, as the app does once it has
    /// read them (without writing a cache).</summary>
    static void UseTheExecutablesBuiltIns() => Gta6ScriptNatives.UseBuiltIns(BuiltIns.Value);

    /// <summary>Every compiled script in an archive and its nested archives, read one at a time.</summary>
    static IEnumerable<(Rpf9Entry Entry, byte[] Data)> Scripts(string archive)
    {
        using var root = Rpf9Archive.Open(Path.Combine(Gta6Folder, archive), Keys.Value);
        foreach (var item in Walk(root))
            yield return item;
    }

    static IEnumerable<(Rpf9Entry, byte[])> Walk(Rpf9Archive archive)
    {
        foreach (var entry in archive.Entries)
        {
            if (entry.IsArchive)
            {
                using var nested = archive.OpenNested(entry);
                foreach (var item in Walk(nested))
                    yield return item;
            }
            else if (entry.IsResource && entry.DetectedExtension == "zscript")
                yield return (entry, archive.Extract(entry));
        }
    }

    [Fact]
    public void OpcodesRoundTripTheirEncoding()
    {
        for (int op = 0; op < Gta6ScriptOpcodes.Count; op++)
        {
            Assert.Equal(op, Gta6ScriptOpcodes.Decode(Gta6ScriptOpcodes.Encode(op)));
            Assert.InRange(Gta6ScriptOpcodes.Length(op), 2, 18);
        }
        // Operand bytes are stored as (plain * 0x65) ^ key and read back as (stored ^ key) * 0x6D.
        Span<byte> plain = stackalloc byte[1];
        Gta6ScriptOpcodes.DecodeOperands([unchecked((byte)(7 * 0x65)) ^ 0x85], plain);
        Assert.Equal(7, plain[0]);
    }

    [Fact]
    public void NamesBuiltInClassesAndMethodsByTheVmHashes()
    {
        // Built-in class descriptors carry the low half of MurmurHash3 x64 of the .NET name, and joaat of it in lower case.
        Assert.Equal(0x7E9EE6D4u, (uint)Murmur3.Hash64("System.Object"u8));
        Assert.Equal(0x06C25483u, GtaHash.Joaat("System.Object"));
        Assert.Equal("System.String", Gta6ScriptNames.BuiltInType(6));
        var names = new Gta6ScriptNames(["minigolf", "x/shared.zscript"]);
        Assert.Equal("minigolf", names.Module(0x31E7EC5F));
        Assert.Equal("shared", names.Module(0x08D17348));
        Assert.Equal(".ctor", names.Method(0x9B7C2CE0));
        Assert.Equal("ToString", names.Method(0x5D09FE4C));
    }

    [Gta6DataFact]
    public void DisassemblesEveryStoryScriptToTheEndOfItsCode()
    {
        int count = 0;
        long instructions = 0;
        var moduleHashes = new HashSet<uint>();
        var imported = new HashSet<uint>();
        foreach (var (entry, data) in Scripts(StoryScripts))
        {
            var script = Gta6Script.Load(data);
            count++;
            Assert.True(moduleHashes.Add(script.NameHash));
            foreach (var import in script.Imports.Skip(1))
                imported.Add(import.NameHash);

            var code = script.Disassemble(out int error);
            Assert.Equal(-1, error);
            Assert.Equal(script.CodeSize, code.Count == 0 ? 0 : code[^1].Offset + code[^1].Length);
            instructions += code.Count;

            // Every jump and switch case lands on an instruction.
            var starts = code.Select(i => i.Offset).ToHashSet();
            Span<byte> operands = stackalloc byte[16];
            foreach (var instruction in code)
            {
                var format = Gta6ScriptOpcodes.Operands(instruction.Opcode);
                if (format is not (Gta6ScriptOperands.Rel8 or Gta6ScriptOperands.Rel32 or Gta6ScriptOperands.Switch))
                    continue;
                var ops = operands[..(instruction.Length - 2)];
                script.ReadOperands(instruction, ops);
                if (format == Gta6ScriptOperands.Switch)
                    Assert.All(script.SwitchTargets(instruction, ops), target => Assert.Contains(target, starts));
                else
                    Assert.Contains(Gta6Script.BranchTarget(instruction, ops), starts);
            }
        }
        Assert.Equal(745, count);
        Assert.True(instructions > 30_000_000, $"{instructions} instructions");
        // Every module a story script imports is one of the story scripts.
        Assert.Subset(moduleHashes, imported);
    }

    [Gta6DataFact]
    public void ReadsTheScriptHeaders()
    {
        Dictionary<string, Gta6Script> byName = [];
        var wanted = new[] { "shared", "native", "minigolf", "story000", "defaultgamemode", "gamemodes.story000" };
        var hashes = wanted.ToDictionary(name => GtaHash.Joaat(name));
        foreach (var (entry, data) in Scripts(StoryScripts))
        {
            var script = Gta6Script.Load(data);
            if (hashes.TryGetValue(script.NameHash, out var name))
            {
                byName[name] = script;
                // A script's archive path is its own name, the same name its header hashes with joaat.
                Assert.Equal(Rpf9Names.Hash(name), entry.NameHash);
            }
        }
        Assert.Equal(wanted.Length, byName.Count);

        var shared = byName["shared"];
        Assert.Equal(29308, shared.Types.Count);
        Assert.Equal(0x29FA07E5u, shared.ContentHash);
        // native imports nothing; every other module imports it, and records the content hash it was built against.
        Assert.Single(byName["native"].Imports);
        var minigolf = byName["minigolf"];
        var nativeImport = minigolf.Imports.Single(i => i.NameHash == GtaHash.Joaat("native"));
        Assert.Equal(byName["native"].ContentHash, nativeImport.ContentHash);
        Assert.Equal((uint)byName["native"].Types.Count, nativeImport.EndType - nativeImport.FirstType);
        // Imported types follow the script's own.
        Assert.Equal((uint)minigolf.Types.Count, minigolf.Imports[1].FirstType);
        // story000, the story game mode, links its 6 MB game logic module gamemodes.story000.
        Assert.Contains(byName["story000"].Imports, i => i.NameHash == GtaHash.Joaat("gamemodes.story000"));
        Assert.Contains(byName["defaultgamemode"].Imports, i => i.NameHash == GtaHash.Joaat("gamemodes"));
        // A base class is a built-in one (0x80000000 | index: System.Object, System.ValueType, System.Enum, ...) or a type
        // of the script or a module it imports; interfaces have none (0xFFFFFFFF).
        Assert.All(minigolf.Types, type => Assert.True(type.BaseType == uint.MaxValue || ((type.BaseType & 0x80000000) != 0
            ? (type.BaseType & 0x3FFF) < (ulong)Gta6ScriptNames.BuiltInTypeCount
            : minigolf.ImportOfType((uint)type.BaseType) != null)));
        Assert.Contains(minigolf.Types, type => type.BaseType == 0x80000029);
        // Entry points start functions.
        var starts = minigolf.Disassemble(out _).Where(i => i.Opcode is 131 or 132 or 398).Select(i => (uint)i.Offset).ToHashSet();
        Assert.Equal(2, minigolf.EntryPoints.Count);
        Assert.All(minigolf.EntryPoints, entry => Assert.Contains(entry.CodeOffset, starts));
    }

    [Gta6DataFact]
    public void ListsAScriptWithNamedImportsAndScriptHashes()
    {
        var names = new Gta6ScriptNames(["shared", "native", "headerdata", "scriptbase", "gamemodes", "gamemodes.story000", "shared.story000",
            "story000", "compoundkoltworkvangarage", "compoundm7weedgrow"]);
        var (_, data) = Scripts(StoryScripts).First(item => Gta6Script.Load(item.Data).NameHash == GtaHash.Joaat("story000"));
        string listing = Gta6ScriptListing.Write(Gta6Script.Load(data), names);
        Assert.Contains("; Name           story000  joaat 0x5B5EEFFE", listing);
        Assert.Contains("gamemodes.story000", listing);
        Assert.Contains("ldc.i4 961793256", listing);
        Assert.Contains("; joaat(\"compoundkoltworkvangarage\")", listing);
        Assert.Contains("\nfunc_", listing);
        Assert.DoesNotContain("not an instruction", listing);
    }

    [Fact]
    public void NamesEngineFunctionsAndBuiltInMethodsFromTheUsersTables()
    {
        // OpenSix ships no name tables; these lines have the layout of the user's own files in the Names folder.
        var natives = new Gta6ScriptNatives();
        natives.AddNatives(["rva\thash\tname\tret\targs", "3C09D00\t0123456789ABCDEF\tENTITY::GET_ENTITY_COORDS\tVec3\tEntity p0",
            "22D3120\tBE0F39BFDF49C015\t\tvoid *\t"]);
        natives.AddBuiltIns(["# class, method, hash, name, return, args, results", "5\t1\t0\tGetTypeFromHandle\t80000013\t1\t1"]);
        Assert.Equal(2, natives.Count);
        Assert.Equal(1, natives.NamedCount);
        var coords = natives.Find(0x3C09D00);
        Assert.NotNull(coords);
        Assert.Equal("ENTITY::GET_ENTITY_COORDS", coords.Name);
        Assert.Equal("Vec3", coords.ReturnType);
        // Without a name, an engine function is shown by its hash.
        Assert.Equal("_0xBE0F39BFDF49C015", natives.Find(0x22D3120)!.DisplayName);
        var typeOf = natives.BuiltIn(5, 1);
        Assert.Equal("GetTypeFromHandle", typeOf?.Name);
        Assert.Equal((1, 1), (typeOf!.Arguments, typeOf.Results));
        Assert.Null(natives.BuiltIn(71, 19));
        // Module names come from archive paths (or the user's list) and are checked by hash.
        var names = new Gta6ScriptNames(["pack/story000/treasurehunterplane.zscript"]);
        Assert.Equal("treasurehunterplane", names.Module(GtaHash.Joaat("treasurehunterplane")));
        Assert.Equal("MoveNext", names.Method(GtaHash.JoaatCaseSensitive("MoveNext")));
        Assert.Equal("System.Threading.Tasks.Task", Gta6ScriptNames.BuiltInType(46));
    }

    [Fact]
    public void ReadsNoTablesWhenTheUserHasNone()
    {
        string missing = Path.Combine(Path.GetTempPath(), "opensix-no-such-folder-" + Guid.NewGuid().ToString("N"), "natives.tsv");
        Assert.Empty(Gta6ScriptNatives.FileLines(missing));
        var natives = new Gta6ScriptNatives();
        natives.AddNatives(Gta6ScriptNatives.FileLines(missing));
        Assert.Equal(0, natives.Count);
        Assert.Null(natives.Find(0x3C09D00));
    }

    [Fact]
    public void ShowsBuiltInMethodsByIndexWithoutATable()
    {
        string folder = Path.Combine(Path.GetTempPath(), $"opensix-builtins-{Guid.NewGuid():N}");
        string user = Path.Combine(folder, "user.tsv"), cache = Path.Combine(folder, "cache.tsv");
        try
        {
            // No table of the user's and none read from an executable.
            var tables = Gta6ScriptNatives.Load(Path.Combine(folder, "natives.tsv"), user, cache);
            Assert.Equal(0, tables.BuiltInCount);
            Assert.Null(tables.BuiltIn(5, 1));
            Assert.Empty(tables.BuiltInMethodNames);

            // A cache read from an executable, then a table of the user's, which wins.
            var typeOf = new Gta6ScriptBuiltInMethod(5, 1, GtaHash.JoaatCaseSensitive("GetTypeFromHandle"), "GetTypeFromHandle", 0x80000005, 1, 1);
            Gta6ScriptNatives.SaveCache(cache, [typeOf], 1234);
            Assert.Equal(1234, Gta6ScriptNatives.CacheSourceLength(cache));
            tables = Gta6ScriptNatives.Load(Path.Combine(folder, "natives.tsv"), user, cache);
            Assert.Equal(typeOf, tables.BuiltIn(5, 1));
            File.WriteAllLines(user, [Gta6ScriptBuiltIns.Header, "5\t1\t0\tMine\t80000013\t2\t0"]);
            tables = Gta6ScriptNatives.Load(Path.Combine(folder, "natives.tsv"), user, cache);
            Assert.Equal("Mine", tables.BuiltIn(5, 1)?.Name);
            Assert.Equal(1, tables.BuiltInCount);
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void FindsNoBuiltInMethodsInAnotherExecutable()
    {
        // A managed assembly is a PE image but not the game's; a file of zeros is not one at all.
        Assert.Null(Gta6ScriptBuiltIns.FindInExecutable(typeof(Gta6ScriptBuiltIns).Assembly.Location));
        string file = Path.Combine(Path.GetTempPath(), $"opensix-not-an-exe-{Guid.NewGuid():N}.exe");
        try
        {
            File.WriteAllBytes(file, new byte[4096]);
            Assert.Null(Gta6ScriptBuiltIns.FindInExecutable(file));
        }
        finally
        {
            File.Delete(file);
        }
    }

    sealed class Gta6ExecutableFactAttribute : FactAttribute
    {
        public Gta6ExecutableFactAttribute()
        {
            if (!File.Exists(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName)))
                Skip = "The GTA VI Xbox Series executable is not available.";
        }
    }

    [Gta6ExecutableFact]
    public void ReadsTheBuiltInMethodsFromTheExecutable()
    {
        var methods = Gta6ScriptBuiltIns.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName));
        Assert.NotNull(methods);
        // The 620 records of game_scarlett_master.exe 1.0.2.1, as table lines, by their SHA-256.
        Assert.Equal(620, methods.Count);
        string lines = string.Concat(methods.Select(method => Gta6ScriptBuiltIns.ToLine(method) + "\n"));
        Assert.Equal("E701AE191D2740E928867A2EE775B9B25E572D27D2C4A3F7E9781A65D98A723F",
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(lines))));
        Assert.Equal(new Gta6ScriptBuiltInMethod(0, 0, 0x9B7C2CE0, ".ctor", 0x80000013, 1, 0), methods[0]);
        // callnative calls method n of a built-in class: Type.GetTypeFromHandle takes the token and returns the type.
        var typeOf = methods.Single(method => method is { Class: 5, Index: 1 });
        Assert.Equal(("GetTypeFromHandle", 0x80000005u, 1, 1), (typeOf.Name, typeOf.ReturnType, typeOf.Arguments, typeOf.Results));
        // Registered with no fixed counts.
        Assert.Equal(new Gta6ScriptBuiltInMethod(20, 21, 0xF9DBB2BB, "IndexOf", 0xFFFFFFFF, -1, -1), methods.Single(method => method is { Class: 20, Index: 21 }));
        Assert.Equal(16, methods.Count(method => method.Name == null));
    }

    [Gta6DataFact]
    public void DecompilesBuiltInCallsWithTheExecutablesRecords()
    {
        var modules = AllModules();
        var script = modules[GtaHash.Joaat("defaultgamemode")];
        var names = new Gta6ScriptNames(["defaultgamemode", "shared", "gamemodes", "native", "headerdata", "scriptbase"]);
        var natives = new Gta6ScriptNatives();
        natives.AddBuiltIns(BuiltIns.Value);
        var decompiled = new Gta6ScriptDecompiler(script, names, hash => modules.GetValueOrDefault(hash), natives).Decompile();
        Assert.Contains("Type.GetTypeFromHandle(typeof(shared.type_20575))", decompiled.Text);
        // Without built-in method records, the method is shown by its index (and its arguments are not known).
        var withoutBuiltIns = new Gta6ScriptDecompiler(script, names, hash => modules.GetValueOrDefault(hash), new Gta6ScriptNatives()).Decompile();
        Assert.Contains("typeof(shared.type_20575).method_1()", withoutBuiltIns.Text);
        Assert.DoesNotContain("GetTypeFromHandle", withoutBuiltIns.Text);
    }

    /// <summary>Real game scripts, decompiled with the user's own engine function names (which OpenSix does not ship).</summary>
    sealed class Gta6NamedDataFactAttribute : FactAttribute
    {
        public Gta6NamedDataFactAttribute()
        {
            if (!File.Exists(Path.Combine(Gta6Folder, StoryScripts)) || !File.Exists(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName)))
                Skip = "The GTA VI Xbox Series files are not available.";
            else if (Gta6ScriptNatives.Shared.NamedCount == 0)
                Skip = "No GTA VI engine function names in the Names folder.";
        }
    }

    /// <summary>All story modules and the boot module by joaat, for resolving imports.</summary>
    static Dictionary<uint, Gta6Script> AllModules() =>
        Scripts(StoryScripts).Concat(Scripts("script.rpf")).Select(item => Gta6Script.Load(item.Data)).ToDictionary(script => script.NameHash);

    [Gta6NamedDataFact]
    public void DecompilesTheDefaultGameMode()
    {
        UseTheExecutablesBuiltIns();
        var modules = AllModules();
        var script = modules[GtaHash.Joaat("defaultgamemode")];
        var names = new Gta6ScriptNames(["defaultgamemode", "shared", "gamemodes", "native", "headerdata", "scriptbase"]);
        var decompiled = new Gta6ScriptDecompiler(script, names, hash => modules.GetValueOrDefault(hash)).Decompile();
        string text = decompiled.Text;
        Assert.Equal(4, decompiled.FunctionCount);
        Assert.Equal(4, decompiled.StructuredCount);
        Assert.Equal(0, decompiled.StackIssues);
        Assert.Contains("static class defaultgamemode", text);
        Assert.Contains("void main()", text);
        // main hands the mode's entry function to scriptbase as a delegate kept in a static.
        Assert.Contains("new Delegate(static_0, func_00000274)", text);
        Assert.Contains("scriptbase.func_000E7678(", text);
        Assert.Contains("Type.GetTypeFromHandle(typeof(shared.type_20575))", text);
        Assert.Contains("gamemodes.func_00036E66(arg_1, 0)", text);
        Assert.DoesNotContain("goto", text);
        Assert.DoesNotContain("__stack_empty", text);
        Assert.Equal(["func_00000000", "func_00000274", "main", "initializer_0x00000300"], decompiled.Functions.Select(f => f.Name));
    }

    [Gta6DataFact]
    public void DecompilesEveryModule()
    {
        UseTheExecutablesBuiltIns();
        var modules = AllModules();
        var names = new Gta6ScriptNames(Gta6ScriptNames.ShippedModuleNames);
        long functions = 0, structured = 0, natives = 0, named = 0, issues = 0, instructions = 0;
        foreach (var script in modules.Values)
        {
            var decompiled = new Gta6ScriptDecompiler(script, names, hash => modules.GetValueOrDefault(hash)).Decompile(textLimit: 8_000_000);
            Assert.True(decompiled.FunctionCount > 0);
            Assert.Contains("static class ", decompiled.Text);
            functions += decompiled.FunctionCount;
            structured += decompiled.StructuredCount;
            natives += decompiled.NativeCalls;
            named += decompiled.NamedNativeCalls;
            issues += decompiled.StackIssues;
            instructions += decompiled.Instructions;
        }
        Assert.Equal(746, modules.Count);
        // 572,832 functions, 89.5% without a goto; 70.8% of 1.31M engine calls named; ~3,000 stack mismatches in 32.7M
        // instructions (calls whose callee or value width the code doesn't give).
        Assert.True(functions > 570_000, $"{functions} functions");
        Assert.True(structured > functions * 85 / 100, $"{structured} of {functions} structured");
        if (Gta6ScriptNatives.Shared.NamedCount > 0)
            Assert.True(named > natives * 70 / 100, $"{named} of {natives} engine calls named");
        Assert.True(issues < instructions / 5000, $"{issues} stack issues in {instructions} instructions");
    }

    [Gta6NamedDataFact]
    public void ListsEngineCallsByName()
    {
        UseTheExecutablesBuiltIns();
        var (_, data) = Scripts(StoryScripts).First(item => Gta6Script.Load(item.Data).NameHash == GtaHash.Joaat("minigolf"));
        var script = Gta6Script.Load(data);
        string listing = Gta6ScriptListing.Write(script, new Gta6ScriptNames());
        Assert.Contains("callcpp PLAYER::PLAYER_PED_ID, 0, 2", listing);
        Assert.Contains("callnative System.Type::GetTypeFromHandle", listing);
        var rows = Gta6ScriptListing.Rows(script);
        Assert.Equal(script.Disassemble(out _).Count, rows.Count(row => row.Offset != null));
        Assert.Contains(rows, row => row.Opcode == "callcpp" && row.Operands.StartsWith("PLAYER::PLAYER_PED_ID", StringComparison.Ordinal));
    }

    [Gta6DataFact]
    public void ReadsTheBootScriptInScriptRpf()
    {
        // The exe starts this module by hash at boot: joaat("animscript.game").
        var scripts = Scripts("script.rpf").ToList();
        var boot = Gta6Script.Load(Assert.Single(scripts).Data);
        Assert.Equal(GtaHash.Joaat("animscript.game"), boot.NameHash);
        Assert.Single(boot.Imports);
        boot.Disassemble(out int error);
        Assert.Equal(-1, error);
    }
}
