using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.GtaIv;

public enum ScoStorage
{
    Plain,
    EncryptedSegments,
    EncryptedDeflate,
}

public readonly record struct ScoBranch(uint Address, int? CaseValue = null);

/// <summary>A GTA IV PC script instruction at a byte offset relative to the code segment.</summary>
public sealed record ScoInstruction(int Offset, int Length, byte Opcode, string Mnemonic, string Operands,
    IReadOnlyList<ScoBranch> Branches, uint? NativeHash);

/// <summary>A GTA IV or EFLC SCO container and its read-only instruction listing.</summary>
public sealed class ScoScript
{
    const int HeaderSize = 24;
    const uint PlainMagic = 0x0D524353;
    const uint EncryptedMagic = 0x0E726373;
    const uint CompressedMagic = 0x0E726353;

    static readonly string[] mnemonics =
    [
        "nop", "iadd", "isub", "imul", "idiv", "imod", "not", "ineg",
        "icmpeq", "icmpne", "icmpgt", "icmpge", "icmplt", "icmple", "fadd", "fsub",
        "fmul", "fdiv", "fmod", "fneg", "fcmpeq", "fcmpne", "fcmpgt", "fcmpge",
        "fcmplt", "fcmple", "vadd", "vsub", "vmul", "vdiv", "vneg", "and",
        "or", "xor", "j", "jf", "jt", "itof", "ftoi", "ftov",
        "ipush2", "ipush", "fpush", "dup", "drop", "native", "call", "enter",
        "ret", "pget", "pset", "ppeekset", "pnget", "pnset", "pframe0", "pframe1",
        "pframe2", "pframe3", "pframe4", "pframe5", "pframe6", "pframe7", "pframe", "plocal",
        "pglobal", "parray", "switch", "spush", "pstate", "scpy", "itos", "sadd",
        "saddi", "catch", "throw", "sncpy", "X_getProtect", "X_setProtect", "X_refProtect",
    ];

    static readonly IReadOnlyDictionary<uint, string> commonNatives = BuildNativeNames();

    public ScoStorage Storage { get; }
    public int CodeSize { get; }
    public uint Flags { get; }
    public uint Signature { get; }
    public IReadOnlyList<int> Globals { get; }
    public IReadOnlyList<int> PublicVariables { get; }
    public IReadOnlyList<ScoInstruction> Instructions { get; }

    /// <summary>The decoded code segment the instruction offsets point into.</summary>
    public ReadOnlyMemory<byte> Code { get; }

    ScoScript(ScoStorage storage, ReadOnlySpan<byte> payload, int codeSize, int globalSize, uint flags, uint signature)
    {
        Storage = storage;
        CodeSize = codeSize;
        Flags = flags;
        Signature = signature;
        Code = payload[..codeSize].ToArray();
        Instructions = Disassemble(payload[..codeSize]);
        Globals = ReadVariables(payload.Slice(codeSize, globalSize));
        PublicVariables = ReadVariables(payload[(codeSize + globalSize)..]);
    }

    public static bool HasSignature(ReadOnlySpan<byte> file) =>
        file.Length >= 4 && U32(file) is PlainMagic or EncryptedMagic or CompressedMagic;

    public static ScoScript Load(ReadOnlySpan<byte> file, byte[]? key = null)
    {
        if (file.Length < HeaderSize || !HasSignature(file))
            throw new InvalidDataException("This file has no supported GTA IV or EFLC SCO header.");
        uint magic = U32(file);
        uint flags = U32(file[16..]);
        uint signature = U32(file[20..]);
        long codeSize = U32(file[4..]);
        long globalSize = U32(file[8..]) * 4L;
        long publicSize = U32(file[12..]) * 4L;
        long decodedSize = codeSize + globalSize + publicSize;
        if (decodedSize > Array.MaxLength)
            throw new InvalidDataException("The SCO header declares more data than can be loaded.");
        var stored = file[HeaderSize..];
        if (magic == PlainMagic)
        {
            if (stored.Length < decodedSize)
                throw new InvalidDataException("The SCO code or variable segment is truncated.");
            return new ScoScript(ScoStorage.Plain, stored[..(int)decodedSize], (int)codeSize, (int)globalSize, flags, signature);
        }

        if (magic == EncryptedMagic && stored.Length < decodedSize ||
            magic == CompressedMagic && (stored.Length < 4 || U32(stored) > stored.Length - 4))
            throw new InvalidDataException("The encrypted SCO payload is truncated.");
        if (key is not { Length: 32 })
            throw new InvalidOperationException("Opening this encrypted SCO requires the GTA IV or EFLC AES key.");

        using var aes = Aes.Create();
        aes.Key = key;
        if (magic == EncryptedMagic)
        {
            byte[] payload = stored[..(int)decodedSize].ToArray();
            Decrypt(aes, payload.AsSpan(0, (int)codeSize));
            Decrypt(aes, payload.AsSpan((int)codeSize, (int)globalSize));
            Decrypt(aes, payload.AsSpan((int)(codeSize + globalSize)));
            return new ScoScript(ScoStorage.EncryptedSegments, payload, (int)codeSize, (int)globalSize, flags, signature);
        }

        byte[] compressed = stored.Slice(4, (int)U32(stored)).ToArray();
        Decrypt(aes, compressed);
        using var input = new ZLibStream(new MemoryStream(compressed, writable: false), CompressionMode.Decompress);
        using var decoded = new MemoryStream();
        Span<byte> buffer = stackalloc byte[8192];
        int read;
        while ((read = input.Read(buffer)) != 0)
        {
            if (decoded.Length > decodedSize - read)
                throw new InvalidDataException("The inflated SCO payload exceeds its declared size.");
            decoded.Write(buffer[..read]);
        }
        if (decoded.Length != decodedSize)
            throw new InvalidDataException("The inflated SCO payload is shorter than declared.");
        return new ScoScript(ScoStorage.EncryptedDeflate, decoded.GetBuffer().AsSpan(0, (int)decodedSize),
            (int)codeSize, (int)globalSize, flags, signature);
    }

