using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Xml;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// A GTA VI (Xbox Series) shader group database (<c>.sgd5</c>, in <c>shaders.rpf</c>): every compiled effect of the
/// game in one file, read by the game's "fxdb" loader. Layout: <c>SGD5</c>, a 64-bit hash, the shared constant buffer
/// layouts, the shared parameter table, six program tables (vertex, pixel, geometry, two unused stages, compute) of
/// named Xbox shader binaries, then the effects, which refer to programs by index and carry their techniques, passes,
/// render states, parameters and own constant buffers. Read from a stream; the shader code is skipped, not loaded.
/// </summary>
public sealed class Gta6ShaderGroupDatabase
{
    public const uint Magic4 = 0x34444753, Magic5 = 0x35444753; // "SGD4", "SGD5"

    /// <summary>Program stages in table order. The fourth and fifth tables are empty in the game's files.</summary>
    public static readonly string[] StageNames = ["VS", "PS", "GS", "HS", "DS", "CS"];

    public uint Magic { get; private init; }
    public ulong Hash { get; private init; }
    public IReadOnlyList<Gta6ShaderConstantBuffer> ConstantBuffers { get; private init; } = [];
    public IReadOnlyList<Gta6ShaderParameter> Parameters { get; private init; } = [];
    public IReadOnlyList<IReadOnlyList<Gta6ShaderProgram>> Programs { get; private init; } = [];
    public IReadOnlyList<Gta6ShaderEffect> Effects { get; private init; } = [];
    /// <summary>Bytes after the last effect (5 in the game's files: <c>01 00 00 00 00</c>).</summary>
    public int TrailingBytes { get; private init; }

    public static bool IsShaderGroupDatabase(ReadOnlySpan<byte> start) =>
        start.Length >= 4 && (BinaryPrimitives.ReadUInt32LittleEndian(start) | 0x1000000) == Magic5;

    public static Gta6ShaderGroupDatabase Read(Stream input)
    {
        var reader = new Reader(input);
        uint magic = reader.U32();
        if ((magic | 0x1000000) != Magic5)
            throw new InvalidDataException("This is not a GTA VI shader group database (SGD5).");
        ulong hash = magic == Magic5 ? reader.U64() : 0;
        var buffers = new List<Gta6ShaderConstantBuffer>();
        for (uint i = 0, count = reader.Count(); i < count; i++)
            buffers.Add(Gta6ShaderConstantBuffer.Parse(reader.Bytes(reader.Count())));
        var parameters = Gta6ShaderParameter.ParseTable(reader.Bytes(reader.Count()));
        var programs = new List<IReadOnlyList<Gta6ShaderProgram>>();
        for (int stage = 0; stage < 6; stage++)
        {
            var table = new List<Gta6ShaderProgram>();
            for (uint i = 0, count = reader.Count(); i < count; i++)
                table.Add(ReadProgram(reader));
            programs.Add(table);
        }
        var effects = new List<Gta6ShaderEffect>();
        for (uint i = 0, count = reader.Count(); i < count; i++)
            effects.Add(ReadEffect(reader));
        return new Gta6ShaderGroupDatabase
        {
            Magic = magic, Hash = hash, ConstantBuffers = buffers, Parameters = parameters, Programs = programs, Effects = effects,
            TrailingBytes = (int)Math.Min(int.MaxValue, reader.Remaining()),
        };
    }

    // name (u8 length, NUL-terminated); u8 version; u32 code size; code; u64 hash; 144-byte header; u32 size; binding data
    static Gta6ShaderProgram ReadProgram(Reader reader)
    {
        string name = reader.ShortString();
        byte version = reader.U8();
        uint codeSize = reader.Count();
        long offset = reader.Position;
        reader.Skip(codeSize);
        ulong hash = reader.U64();
        reader.Skip(144);
        uint bindingSize = reader.Count();
        reader.Skip(bindingSize);
        return new Gta6ShaderProgram(name, version, codeSize, offset, hash, bindingSize);
    }

