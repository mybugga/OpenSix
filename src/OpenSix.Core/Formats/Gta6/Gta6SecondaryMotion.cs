namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// A GTA VI secondary motion setup (<c>.zsm</c>, RPF9 resource type 88, <c>packs/base/secondary_motion/
/// &lt;characters|environments|vehicles&gt;_secondary_motion.rpf</c>): the physics that moves hair, cloth, chains and other
/// loose parts on top of animation. Byte 0x1A of the root says what it simulates:
/// <list type="bullet">
/// <item>1, bone springs: a few simulated bones with springs and limits (vehicle suspension parts, small character props);</item>
/// <item>2, cloth: particles with distance constraints, quads, skin bindings to bones and named weight channels, in up to
/// three levels of detail (environment flags and sheets, character garments);</item>
/// <item>3, hair: strand hair whose simulation data is a GPU buffer in the graphics section;</item>
/// <item>4, a single body (two character files): one 64-byte record, constraints and bounds;</item>
/// <item>5, colliders: shapes attached to bones that the other kinds collide with.</item>
/// </list>
/// The names of the kinds and of most fields are inferred from the data (the game's strings are stripped). Fields that are
/// not understood are written as they are stored: numbers in hexadecimal, records as rows of words, and every other non-zero
/// word of the root object under <c>OtherFields</c>, so nothing is left out.
/// </summary>
public sealed class Gta6SecondaryMotion
{
    public const uint ResourceKind = 88;

    public const int BoneSpringsType = 1, ClothType = 2, HairType = 3, BodyType = 4, CollidersType = 5;

    readonly Gta6Resource resource;

    /// <summary>The kind of setup (byte 0x1A): <see cref="BoneSpringsType"/>, <see cref="ClothType"/>,
    /// <see cref="HairType"/> or <see cref="CollidersType"/>.</summary>
    public int Type { get; }

    /// <summary>The hash at 0x1C (0x7D8F3DB3 in most environment setups, 0 in many character ones).</summary>
    public uint Hash { get; }

    Gta6SecondaryMotion(Gta6Resource resource)
    {
        this.resource = resource;
        Type = resource.U8(0x1A);
        Hash = resource.U32(0x1C);
    }

    public static Gta6SecondaryMotion Load(byte[] data, ulong resourceFlags)
    {
        var resource = new Gta6Resource(data, resourceFlags);
        if (resource.SystemSize < 0x50 || resource.U64(0) != 0)
            throw new InvalidDataException("This is not a GTA VI secondary motion setup.");
        return new Gta6SecondaryMotion(resource);
    }

    public static string TypeName(int type) => type switch
    {
        BoneSpringsType => "BoneSprings",
        ClothType => "Cloth",
        HairType => "Hair",
        BodyType => "Body",
        CollidersType => "Colliders",
        _ => $"Type{type}",
    };

    internal void Write(Gta6ResourceXml xml) => new Writer(resource, xml, Type).Write();

    // The root's size by type: what lies before the first object it points to in every file of the game.
    static int RootSize(int type) => type switch
    {
        BoneSpringsType => 0x240,
        ClothType => 0x7A0,
        HairType => 0x140,
        BodyType => 0xC0,
        CollidersType => 0x50,
        _ => 0,
    };

    sealed class Writer
    {
        readonly Gta6Resource resource;
        readonly Gta6ResourceXml xml;
        readonly int type;
        readonly long[] targets;
        readonly bool[] used;

        public Writer(Gta6Resource resource, Gta6ResourceXml xml, int type)
        {
            this.resource = resource;
            this.xml = xml;
            this.type = type;
            targets = FindTargets(resource);
            int size = RootSize(type);
            if (size == 0 || size > resource.SystemSize)
                size = (int)Math.Min(resource.SystemSize, targets.FirstOrDefault(target => target > 0x20, resource.SystemSize));
            used = new bool[size];
        }

        // Every 8-aligned word of the system section that is a valid pointer; a block of unknown layout runs to the next
        // pointed-to address. Only used for the length of data written as raw words.
        static long[] FindTargets(Gta6Resource resource)
        {
            var found = new SortedSet<long> { resource.SystemSize, resource.Data.Length };
            for (long at = 8; at + 8 <= resource.SystemSize; at += 8)
            {
                ulong value = resource.U64(at);
                if (value >> 32 != 0 || (value >> 28) is not (5 or 6))
                    continue;
                long offset = (value >> 28) == 5 ? (long)(value & 0x0FFFFFFF) : resource.SystemSize + (long)(value & 0x0FFFFFFF);
                if (offset < resource.Data.Length && (value >> 28 == 6 || offset < resource.SystemSize))
                    found.Add(offset);
            }
            return [.. found];
        }