    public string ToDisassembly(IReadOnlyDictionary<uint, string>? nativeNames = null)
    {
        var text = new StringBuilder();
        using var output = new StringWriter(text, CultureInfo.InvariantCulture);
        WriteDisassembly(output, nativeNames);
        return text.ToString();
    }

    public void WriteDisassembly(TextWriter output, IReadOnlyDictionary<uint, string>? nativeNames = null)
    {
        output.WriteLine($"; GTA IV / EFLC SCO | {CodeSize:N0} code bytes | {Globals.Count:N0} globals | {PublicVariables.Count:N0} public variables");
        output.WriteLine($"; Flags 0x{Flags:X8} | Signature 0x{Signature:X8} | {Storage switch
        {
            ScoStorage.Plain => "Plain",
            ScoStorage.EncryptedSegments => "AES-encrypted segments",
            _ => "AES-encrypted zlib",
        }}");
        output.WriteLine();
        var addresses = Instructions.Select(instruction => (uint)instruction.Offset).Append((uint)CodeSize).ToHashSet();
        var targets = Instructions.SelectMany(instruction => instruction.Branches).Select(branch => branch.Address).ToHashSet();
        foreach (var instruction in Instructions)
        {
            if (targets.Contains((uint)instruction.Offset))
                output.WriteLine($"L_{instruction.Offset:X8}:");
            output.Write($"{instruction.Offset:X8}  {instruction.Mnemonic,-13}");
            if (instruction.NativeHash is uint hash)
            {
                var name = nativeNames?.GetValueOrDefault(hash) ?? commonNatives.GetValueOrDefault(hash);
                if (name != null)
                    output.Write(name + " ");
                output.Write($"0x{hash:X8} ");
            }
            output.Write(instruction.Operands);
            for (int i = 0; i < instruction.Branches.Count; i++)
            {
                var branch = instruction.Branches[i];
                if (i != 0)
                    output.Write(", ");
                if (branch.CaseValue is int value)
                    output.Write(FormattableString.Invariant($"{value}: "));
                output.Write(addresses.Contains(branch.Address) ? $"L_{branch.Address:X8}" : $"0x{branch.Address:X8} (invalid target)");
            }
            output.WriteLine();
        }
        if (targets.Contains((uint)CodeSize))
            output.WriteLine($"L_{CodeSize:X8}: ; end of code");
    }

    /// <summary>The name OpenSix knows for a native hash, from <paramref name="nativeNames"/> or the built-in list.</summary>
    public static string? NativeName(uint hash, IReadOnlyDictionary<uint, string>? nativeNames = null) =>
        nativeNames?.GetValueOrDefault(hash) ?? commonNatives.GetValueOrDefault(hash);

    /// <summary>The string-literal encoding used by <c>spush</c>: the system ANSI code page, as the game reads it.</summary>
    internal static Encoding StringEncoding =>
        CodePagesEncodingProvider.Instance.GetEncoding(CultureInfo.CurrentCulture.TextInfo.ANSICodePage) ?? Encoding.Latin1;

    internal static string QuoteString(string value) => Quote(value);

