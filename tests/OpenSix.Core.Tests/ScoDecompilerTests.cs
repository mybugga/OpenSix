using System.Buffers.Binary;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

public sealed class ScoDecompilerTests
{
    static readonly uint Wait = GtaHash.Joaat("WAIT");
    static readonly uint GameTimer = GtaHash.Joaat("GET_GAME_TIMER");

    [Fact]
    public void RebuildsIfElseWithTypedLocals()
    {
        var code = new Assembler()
            .Enter(0, 3)
            .Push(5).Op(0x38).Op(0x32)                   // iVar2 = 5
            .Op(0x38).Op(0x31).Push(3).Op(0x0A).Jf("else") // if (iVar2 > 3)
            .Push(0).Native(Wait, 1, 0).J("end")
            .Label("else").Push(100).Native(Wait, 1, 0)
            .Label("end").Ret(0, 0);
        var listing = Decompile(code).HighLevel();
        Assert.Equal(0, listing.FallbackFunctions);
        Assert.Equal(Lines(
            "void main()",
            "{",
            "    int iVar2;",
            "",
            "    iVar2 = 5;",
            "    if (iVar2 > 3)",
            "    {",
            "        WAIT( 0 );",
            "    }",
            "    else",
            "    {",
            "        WAIT( 100 );",
            "    }",
            "    return;",
            "}"), listing.Text);
        Assert.Equal(new ScoListingFunction("main", 0, 0), Assert.Single(listing.Functions));
    }

    [Fact]
    public void RebuildsWhileLoopsWithIncrementsAndBreaks()
    {
        var code = new Assembler()
            .Enter(0, 3)
            .Push(0).Op(0x38).Op(0x32)
            .Label("loop").Op(0x38).Op(0x31).Push(10).Op(0x0C).Jf("end")   // while (iVar2 < 10)
            .Op(0x38).Op(0x31).Push(1).Op(0x01).Op(0x38).Op(0x32)          // iVar2++
            .Native(GameTimer, 0, 1).Push(5000).Op(0x0A).Jt("end")          // if (GET_GAME_TIMER() > 5000) break
            .Push(0).Native(Wait, 1, 0)
            .J("loop")
            .Label("end").Ret(0, 0);
        var text = Decompile(code).HighLevel().Text;
        Assert.Contains(Lines(
            "    while (iVar2 < 10)",
            "    {",
            "        iVar2++;",
            "        if (GET_GAME_TIMER() > 5000)",
            "        {",
            "            break;",
            "        }",
            "        WAIT( 0 );",
            "    }",
            "    return;"), text);
    }

    [Fact]
    public void RebuildsEndlessLoopsAndSwitchStatements()
    {
        var code = new Assembler()
            .Enter(0, 3)
            .Label("top")
            .Op(0x38).Op(0x31)
            .Switch(("one", 1), ("two", 2), ("one", 3)).J("default")
            .Label("one").Push(1).Native(Wait, 1, 0).J("after")
            .Label("two").Push(2).Native(Wait, 1, 0).J("after")
            .Label("default").Push(3).Native(Wait, 1, 0)
            .Label("after").J("top");
        var decompiler = Decompile(code);
        var listing = decompiler.HighLevel();
        Assert.Equal(0, listing.FallbackFunctions);
        Assert.Contains(Lines(
            "    while (true)",
            "    {",
            "        switch (iVar2)",
            "        {",
            "            case 1:",
            "            case 3:",
            "            WAIT( 1 );",
            "            break;",
            "            case 2:",
            "            WAIT( 2 );",
            "            break;",
            "            default:",
            "            WAIT( 3 );",
            "            break;",
            "        }",
            "    }"), listing.Text);

        string flow = decompiler.ControlFlow().Text;
        Assert.Contains(Lines(
            "asm sub_0(...)",
            "{",
            "    enter 0 3",
            "    while (...) ",
            "    {",
            "        pframe2",
            "        pget",
            "        switch  (...) ",
            "        {",
            "              case 1:",
            "              case 3:",
            "            ipush1 1",
            "            native WAIT 1 0",
            "            break"), flow);
    }