        long Extent(long offset)
        {
            int index = System.Array.BinarySearch(targets, offset + 1);
            if (index < 0)
                index = ~index;
            return (index < targets.Length ? targets[index] : resource.Data.Length) - offset;
        }

        void Use(long offset, int length)
        {
            for (long i = offset; i < offset + length; i++)
                if (i >= 0 && i < used.Length)
                    used[i] = true;
        }

        public void Write()
        {
            xml.Open("SecondaryMotion");
            WriteHeader();
            switch (type)
            {
                case BoneSpringsType:
                    WriteBoneSprings();
                    break;
                case ClothType:
                    WriteCloth();
                    break;
                case HairType:
                    WriteHair();
                    break;
                case BodyType:
                    WriteBody();
                    break;
                case CollidersType:
                    WriteColliders();
                    break;
            }
            xml.Part("OtherFields", () => OtherFields("OtherFields", 0, used.Length, 0));
            xml.Close();
        }

        // Root: +00 u64 0 (vtable), +08 page map, +10 Tag* (16 bytes each: u32 hash, 12 bytes of 0), +18 u8 tag count,
        // +19 u8, +1A u8 type, +1B u8, +1C u32 hash, +20 u32, +24 u32. Clothes and bone springs keep their particles at +28
        // and constraints at +38; the other kinds use the space for their own fields.
        void WriteHeader()
        {
            Use(0, 0x28);
            xml.Text("Type", TypeName(type), Gta6ResourceXml.Attr("value", type));
            xml.Value("Unknown19", resource.U8(0x19));
            xml.Value("Unknown1B", resource.U8(0x1B));
            xml.HexValue("Hash", resource.U32(0x1C));
            xml.HexValue("Unknown20", resource.U32(0x20));
            xml.HexValue("Unknown24", resource.U32(0x24));
            int count = resource.U8(0x18);
            long tags = resource.PointerAt(0x10);
            if (count == 0 && tags < 0)
                return;
            xml.Part("Tags", () =>
            {
                if (tags < 0)
                    throw new InvalidDataException($"{count} tags have no data.");
                xml.Open("Tags");
                for (int i = 0; i < count; i++)
                {
                    var tag = resource.Slice(tags + i * 16L, 16);
                    xml.Text("Item", xml.HashText(Gta6Resource.U32(tag)),
                        tag[4..].IndexOfAnyExcept((byte)0) < 0 ? "" : Gta6ResourceXml.Attr("data", Convert.ToHexString(tag[4..])));
                }
                xml.Close();
            });
        }

        // ------------------------------------------------------------------ arrays

        // {u32 count; u32 capacity; T* items}.
        (int Count, long Items) CountFirst(long at)
        {
            Use(at, 16);
            uint count = resource.U32(at);
            if (count > resource.U32(at + 4))
                throw new InvalidDataException($"The array at 0x{at:X} holds more items than its capacity.");
            long items = resource.PointerAt(at + 8);
            if (count != 0 && items < 0)
                throw new InvalidDataException($"The array at 0x{at:X} has {count} items but no data.");
            return ((int)count, items);
        }

        // atArray: {T* items; u16 count; u16 capacity}.
        (int Count, long Items) PointerFirst(long at)
        {
            Use(at, 16);
            int count = resource.U16(at + 8);
            if (count > resource.U16(at + 10))
                throw new InvalidDataException($"The array at 0x{at:X} holds more items than its capacity.");
            long items = resource.PointerAt(at);
            if (count != 0 && items < 0)
                throw new InvalidDataException($"The array at 0x{at:X} has {count} items but no data.");
            return (count, items);
        }

        delegate void Items(string name, int count, long items);

        void Array(string name, long at, bool countFirst, Items write)
        {
            xml.Part(name, () =>
            {
                var (count, items) = countFirst ? CountFirst(at) : PointerFirst(at);
                if (count == 0 && items < 0)
                    return;
                write(name, count, items);
            });
        }

        static string Count(int count) => Gta6ResourceXml.Attr("count", count);

        void Vectors(string name, int count, long items) => Floats(name, count, items, 4, 16, 4);