    static IReadOnlyList<ScoInstruction> Disassemble(ReadOnlySpan<byte> code)
    {
        var result = new List<ScoInstruction>();
        var reader = new CodeReader(code);
        var encoding = StringEncoding;
        while (reader.Position < code.Length)
        {
            int at = reader.Position;
            reader.InstructionOffset = at;
            byte opcode = reader.Byte();
            if (opcode == 0x4F)
                throw new InvalidDataException($"Undefined SCO opcode 0x4F at code offset 0x{at:X8}.");
            string mnemonic = opcode >= 0x50 ? "ipush1" : mnemonics[opcode];
            string operands = "";
            uint? hash = null;
            ScoBranch[] branches = [];
            switch (opcode)
            {
                case 0x22 or 0x23 or 0x24 or 0x2E:
                    branches = [new(reader.UInt32())];
                    break;
                case 0x28:
                    operands = reader.UInt16().ToString(CultureInfo.InvariantCulture);
                    break;
                case 0x29:
                    operands = ((int)reader.UInt32()).ToString(CultureInfo.InvariantCulture);
                    break;
                case 0x2A:
                    operands = BitConverter.UInt32BitsToSingle(reader.UInt32()).ToString("R", CultureInfo.InvariantCulture);
                    break;
                case 0x2D:
                    operands = FormattableString.Invariant($"args={reader.Byte()} returns={reader.Byte()}");
                    hash = reader.UInt32();
                    break;
                case 0x2F:
                    operands = FormattableString.Invariant($"args={reader.Byte()} locals={reader.UInt16()}");
                    break;
                case 0x30:
                    operands = FormattableString.Invariant($"args={reader.Byte()} returns={reader.Byte()}");
                    break;
                case 0x42:
                    branches = new ScoBranch[reader.Byte()];
                    for (int i = 0; i < branches.Length; i++)
                    {
                        int value = (int)reader.UInt32();
                        branches[i] = new(reader.UInt32(), value);
                    }
                    break;
                case 0x43:
                    int length = reader.Byte();
                    var bytes = reader.Take(length);
                    if (!bytes.IsEmpty && bytes[^1] == 0)
                        bytes = bytes[..^1];
                    operands = Quote(encoding.GetString(bytes));
                    break;
                case 0x45 or 0x46 or 0x47 or 0x48:
                    operands = reader.Byte().ToString(CultureInfo.InvariantCulture);
                    break;
                case >= 0x50:
                    operands = (opcode - 0x60).ToString(CultureInfo.InvariantCulture);
                    break;
            }
            result.Add(new ScoInstruction(at, reader.Position - at, opcode, mnemonic, operands, branches, hash));
        }
        return result;
    }

    static int[] ReadVariables(ReadOnlySpan<byte> bytes)
    {
        var values = new int[bytes.Length / 4];
        for (int i = 0; i < values.Length; i++)
            values[i] = BinaryPrimitives.ReadInt32LittleEndian(bytes[(i * 4)..]);
        return values;
    }

    static void Decrypt(Aes aes, Span<byte> bytes)
    {
        var blocks = bytes[..(bytes.Length & ~15)];
        for (int pass = 0; pass < 16 && !blocks.IsEmpty; pass++)
            aes.DecryptEcb(blocks, blocks, PaddingMode.None);
    }

    static uint U32(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt32LittleEndian(bytes);

    static string Quote(string value)
    {
        var text = new StringBuilder("\"");
        foreach (char character in value)
            text.Append(character switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                '\r' => "\\r",
                '\n' => "\\n",
                '\t' => "\\t",
                _ when char.IsControl(character) => $"\\u{(int)character:X4}",
                _ => character.ToString(),
            });
        return text.Append('"').ToString();
    }

    static IReadOnlyDictionary<uint, string> BuildNativeNames()
    {
        // The named GTA IV natives have a Jenkins hash in early builds and a separate ID in 1.0.7.0+.
        (uint Id, string Name)[] known =
        [
            (644290220, "WAIT"), (734863050, "TERMINATE_THIS_SCRIPT"), (36384169, "GET_GAME_TIMER"),
            (228673194, "GET_FRAME_COUNT"), (543432870, "GET_FRAME_TIME"), (1659050438, "GET_PLAYER_ID"),
            (1360286889, "GET_PLAYER_CHAR"), (727451366, "GET_CHAR_COORDINATES"), (1345016197, "REQUEST_MODEL"),
            (1314998282, "HAS_MODEL_LOADED"), (1761571173, "GET_HASH_KEY"),
        ];
        var names = new Dictionary<uint, string>();
        foreach (var (id, name) in known)
        {
            names.Add(id, name);
            names.TryAdd(GtaHash.Joaat(name), name);
        }
        return names;
    }

    ref struct CodeReader(ReadOnlySpan<byte> code)
    {
        readonly ReadOnlySpan<byte> bytes = code;
        public int Position { get; private set; }
        public int InstructionOffset { get; set; }

        public byte Byte() => Take(1)[0];
        public ushort UInt16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
        public uint UInt32() => U32(Take(4));

        public ReadOnlySpan<byte> Take(int size)
        {
            if (size > bytes.Length - Position)
                throw new InvalidDataException($"Truncated SCO instruction at code offset 0x{InstructionOffset:X8}.");
            var value = bytes.Slice(Position, size);
            Position += size;
            return value;
        }
    }
}