    static Gta6ShaderEffect ReadEffect(Reader reader)
    {
        string name = reader.ShortString();
        uint dataSize = reader.U32();
        var programs = new uint[6][];
        for (int stage = 0; stage < 6; stage++)
        {
            programs[stage] = new uint[reader.Count(1 << 16)];
            for (int i = 0; i < programs[stage].Length; i++)
                programs[stage][i] = reader.U32();
        }
        reader.Skip(72 + 8);
        int rasterizer = Records(reader, 16), depthStencil = Records(reader, 24), blend = Records(reader, 68), samplers = Records(reader, 36);
        var techniqueWords = new uint[reader.Count(1 << 16)];
        for (int i = 0; i < techniqueWords.Length; i++)
            techniqueWords[i] = reader.U32();
        var passes = new byte[reader.Count(1 << 16)][];
        for (int i = 0; i < passes.Length; i++)
            passes[i] = reader.Bytes(24);
        var passLists = new uint[reader.Count(1 << 24)];
        for (int i = 0; i < passLists.Length; i++)
            passLists[i] = reader.U32();
        uint defaults = reader.U32();
        if (defaults != 0x80000000)
            reader.Skip(defaults);
        var parameters = Gta6ShaderParameter.ParseTable(reader.Bytes(reader.Count()));
        uint bindingSize = reader.Count();
        reader.Skip(bindingSize);
        uint bufferWord = reader.U32();
        var buffers = new List<Gta6ShaderEffectBuffer>();
        for (uint i = 0; i < (bufferWord & 0xFFFFFF); i++)
        {
            uint size = reader.U32();
            buffers.Add(size == 0x80000000 ? new Gta6ShaderEffectBuffer(reader.U32(), null) : new Gta6ShaderEffectBuffer(0, Gta6ShaderConstantBuffer.Parse(reader.Bytes(size))));
        }
        byte[] strings = reader.Bytes(reader.Count());
        var techniques = techniqueWords.Select(word => new Gta6ShaderTechnique(CString(strings, (int)(word & 0x7FFF)), (int)((word >> 15) & 0x1FF), (int)(word >> 24))).ToList();
        return new Gta6ShaderEffect(name, dataSize, programs, techniques, passes, passLists, parameters, buffers, rasterizer, depthStencil, blend, samplers,
            defaults == 0x80000000 ? -1 : (int)defaults, (int)bindingSize);

        static int Records(Reader reader, int size)
        {
            uint count = reader.Count(1 << 16);
            reader.Skip((long)count * size);
            return (int)count;
        }
    }