        void Vectors3(string name, int count, long items) => Floats(name, count, items, 3, 12, 3);

        void Floats(string name, int count, long items) => Floats(name, count, items, 1, 4, 8);

        void Floats(string name, int count, long items, int perItem, int stride, int perLine)
        {
            var data = resource.Slice(items, (long)count * stride);
            var values = new float[count * perItem];
            for (int i = 0; i < count; i++)
                for (int j = 0; j < perItem; j++)
                    values[i * perItem + j] = Gta6Resource.F32(data[(i * stride + j * 4)..]);
            xml.Floats(name, values, perLine);
        }

        void UInt16s(string name, int count, long items)
        {
            var data = resource.Slice(items, count * 2L);
            var values = new long[count];
            for (int i = 0; i < count; i++)
                values[i] = Gta6Resource.U16(data[(i * 2)..]);
            xml.Integers(name, values);
        }

        void UInt32s(string name, int count, long items)
        {
            var data = resource.Slice(items, count * 4L);
            var values = new uint[count];
            for (int i = 0; i < count; i++)
                values[i] = Gta6Resource.U32(data[(i * 4)..]);
            xml.HexIntegers(name, values);
        }

        /// <summary>Records of unknown layout as rows of 16-bit words, one row per record.</summary>
        void Words16(string name, int count, long items, int stride)
        {
            var data = resource.Slice(items, (long)count * stride);
            var values = new long[count * (stride / 2)];
            for (int i = 0; i < values.Length; i++)
                values[i] = Gta6Resource.U16(data[(i * 2)..]);
            xml.Integers(name, values, stride / 2);
        }

        /// <summary>
        /// Records of unknown layout as rows of 32-bit words in hexadecimal; with no known size, the data up to the next
        /// object the file points to.
        /// </summary>
        void Raw(string name, int count, long items, int stride)
        {
            if (stride <= 0)
            {
                xml.Raw(name, resource.Slice(items, Extent(items)), items);
                return;
            }
            var data = resource.Slice(items, (long)count * stride);
            xml.Open(name, Count(count));
            for (int i = 0; i < count; i++)
                xml.Text("Item", Words(data.Slice(i * stride, stride)));
            xml.Close();
        }

        static string Words(ReadOnlySpan<byte> data)
        {
            var words = new string[data.Length / 4];
            for (int i = 0; i < words.Length; i++)
                words[i] = Gta6ResourceXml.Hex(Gta6Resource.U32(data[(i * 4)..]));
            return string.Join(" ", words);
        }

        Items RawItems(int stride) => (name, count, items) => Raw(name, count, items, stride);

        // Constraint (16): {u16 particle a; u16 particle b; f32 rest length; f32 value; u32 flags}, in batches of 8 padded with
        // {0, 0, 1.0, 0, 0}.
        void Constraints(string name, int count, long items)
        {
            xml.Open(name, Count(count));
            for (int i = 0; i < count; i++)
            {
                var item = resource.Slice(items + i * 16L, 16);
                xml.Empty("Item", Gta6ResourceXml.Attr("a", Gta6Resource.U16(item)) + Gta6ResourceXml.Attr("b", Gta6Resource.U16(item[2..])) +
                    Gta6ResourceXml.Attr("length", Gta6Resource.F32(item[4..])) + Gta6ResourceXml.Attr("value", Gta6Resource.F32(item[8..])) +
                    Gta6ResourceXml.Attr("flags", Gta6ResourceXml.Hex(Gta6Resource.U32(item[12..]))));
            }
            xml.Close();
        }

        // Skin binding (40): {u32 bone ids[4]; f32 values[4]; u8 weights[4] (summing to 255); u8 indices[4]}.
        void Bindings(string name, int count, long items)
        {
            xml.Open(name, Count(count));
            for (int i = 0; i < count; i++)
            {
                var item = resource.Slice(items + i * 40L, 40);
                var bones = new string[4];
                var values = new string[4];
                for (int j = 0; j < 4; j++)
                {
                    uint bone = Gta6Resource.U32(item[(j * 4)..]);
                    bones[j] = bone == 0 ? "0" : xml.BoneText(bone);
                    values[j] = Gta6ResourceXml.Float(Gta6Resource.F32(item[(16 + j * 4)..]));
                }
                xml.Empty("Item", Gta6ResourceXml.Attr("bones", string.Join(" ", bones)) +
                    Gta6ResourceXml.Attr("weights", string.Join(" ", item[32..36].ToArray())) +
                    Gta6ResourceXml.Attr("indices", string.Join(" ", item[36..40].ToArray())) +
                    Gta6ResourceXml.Attr("values", string.Join(" ", values)));
            }
            xml.Close();
        }