    [Fact]
    public void NamesCallsReturnsAndParametersAsOpenIvDoes()
    {
        var code = new Assembler()
            .Enter(0, 3)
            .Push(7).Call("double").Op(0x38).Op(0x32)
            .Op(0x38).Op(0x31).Push(2).Call("pair").Op(0x2C)
            .Ret(0, 0)
            .Label("double").Enter(1, 4)
            .Op(0x36).Op(0x31).Push(2).Op(0x03).Op(0x39).Op(0x32)     // Var3 = Param0 * 2
            .Op(0x39).Op(0x31).Ret(1, 1)
            .Label("pair").Enter(2, 4)
            .FPush(1.5f).Op(0x37).Op(0x31).Op(0x25).Op(0x10).Ret(2, 1);
        var decompiler = Decompile(code);
        var listing = decompiler.HighLevel();
        int doubleAt = code.Address("double"), pairAt = code.Address("pair");
        Assert.Contains($"    iVar2 = sub_{doubleAt}( 7 );", listing.Text);
        Assert.Contains($"    sub_{pairAt}( iVar2, 2 );", listing.Text);
        Assert.Contains(Lines(
            $"int sub_{doubleAt}(int iParam0)",
            "{",
            "    int Result;",
            "",
            "    Result = iParam0 * 2;",
            "    return Result;",
            "}"), listing.Text);
        Assert.Contains($"float sub_{pairAt}(unknown uParam0, int iParam1)", listing.Text);
        Assert.Contains("    return 1.50000000 * iParam1;", listing.Text);
        Assert.Equal(["main", $"sub_{doubleAt}", $"sub_{pairAt}"], listing.Functions.Select(f => f.Name));
    }

    [Fact]
    public void FoldsPushesAndDropsInTheAsmListLikeOpenIv()
    {
        var code = new Assembler()
            .Enter(0, 8)
            .Push(5).Push(4).Op(0x3E).Op(0x32)        // ipush 5, ipush 4 + pframe -> nop + pframe 4
            .Push(0).Push(0).Op(0x2C).Op(0x2C)
            .Push(12).Op(0x40).Op(0x31).Op(0x2C)
            .Label("sw").Push(1).Switch(("c", 1)).J("c")
            .Label("c").SPush("hi").Op(0x2C)
            .Ret(0, 0);
        var rows = Decompile(code).Asm();
        Assert.Equal("0 enter 0 8", rows[0].Text);
        Assert.Equal(["nop", "pframe"], rows.Skip(2).Take(2).Select(r => r.Opcode));
        Assert.Equal("4", rows[3].Parameters);
        Assert.Contains(rows, r => r is { Opcode: "drop", Parameters: "2" });
        Assert.Contains(rows, r => r is { Opcode: "pglobal", Parameters: "12" });
        int switchRow = rows.ToList().FindIndex(r => r.Opcode == "switch");
        Assert.Equal("1:", rows[switchRow].Parameters);
        Assert.Equal(ScoAsmRowKind.SwitchCase, rows[switchRow + 1].Kind);
        Assert.Equal($" | 1: @{code.Address("c")}", rows[switchRow + 1].Text);
        Assert.Equal(($"  j @{code.Address("c")}", ScoAsmRowKind.SwitchDefault), (rows[switchRow + 2].Text, rows[switchRow + 2].Kind));
        Assert.Equal("spush \"hi\"", rows[switchRow + 3].Text[(rows[switchRow + 3].Text.IndexOf(' ') + 1)..]);
        var highLevel = Decompile(code).HighLevel().Text;
        Assert.Contains("    iVar4 = 5;", highLevel);
        Assert.DoesNotContain("g_U12;", highLevel);
    }