    internal static string CString(ReadOnlySpan<byte> bytes, int offset)
    {
        if (offset < 0 || offset >= bytes.Length)
            return "";
        var rest = bytes[offset..];
        int end = rest.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end < 0 ? rest : rest[..end]);
    }

    /// <summary>
    /// The database as an XML listing: programs per stage (name, version, code size, hash), shared constant buffers and
    /// parameters, and each effect's techniques with their passes' programs. <paramref name="hashName"/> names hashes.
    /// </summary>
    public byte[] ToXml(Func<uint, string?>? hashName = null)
    {
        var output = new MemoryStream();
        using (var xml = XmlWriter.Create(output, new XmlWriterSettings { Indent = true, Encoding = new UTF8Encoding(true) }))
        {
            xml.WriteStartElement("ShaderGroupDatabase");
            xml.WriteAttributeString("version", Magic == Magic5 ? "SGD5" : "SGD4");
            xml.WriteAttributeString("hash", $"0x{Hash:X16}");
            xml.WriteStartElement("ConstantBuffers");
            Count(xml, ConstantBuffers.Count);
            foreach (var buffer in ConstantBuffers)
                buffer.WriteXml(xml, hashName);
            xml.WriteEndElement();
            xml.WriteStartElement("Parameters");
            Count(xml, Parameters.Count);
            foreach (var parameter in Parameters)
                parameter.WriteXml(xml, hashName);
            xml.WriteEndElement();
            xml.WriteStartElement("Programs");
            for (int stage = 0; stage < Programs.Count; stage++)
            {
                xml.WriteStartElement("Stage");
                xml.WriteAttributeString("name", StageNames[stage]);
                Count(xml, Programs[stage].Count);
                xml.WriteAttributeString("codeBytes", Programs[stage].Sum(program => (long)program.CodeSize).ToString(CultureInfo.InvariantCulture));
                foreach (var program in Programs[stage])
                {
                    xml.WriteStartElement("Program");
                    xml.WriteAttributeString("name", program.Name);
                    xml.WriteAttributeString("version", program.Version.ToString(CultureInfo.InvariantCulture));
                    xml.WriteAttributeString("codeSize", program.CodeSize.ToString(CultureInfo.InvariantCulture));
                    xml.WriteAttributeString("hash", $"0x{program.Hash:X16}");
                    xml.WriteAttributeString("offset", $"0x{program.CodeOffset:X}");
                    xml.WriteEndElement();
                }
                xml.WriteEndElement();
            }
            xml.WriteEndElement();
            xml.WriteStartElement("Effects");
            Count(xml, Effects.Count);
            foreach (var effect in Effects)
                effect.WriteXml(xml, Programs, hashName);
            xml.WriteEndElement();
            xml.WriteEndElement();
        }
        return output.ToArray();
    }

    internal static void Count(XmlWriter xml, int count) => xml.WriteAttributeString("count", count.ToString(CultureInfo.InvariantCulture));

    internal static string HashText(uint hash, Func<uint, string?>? hashName) => hashName?.Invoke(hash) ?? $"0x{hash:X8}";

    /// <summary>Little-endian reads from a stream, skipping by seeking when it can.</summary>
    sealed class Reader(Stream input)
    {
        readonly byte[] buffer = new byte[8];
        long position;

        public long Position => position;

        public long Remaining() => input.CanSeek ? input.Length - input.Position : 0;

        void Fill(Span<byte> target)
        {
            input.ReadExactly(target);
            position += target.Length;
        }

        public byte U8()
        {
            Fill(buffer.AsSpan(0, 1));
            return buffer[0];
        }

        public uint U32()
        {
            Fill(buffer.AsSpan(0, 4));
            return BinaryPrimitives.ReadUInt32LittleEndian(buffer);
        }

        public ulong U64()
        {
            Fill(buffer.AsSpan(0, 8));
            return BinaryPrimitives.ReadUInt64LittleEndian(buffer);
        }

        /// <summary>A count or size, checked against the data left (and <paramref name="limit"/>).</summary>
        public uint Count(long limit = 1L << 31)
        {
            uint value = U32();
            if (value > limit || (input.CanSeek && value > input.Length - input.Position))
                throw new InvalidDataException($"A count in the shader group database is not valid ({value}).");
            return value;
        }

        public byte[] Bytes(long count)
        {
            if (count < 0 || count > int.MaxValue || (input.CanSeek && count > input.Length - input.Position))
                throw new InvalidDataException("The shader group database ends early.");
            var data = new byte[count];
            Fill(data);
            return data;
        }

        public string ShortString()
        {
            var bytes = Bytes(U8());
            return CString(bytes, 0);
        }

        public void Skip(long count)
        {
            if (count < 0 || (input.CanSeek && count > input.Length - input.Position))
                throw new InvalidDataException("The shader group database ends early.");
            if (input.CanSeek)
            {
                input.Seek(count, SeekOrigin.Current);
                position += count;
                return;
            }
            var scratch = new byte[Math.Min(count, 1 << 16)];
            while (count > 0)
            {
                int chunk = (int)Math.Min(count, scratch.Length);
                Fill(scratch.AsSpan(0, chunk));
                count -= chunk;
            }
        }
    }
}

/// <summary>A compiled shader program: its name, compiler version byte, code size and offset in the file, and hash.</summary>
public sealed record Gta6ShaderProgram(string Name, byte Version, uint CodeSize, long CodeOffset, ulong Hash, uint BindingSize);

/// <summary>A technique: a name and a run of the effect's passes.</summary>
public sealed record Gta6ShaderTechnique(string Name, int FirstPass, int PassCount);

/// <summary>An effect's constant buffer: one of the shared ones (by hash) or its own layout.</summary>
public sealed record Gta6ShaderEffectBuffer(uint SharedHash, Gta6ShaderConstantBuffer? Layout);