        // Weight channel (24): {u32 name hash; u32; u32 count; u32 capacity; u8* weights}, one weight per particle.
        void Channels(string name, int count, long items)
        {
            xml.Open(name, Count(count));
            for (int i = 0; i < count; i++)
            {
                long item = items + i * 24L;
                var (weights, data) = CountFirst(item + 8);
                xml.Open("Item", resource.U32(item + 4) == 0 ? "" : Gta6ResourceXml.Attr("value", Gta6ResourceXml.Hex(resource.U32(item + 4))));
                xml.Hash("Name", resource.U32(item));
                var bytes = weights == 0 ? [] : resource.Slice(data, weights);
                xml.Integers("Weights", bytes.ToArray().Select(value => (long)value).ToArray(), 32);
                xml.Close();
            }
            xml.Close();
        }

        // Swiss table {u32 groups; u32 count; Group*}, 8-byte slots {u32 bone id; u32 index}.
        void BoneIndexMap(string name, long at)
        {
            xml.Part(name, () =>
            {
                Use(at, 16);
                if (resource.U32(at) == 0 && resource.U32(at + 4) == 0)
                    return;
                var slots = resource.SwissSlots(at, 8);
                xml.Open(name, Count(slots.Count));
                foreach (long slot in slots)
                    xml.Empty("Item", Gta6ResourceXml.Attr("bone", resource.U32(slot) == 0 ? "0" : xml.BoneText(resource.U32(slot))) +
                        Gta6ResourceXml.Attr("index", resource.U32(slot + 4)));
                xml.Close();
            });
        }

        // Swiss table {u32 groups; u32 count; Group*}, 24-byte slots {u32 hash; u32; u32 count; u32 capacity; u16* indices}.
        void IndexListMap(string name, long at, string keyName, bool bones)
        {
            xml.Part(name, () =>
            {
                Use(at, 16);
                if (resource.U32(at) == 0 && resource.U32(at + 4) == 0)
                    return;
                var slots = resource.SwissSlots(at, 0x18);
                xml.Open(name, Count(slots.Count));
                foreach (long slot in slots)
                {
                    uint key = resource.U32(slot);
                    var (count, items) = CountFirst(slot + 8);
                    var values = new long[count];
                    for (int i = 0; i < count; i++)
                        values[i] = resource.U16(items + i * 2L);
                    string extra = resource.U32(slot + 4) == 0 ? "" : Gta6ResourceXml.Attr("value", Gta6ResourceXml.Hex(resource.U32(slot + 4)));
                    xml.Open("Item", Gta6ResourceXml.Attr(keyName, bones ? xml.BoneText(key) : xml.HashText(key)) + extra);
                    xml.Integers("Indices", values);
                    xml.Close();
                }
                xml.Close();
            });
        }

        // ------------------------------------------------------------------ colliders (type 5)

        // Root (0x50): +28 {u32 count; u32 capacity; Shape*} (0x90 each), +38 swiss table of 24-byte slots {u32 group hash;
        // u32 0; u32 count; u32 capacity; u16* shape indices}, +48 u64 0.
        void WriteColliders()
        {
            Array("Shapes", 0x28, countFirst: true, Shapes);
            IndexListMap("Groups", 0x38, "name", bones: false);
        }