    [Fact]
    public void ResolvesNativeNamesFromTheCallerAndFallsBackToOpenIvsNumberedNames()
    {
        var code = new Assembler().Enter(0, 2).Native(0x1234, 0, 0).Native(0x5678, 0, 0).Ret(0, 0);
        var decompiler = new ScoDecompiler(Script(code), new Dictionary<uint, string> { [0x1234] = "PRINT_HELP" });
        var text = decompiler.HighLevel().Text;
        Assert.Contains("    PRINT_HELP();", text);
        Assert.Contains("    N_22136();", text);
        Assert.Contains(decompiler.Asm(), r => r.Parameters == "PRINT_HELP 0 0");
    }

    [Fact]
    public void FallsBackToAsmCommentsInsteadOfThrowing()
    {
        // A call to an address where no function starts cannot be decompiled.
        var broken = new Assembler().Enter(0, 2).Call("middle").Label("middle").Push(1).Op(0x2C).Ret(0, 0);
        var listing = Decompile(broken).HighLevel();
        Assert.Equal(1, listing.FallbackFunctions);
        Assert.Contains("    // call sub_", listing.Text);
        Assert.Contains("    // ret 0 0", listing.Text);

        // catch and throw have no high level form and stay inline.
        var unusual = new Assembler().Enter(0, 2).Op(0x49).Push(0).Native(Wait, 1, 0).Ret(0, 0);
        var text = Decompile(unusual).HighLevel().Text;
        Assert.Contains("    // catch", text);
        Assert.Contains("    WAIT( 0 );", text);
    }

    [Fact]
    public void ReadsOpenIvBuildNames()
    {
        Assert.Equal("Grand Theft Auto IV (PC)", ScoDecompiler.BuildName(0x7E204400));
        Assert.Equal("EfLC: The Ballad of Gay Tony (PC)", ScoDecompiler.BuildName(0x394BA44A));
        Assert.Equal("", ScoDecompiler.BuildName(12345));
    }

    [Fact]
    public void NeverThrowsOnRandomBytecode()
    {
        var random = new Random(1502);
        for (int run = 0; run < 400; run++)
        {
            var code = RandomCode(random);
            ScoScript script;
            try
            {
                script = Script(code);
            }
            catch (InvalidDataException)
            {
                continue;
            }
            var decompiler = new ScoDecompiler(script);
            Assert.NotNull(decompiler.Asm());
            Assert.NotNull(decompiler.ControlFlow().Text);
            Assert.NotNull(decompiler.HighLevel().Text);
        }
    }

    [Fact]
    public void DecompilesTheContainerFixtureWithoutThrowing()
    {
        byte[] code =
        [
            0x2F, 1, 4, 0, 0x50, 0x28, 0x34, 0x12, 0x2D, 1, 0, 0xAC, 0x16, 0x67, 0x26,
            0x43, 5, (byte)'a', 13, 34, 92, 0, 0x42, 1, 0xF9, 0xFF, 0xFF, 0xFF, 43, 0, 0, 0,
            0x22, 49, 0, 0, 0, 0x2E, 46, 0, 0, 0, 0x2B, 0x00, 0x45, 0x20, 0x30, 0, 0,
        ];
        var decompiler = new ScoDecompiler(Script(code));
        Assert.Equal(12, decompiler.Asm().Count(r => r.Address != null) + 1); // the switch default j folds into the switch
        Assert.StartsWith("void main(unknown uParam0)", decompiler.HighLevel().Text);
        Assert.StartsWith("asm sub_0(...)", decompiler.ControlFlow().Text);
    }

    static byte[] RandomCode(Random random)
    {
        var code = new Assembler().Enter(random.Next(3), 2 + random.Next(6));
        int count = random.Next(1, 40);
        for (int i = 0; i < count; i++)
            code.Label("l" + i).RandomOp(random, count);
        code.Label("l" + count).Ret(0, 0);
        return code.Build();
    }

    static ScoDecompiler Decompile(Assembler code) => new(Script(code.Build()));