/// <summary>
/// A constant buffer layout: <c>{u64 hash; u16 variable count; u8; u8; u16 size; u16; u32 joaat(name); u32 0}</c> and
/// 8-byte variables <c>{u32 joaat(name); u8 type; u8; u16 offset}</c>. Names are hashes only.
/// </summary>
public sealed record Gta6ShaderConstantBuffer(ulong Hash, uint NameHash, int Size, IReadOnlyList<(uint Hash, byte Type, byte Width, ushort Offset)> Variables)
{
    internal static Gta6ShaderConstantBuffer Parse(byte[] data)
    {
        if (data.Length < 0x18)
            throw new InvalidDataException("A shader constant buffer layout is too short.");
        int count = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(8));
        var variables = new List<(uint, byte, byte, ushort)>();
        for (int i = 0; i < count && 0x18 + i * 8 + 8 <= data.Length; i++)
        {
            var record = data.AsSpan(0x18 + i * 8);
            variables.Add((BinaryPrimitives.ReadUInt32LittleEndian(record), record[4], record[5], BinaryPrimitives.ReadUInt16LittleEndian(record[6..])));
        }
        return new Gta6ShaderConstantBuffer(BinaryPrimitives.ReadUInt64LittleEndian(data), BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(16)),
            BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(12)), variables);
    }

    internal void WriteXml(XmlWriter xml, Func<uint, string?>? hashName)
    {
        xml.WriteStartElement("ConstantBuffer");
        xml.WriteAttributeString("name", Gta6ShaderGroupDatabase.HashText(NameHash, hashName));
        xml.WriteAttributeString("size", Size.ToString(CultureInfo.InvariantCulture));
        xml.WriteAttributeString("hash", $"0x{Hash:X16}");
        foreach (var (hash, type, width, offset) in Variables)
        {
            xml.WriteStartElement("Variable");
            xml.WriteAttributeString("name", Gta6ShaderGroupDatabase.HashText(hash, hashName));
            xml.WriteAttributeString("type", $"0x{type:X2}");
            xml.WriteAttributeString("width", width.ToString(CultureInfo.InvariantCulture));
            xml.WriteAttributeString("offset", offset.ToString(CultureInfo.InvariantCulture));
            xml.WriteEndElement();
        }
        xml.WriteEndElement();
    }
}

/// <summary>
/// A parameter (resource binding) record, 24 bytes: <c>{u8 type; u8; u16 slot; u16; u16; u32 name offset from the
/// record (0 = unnamed); u32; u32 joaat(lower-case name); u32 hash}</c>. The shared table's records are unnamed.
/// </summary>
public sealed record Gta6ShaderParameter(byte Type, byte Width, ushort Slot, ushort Word4, ushort Word6, uint Extra, uint Hash, uint Hash2, string? Name)
{
    /// <summary>A parameter table: <c>{u16 count; u16; u16; u16 size}</c>, the records, then further tables and the names.</summary>
    internal static IReadOnlyList<Gta6ShaderParameter> ParseTable(byte[] data)
    {
        if (data.Length < 8)
            return [];
        int count = BinaryPrimitives.ReadUInt16LittleEndian(data);
        var parameters = new List<Gta6ShaderParameter>();
        for (int i = 0; i < count && 8 + i * 24 + 24 <= data.Length; i++)
        {
            int at = 8 + i * 24;
            var record = data.AsSpan(at, 24);
            uint nameOffset = BinaryPrimitives.ReadUInt32LittleEndian(record[8..]);
            parameters.Add(new Gta6ShaderParameter(record[0], record[1], BinaryPrimitives.ReadUInt16LittleEndian(record[2..]),
                BinaryPrimitives.ReadUInt16LittleEndian(record[4..]), BinaryPrimitives.ReadUInt16LittleEndian(record[6..]),
                BinaryPrimitives.ReadUInt32LittleEndian(record[12..]), BinaryPrimitives.ReadUInt32LittleEndian(record[16..]),
                BinaryPrimitives.ReadUInt32LittleEndian(record[20..]),
                nameOffset == 0 ? null : Gta6ShaderGroupDatabase.CString(data, at + (int)nameOffset)));
        }
        return parameters;
    }