        // Shape (0x90): +00 position (w repeats x), +10 rotation quaternion, +20 u32, +24 u32 (1), +28 four {u32 bone id; f32
        // weight}, +48 u32 bone count, +50 vector3 size, +5C u32, +60 bounds min, +70 bounds max (w repeat ∓x), +80 u32 shape
        // (1: box, the size its half extents; 2: sphere, radius in x; 3, 4, 7: capsule-like, radius in x and a length).
        void Shapes(string name, int count, long items)
        {
            xml.Open(name, Count(count));
            for (int i = 0; i < count; i++)
            {
                long shape = items + i * 0x90L;
                resource.Slice(shape, 0x90);
                float F(int at) => resource.F32(shape + at);
                uint U(int at) => resource.U32(shape + at);
                xml.Open("Item");
                xml.Value("Shape", U(0x80));
                xml.Vector("Position", F(0x00), F(0x04), F(0x08));
                xml.Vector("Rotation", F(0x10), F(0x14), F(0x18), F(0x1C));
                xml.Vector("Size", F(0x50), F(0x54), F(0x58));
                xml.Vector("BoundsMin", F(0x60), F(0x64), F(0x68));
                xml.Vector("BoundsMax", F(0x70), F(0x74), F(0x78));
                xml.HexValue("Flags", U(0x5C));
                if (U(0x20) != 0)
                    xml.Bone("Unknown20", U(0x20));
                xml.Value("Unknown24", U(0x24));
                uint bones = U(0x48);
                if (bones > 4)
                    throw new InvalidDataException($"A collider shape names {bones} bones.");
                if (bones == 0)
                    xml.Empty("Bones");
                else
                {
                    xml.Open("Bones");
                    for (int j = 0; j < bones; j++)
                        xml.Empty("Item", Gta6ResourceXml.Attr("bone", xml.BoneText(U(0x28 + j * 8))) + Gta6ResourceXml.Attr("weight", F(0x2C + j * 8)));
                    xml.Close();
                }
                // Words the layout above leaves out are 0 (or copies) in every file; anything else is shown.
                foreach (int at in (int[])[0x4C, 0x84, 0x88, 0x8C])
                    if (U(at) != 0)
                        xml.HexValue($"Unknown{at:X2}", U(at));
                for (int j = (int)bones; j < 4; j++)
                    if (U(0x28 + j * 8) != 0 || U(0x2C + j * 8) != 0)
                        xml.Empty($"UnusedBone{j}", Gta6ResourceXml.Attr("bone", xml.BoneText(U(0x28 + j * 8))) + Gta6ResourceXml.Attr("weight", F(0x2C + j * 8)));
                xml.Close();
            }
            xml.Close();
        }

        // ------------------------------------------------------------------ hair (type 3)

        // Root (0x140): +20 u32, +24 u32, +30/+40 bounds min/max, +50/+60 a second box (+FLT_MAX/-FLT_MAX when empty),
        // +70 Buffer*, +98 {u32 count; u32 capacity; u32* bone ids}, +A8 {u32 count; u32 capacity; Group*} (12 bytes each),
        // +B8..+140 parameters (four bone ids, then packed values).
        void WriteHair()
        {
            Use(0x30, 0x40);
            xml.Vector("BoundsMin", resource.F32(0x30), resource.F32(0x34), resource.F32(0x38), resource.F32(0x3C));
            xml.Vector("BoundsMax", resource.F32(0x40), resource.F32(0x44), resource.F32(0x48), resource.F32(0x4C));
            xml.Vector("Bounds2Min", resource.F32(0x50), resource.F32(0x54), resource.F32(0x58), resource.F32(0x5C));
            xml.Vector("Bounds2Max", resource.F32(0x60), resource.F32(0x64), resource.F32(0x68), resource.F32(0x6C));
            Array("Bones", 0x98, countFirst: true, (name, count, items) =>
            {
                xml.Open(name, Count(count));
                for (int i = 0; i < count; i++)
                    xml.Bone("Item", resource.U32(items + i * 4L));
                xml.Close();
            });
            Array("Groups", 0xA8, countFirst: true, RawItems(12));
            Use(0xB8, 0x88);
            xml.Part("Parameters", () =>
            {
                xml.Open("Parameters");
                for (int i = 0; i < 4; i++)
                    xml.Bone("Bone", resource.U32(0xB8 + i * 4));
                var words = new uint[(0x140 - 0xC8) / 4];
                for (int i = 0; i < words.Length; i++)
                    words[i] = resource.U32(0xC8 + i * 4);
                xml.HexIntegers("Values", words);
                xml.Close();
            });
            xml.Part("Buffer", WriteHairBuffer);
        }