    static ScoScript Script(byte[] code)
    {
        byte[] file = new byte[24 + code.Length];
        "SCR\r"u8.CopyTo(file);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(4), code.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(20), 0x7E204400);
        code.CopyTo(file, 24);
        return ScoScript.Load(file);
    }

    static string Lines(params string[] lines) => string.Concat(lines.Select(line => line + "\r\n"));

    /// <summary>Assembles GTA IV PC script bytecode with labels resolved to absolute code offsets.</summary>
    sealed class Assembler
    {
        readonly List<byte> bytes = [];
        readonly Dictionary<string, int> labels = [];
        readonly List<(int At, string Label)> fixups = [];

        public static implicit operator byte[](Assembler assembler) => assembler.Build();

        public int Address(string label) => labels[label];

        public Assembler Op(byte opcode)
        {
            bytes.Add(opcode);
            return this;
        }

        public Assembler Label(string name)
        {
            labels[name] = bytes.Count;
            return this;
        }

        public Assembler Push(int value)
        {
            if (value is >= -16 and <= 159)
                return Op((byte)(value + 0x60));
            if (value is >= 0 and <= ushort.MaxValue)
                return Op(0x28).U16((ushort)value);
            return Op(0x29).U32((uint)value);
        }

        public Assembler FPush(float value) => Op(0x2A).U32(BitConverter.SingleToUInt32Bits(value));

        public Assembler SPush(string value)
        {
            Op(0x43).Op((byte)(value.Length + 1));
            foreach (char c in value)
                Op((byte)c);
            return Op(0);
        }

        public Assembler Enter(int parameters, int frame) => Op(0x2F).Op((byte)parameters).U16((ushort)frame);
        public Assembler Ret(int parameters, int returns) => Op(0x30).Op((byte)parameters).Op((byte)returns);
        public Assembler Native(uint hash, int arguments, int returns) => Op(0x2D).Op((byte)arguments).Op((byte)returns).U32(hash);
        public Assembler J(string label) => Op(0x22).Fixup(label);
        public Assembler Jf(string label) => Op(0x23).Fixup(label);
        public Assembler Jt(string label) => Op(0x24).Fixup(label);
        public Assembler Call(string label) => Op(0x2E).Fixup(label);

        public Assembler Switch(params (string Label, int Value)[] cases)
        {
            Op(0x42).Op((byte)cases.Length);
            foreach (var (label, value) in cases)
                U32((uint)value).Fixup(label);
            return this;
        }

        public Assembler RandomOp(Random random, int labelCount)
        {
            string label() => "l" + random.Next(labelCount + 1);
            int pick = random.Next(16);
            return pick switch
            {
                0 => Push(random.Next(-20, 70000)),
                1 => FPush((float)random.NextDouble()),
                2 => Op((byte)(0x36 + random.Next(8))),
                3 => Op((byte)random.Next(0x01, 0x22)),
                4 => Jf(label()),
                5 => J(label()),
                6 => Jt(label()),
                7 => Native(Wait, random.Next(3), random.Next(2)),
                8 => Op(0x31),
                9 => Op(0x32),
                10 => Op(0x2C),
                11 => Op(0x2B),
                12 => Switch(("l" + random.Next(labelCount + 1), random.Next(5)), (label(), 7)),
                13 => Op((byte)(0x33 + random.Next(0x0F))),
                14 => SPush("x").Op((byte)(0x45 + random.Next(4))).Op(16),
                _ => Ret(random.Next(2), random.Next(2)),
            };
        }

        Assembler U16(ushort value)
        {
            bytes.Add((byte)value);
            bytes.Add((byte)(value >> 8));
            return this;
        }

        Assembler U32(uint value)
        {
            for (int i = 0; i < 4; i++)
                bytes.Add((byte)(value >> (8 * i)));
            return this;
        }

        Assembler Fixup(string label)
        {
            fixups.Add((bytes.Count, label));
            return U32(0);
        }

        public byte[] Build()
        {
            byte[] result = bytes.ToArray();
            foreach (var (at, label) in fixups)
                BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(at), labels[label]);
            return result;
        }
    }
}