    internal void WriteXml(XmlWriter xml, Func<uint, string?>? hashName)
    {
        xml.WriteStartElement("Parameter");
        xml.WriteAttributeString("name", Name ?? Gta6ShaderGroupDatabase.HashText(Hash, hashName));
        xml.WriteAttributeString("type", $"0x{Type:X2}");
        xml.WriteAttributeString("width", Width.ToString(CultureInfo.InvariantCulture));
        xml.WriteAttributeString("slot", Slot.ToString(CultureInfo.InvariantCulture));
        if (Word4 != 0 || Word6 != 0 || Extra != 0)
            xml.WriteAttributeString("data", $"0x{Word4:X4} 0x{Word6:X4} 0x{Extra:X}");
        if (Name != null)
            xml.WriteAttributeString("hash", $"0x{Hash:X8}");
        if (Hash2 != Hash)
            xml.WriteAttributeString("hash2", $"0x{Hash2:X8}");
        xml.WriteEndElement();
    }
}

/// <summary>
/// An effect: the programs it uses per stage (indices into the database's tables), its techniques and 24-byte passes
/// (bytes 0-5: the pass's program per stage, 1-based into the effect's lists, 0 for none; the rest render state and
/// constant buffer indices), counts of its render state blocks, its parameters and constant buffers.
/// </summary>
public sealed record Gta6ShaderEffect(string Name, uint DataSize, uint[][] Programs, IReadOnlyList<Gta6ShaderTechnique> Techniques,
    byte[][] Passes, uint[] PassLists, IReadOnlyList<Gta6ShaderParameter> Parameters, IReadOnlyList<Gta6ShaderEffectBuffer> ConstantBuffers,
    int RasterizerStates, int DepthStencilStates, int BlendStates, int SamplerStates, int DefaultsSize, int BindingSize)
{
    internal void WriteXml(XmlWriter xml, IReadOnlyList<IReadOnlyList<Gta6ShaderProgram>> tables, Func<uint, string?>? hashName)
    {
        xml.WriteStartElement("Effect");
        xml.WriteAttributeString("name", Name);
        xml.WriteStartElement("States");
        xml.WriteAttributeString("rasterizer", RasterizerStates.ToString(CultureInfo.InvariantCulture));
        xml.WriteAttributeString("depthStencil", DepthStencilStates.ToString(CultureInfo.InvariantCulture));
        xml.WriteAttributeString("blend", BlendStates.ToString(CultureInfo.InvariantCulture));
        xml.WriteAttributeString("sampler", SamplerStates.ToString(CultureInfo.InvariantCulture));
        xml.WriteEndElement();
        xml.WriteStartElement("Techniques");
        Gta6ShaderGroupDatabase.Count(xml, Techniques.Count);
        foreach (var technique in Techniques)
        {
            xml.WriteStartElement("Technique");
            xml.WriteAttributeString("name", technique.Name);
            for (int pass = technique.FirstPass; pass < technique.FirstPass + technique.PassCount && pass < Passes.Length; pass++)
            {
                xml.WriteStartElement("Pass");
                var record = Passes[pass];
                for (int stage = 0; stage < 6; stage++)
                    if (record[stage] != 0)
                        xml.WriteAttributeString(Gta6ShaderGroupDatabase.StageNames[stage], ProgramName(stage, record[stage] - 1));
                xml.WriteAttributeString("state", Convert.ToHexString(record, 6, 18));
                xml.WriteEndElement();
            }
            xml.WriteEndElement();
        }
        xml.WriteEndElement();
        xml.WriteStartElement("Parameters");
        Gta6ShaderGroupDatabase.Count(xml, Parameters.Count);
        foreach (var parameter in Parameters)
            parameter.WriteXml(xml, hashName);
        xml.WriteEndElement();
        xml.WriteStartElement("ConstantBuffers");
        Gta6ShaderGroupDatabase.Count(xml, ConstantBuffers.Count);
        foreach (var buffer in ConstantBuffers)
        {
            if (buffer.Layout is { } layout)
                layout.WriteXml(xml, hashName);
            else
            {
                xml.WriteStartElement("SharedConstantBuffer");
                xml.WriteAttributeString("name", Gta6ShaderGroupDatabase.HashText(buffer.SharedHash, hashName));
                xml.WriteEndElement();
            }
        }
        xml.WriteEndElement();
        xml.WriteEndElement();

        string ProgramName(int stage, int index) =>
            index < Programs[stage].Length && Programs[stage][index] < tables[stage].Count ? tables[stage][(int)Programs[stage][index]].Name : $"#{index}";
    }
}