        // Buffer (0x40): +08 u32 word count - 1, +0C u16 word size (4), +0E u16, +10 u32, +18 data* (graphics section), +28
        // View* (0x20). The data starts with a table of section offsets; the sections (strand vertices and constraints for the
        // GPU) are not decoded.
        void WriteHairBuffer()
        {
            Use(0x70, 8);
            long buffer = resource.PointerAt(0x70);
            if (buffer < 0)
                return;
            var header = resource.Slice(buffer, 0x40);
            long data = resource.Pointer(header[0x18..], optional: true);
            long view = resource.Pointer(header[0x28..], optional: true);
            uint words = Gta6Resource.U32(header[8..]);
            xml.Open("Buffer");
            xml.Value("WordCount", words);
            xml.Value("WordSize", Gta6Resource.U16(header[0x0C..]));
            xml.HexValue("Unknown0E", Gta6Resource.U16(header[0x0E..]));
            xml.HexValue("Unknown10", Gta6Resource.U32(header[0x10..]));
            foreach (int at in (int[])[0x00, 0x04, 0x14, 0x1C, 0x20, 0x24, 0x2C, 0x30, 0x34, 0x38, 0x3C])
                if (Gta6Resource.U32(header[at..]) != 0)
                    xml.HexValue($"Unknown{at:X2}", Gta6Resource.U32(header[at..]));
            if (view >= 0)
            {
                var values = new uint[8];
                for (int i = 0; i < 8; i++)
                    values[i] = resource.U32(view + i * 4L);
                xml.HexIntegers("View", values);
            }
            if (data >= 0)
            {
                long size = Math.Min((long)words * Math.Max(1, (int)Gta6Resource.U16(header[0x0C..])) + 4, resource.Data.Length - data);
                xml.Value("DataSize", size);
                int head = (int)Math.Min(64, size / 4);
                var values = new uint[head];
                for (int i = 0; i < head; i++)
                    values[i] = resource.U32(data + i * 4L);
                xml.HexIntegers("DataStart", values);
            }
            xml.Close();
        }

        // ------------------------------------------------------------------ cloth (type 2)

        // Root (0x7A0): three simulations (levels of detail) at 0x000, 0x2A0 and 0x560, the first sharing its first 0x28
        // bytes with the header; +750..+7A0 tuning values (in OtherFields). Each simulation: +28 atArray<Vector4> particle
        // positions (w: a per-particle value), +38 atArray<Constraint>, +E8 u32, +EC/+F0/+F4 f32 (1e-6, 1e6, 1), +110 two
        // u32 hashes, +140 f32. The first two (one class) continue with +158 {u32 count; u32 capacity; ParticleInfo*} (22
        // bytes: 11 u16 — a packed normal, neighbour counts and indices), +168..+198 four u16 arrays, three skin binding sets
        // at +1A8, +1E0, +218, +250 weight channels, +260 u16 quad indices, +280 f32 lanes (rows of particle values padded
        // to 8), +290 swiss map hash -> particle list and +2A0 a u16 array. The third (a smaller class): +B8 atArray of 16
        // bytes, +158 records of 6 bytes (3 u16), +168/+178 u16 arrays, one binding set at +188, +1C0 records of 16 bytes,
        // +1D0 channels and +1E0 lanes. A binding set: {Binding (40)}, a u16 binding index per particle, a swiss map bone id
        // -> binding index and a u32.
        void WriteCloth()
        {
            foreach (var (name, b, end, full) in new[] { ("High", 0x000L, 0x2A0, true), ("Medium", 0x2A0L, 0x560, true), ("Low", 0x560L, 0x750, false) })
            {
                // The third simulation is often unused: no particles and no other data.
                if (!full && resource.U64(b + 0x28) == 0 && resource.U32(b + 0x158) == 0 && resource.U32(b + 0x1E0) == 0 &&
                    resource.U32(b + 0x08) == 0 && resource.U32(b + 0x18) == 0)
                {
                    xml.Empty(name);
                    continue;
                }
                xml.Open(name);
                int particles = resource.U16(b + 0x30), lanes = (particles + 7) & ~7;
                if (!full)
                {
                    // Two arrays of 32-byte records, found only where the third simulation has no particles.
                    Array("Unknown08", b + 0x08, countFirst: true, RawItems(32));
                    Array("Unknown18", b + 0x18, countFirst: true, RawItems(32));
                }
                Array("Positions", b + 0x28, countFirst: false, Vectors);
                Array("Constraints", b + 0x38, countFirst: false, Constraints);
                if (resource.U64(b + 0xB8) != 0 || resource.U32(b + 0xC0) != 0)
                    Array("UnknownB8", b + 0xB8, countFirst: false, RawItems(16));
                if (full)
                {
                    Array("ParticleInfo", b + 0x158, countFirst: true, (n, c, i) => Words16(n, c, i, 22));
                    for (int i = 0; i < 4; i++)
                        Array($"Links{i}", b + 0x168 + i * 0x10, countFirst: true, UInt16s);
                    for (int set = 0; set < 3; set++)
                        BindingSet(set, b + 0x1A8 + set * 0x38);
                    Array("Channels", b + 0x250, countFirst: true, Channels);
                    Array("Quads", b + 0x260, countFirst: true, UInt16s);
                    if (resource.U32(b + 0x270) != 0 || resource.U64(b + 0x278) != 0)
                        Array("Unknown270", b + 0x270, countFirst: true, RawItems(0));
                    Array("Lanes", b + 0x280, countFirst: true, (n, c, i) => Lanes(n, c, i, lanes));
                    IndexListMap("ParticleSets", b + 0x290, "name", bones: false);
                    Array("Unknown2A0", b + 0x2A0, countFirst: true, UInt16s);
                }
                else
                {
                    Array("Unknown158", b + 0x158, countFirst: true, (n, c, i) => Words16(n, c, i, 6));
                    for (int i = 0; i < 2; i++)
                        Array($"Links{i}", b + 0x168 + i * 0x10, countFirst: true, UInt16s);
                    BindingSet(0, b + 0x188);
                    Array("Unknown1C0", b + 0x1C0, countFirst: true, RawItems(16));
                    Array("Channels", b + 0x1D0, countFirst: true, Channels);
                    Array("Lanes", b + 0x1E0, countFirst: true, (n, c, i) => Lanes(n, c, i, lanes));
                }
                // The simulation's other values (from its +00; the first simulation's +00..+28 is the header).
                OtherFields("Values", (int)Math.Max(b, 0x28), end, (int)b);
                xml.Close();
            }
            OtherFields("Parameters", 0x750, 0x7A0, 0x750);
        }

        // Per-particle values stored as rows (x, y, z, a rotation's x, y, z, w, ...), each padded to a multiple of 8 lanes.
        void Lanes(string name, int count, long items, int width) =>
            Floats(name, count, items, 1, 4, width > 0 && count % width == 0 ? width : 8);

        void BindingSet(int set, long at)
        {
            Array($"Bindings{set}", at, countFirst: true, Bindings);
            Array($"BindingIndices{set}", at + 0x10, countFirst: true, UInt16s);
            BoneIndexMap($"BoneBindings{set}", at + 0x20);
        }

        // ------------------------------------------------------------------ bone springs (type 1)

        // Root (0x240): +28 atArray<Vector4> particles, +38 atArray<Constraint>, +E8..+140 as a cloth simulation, then
        // +148 Vector3 array, +158 Bone (0x40: +24 bone id, +28 u32, +2C f32, +30 f32), +178 records of 0x70 (each with an
        // array at +40), +188 records with an array at +0, +198 records of 0x80 (array at +50), +1B8 and +1C8 records of
        // 0x38, +1D8 records of 0x50, +208 u32 hashes, +218 a pointer to 16 bytes.
        void WriteBoneSprings()
        {
            Array("Positions", 0x28, countFirst: false, Vectors);
            Array("Constraints", 0x38, countFirst: false, Constraints);
            Array("Vectors", 0x148, countFirst: true, Vectors3);
            Array("Bones", 0x158, countFirst: true, (name, count, items) =>
            {
                xml.Open(name, Count(count));
                for (int i = 0; i < count; i++)
                {
                    long item = items + i * 0x40L;
                    resource.Slice(item, 0x40);
                    xml.Open("Item");
                    xml.Bone("BoneId", resource.U32(item + 0x24));
                    xml.Hash("Hash", resource.U32(item + 0x20));
                    xml.Value("Index", resource.U32(item + 0x28));
                    xml.Vector("Vector00", resource.F32(item), resource.F32(item + 4), resource.F32(item + 8), resource.F32(item + 12));
                    xml.Vector("Vector10", resource.F32(item + 16), resource.F32(item + 20), resource.F32(item + 24), resource.F32(item + 28));
                    xml.Value("Value2C", resource.F32(item + 0x2C));
                    xml.Value("Value30", resource.F32(item + 0x30));
                    xml.Text("Words34", Words(resource.Slice(item + 0x34, 12)));
                    xml.Close();
                }
                xml.Close();
            });
            Array("Unknown178", 0x178, countFirst: true, Nested(0x70, 0x40));
            Array("Unknown188", 0x188, countFirst: true, Nested(0, 0));
            Array("Unknown198", 0x198, countFirst: true, Nested(0x80, 0x50));
            Array("Unknown1A8", 0x1A8, countFirst: true, RawItems(0));
            Array("Unknown1B8", 0x1B8, countFirst: true, RawItems(0x38));
            Array("Unknown1C8", 0x1C8, countFirst: true, RawItems(0x38));
            Array("Unknown1D8", 0x1D8, countFirst: true, RawItems(0x50));
            Array("Hashes", 0x208, countFirst: true, UInt32s);
            xml.Part("Unknown218", () =>
            {
                Use(0x218, 8);
                long at = resource.PointerAt(0x218);
                if (at >= 0)
                    Raw("Unknown218", 1, at, 16);
            });
        }

        // ------------------------------------------------------------------ body (type 4)

        // Root (0xC0): +20 u32 (-1), +28 atArray of 64-byte records (a rotation at +10 and three values that look like
        // inertia at +20), +38 atArray of constraints, +60 rotation quaternion, +70 and +80 {u32 count; u32 capacity; T*}
        // (one or the other used, different records), +90/+A0 bounds min/max (w = ∓x), +B0 u32 1.
        void WriteBody()
        {
            Array("Bodies", 0x28, countFirst: false, RawItems(0x40));
            Array("Constraints", 0x38, countFirst: false, Constraints);
            Array("Unknown70", 0x70, countFirst: true, RawItems(0));
            Array("Unknown80", 0x80, countFirst: true, RawItems(0));
        }

        // Records of a known size with an array {u32 count; u32 capacity; T*} at <paramref name="arrayAt"/> whose items are
        // written raw; with a size of 0 the records are written raw to the next object and their arrays are found at 0.
        Items Nested(int stride, int arrayAt) => (name, count, items) =>
        {
            xml.Open(name, Count(count));
            for (int i = 0; i < count; i++)
            {
                long item = items + (long)i * stride;
                xml.Open("Item");
                if (stride > 0)
                    xml.Text("Data", Words(resource.Slice(item, stride)));
                else
                    Raw("Data", 1, item, 0);
                uint inner = resource.U32(item + arrayAt);
                long data = resource.PointerAt(item + arrayAt + 8);
                if (inner > resource.U32(item + arrayAt + 4))
                    throw new InvalidDataException($"A record's array at 0x{item + arrayAt:X} holds more items than its capacity.");
                if (data >= 0)
                    Raw("Items", (int)inner, data, 0);
                xml.Close();
                if (stride == 0)
                    break;
            }
            xml.Close();
        };

        // ------------------------------------------------------------------ the rest of the root

        // The non-zero words of the root between start and end that no field above has read, with their offset from base;
        // a word there that points into the file is reported as an issue (a field the layout misses).
        void OtherFields(string name, int start, int end, int origin)
        {
            var lines = new List<(int Offset, uint Value)>();
            for (int at = start; at + 4 <= end; at += 4)
            {
                if (used[at] || used[at + 1] || used[at + 2] || used[at + 3])
                    continue;
                Use(at, 4);
                uint value = resource.U32(at);
                if (value != 0)
                    lines.Add((at - origin, value));
                if ((at & 7) == 0 && at + 8 <= end && value >> 28 is 5 or 6 && resource.U32(at + 4) == 0 &&
                    System.Array.BinarySearch(targets, PointerOffset(value)) >= 0)
                    xml.Issue($"A pointer at 0x{at:X} of the root is not part of the known layout.");
            }
            if (lines.Count == 0)
                return;
            xml.Open(name);
            foreach (var (offset, value) in lines)
                xml.Empty("Item", Gta6ResourceXml.Attr("offset", $"0x{offset:X3}") + Gta6ResourceXml.Attr("value", Gta6ResourceXml.Hex(value)) +
                    (LooksLikeFloat(value) ? Gta6ResourceXml.Attr("float", BitConverter.UInt32BitsToSingle(value)) : ""));
            xml.Close();
        }

        long PointerOffset(uint value) => (value >> 28) == 5 ? value & 0x0FFFFFFF : resource.SystemSize + (value & 0x0FFFFFFF);

        static bool LooksLikeFloat(uint value)
        {
            float number = BitConverter.UInt32BitsToSingle(value);
            return float.IsFinite(number) && MathF.Abs(number) is >= 1e-6f and <= 1e7f;
        }
    }
}
