using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Hashing;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.Gtav;

/// <summary>
/// One 32-byte <c>CVehicleRecordingItem</c> sample with its fields as stored: velocity in units of 120/32767 m/s,
/// orientation axes in units of 1/127, steering in units of 1/20 and pedals in hundredths.
/// </summary>
public readonly record struct VehicleRecordingItem(uint Time, short VelocityX, short VelocityY, short VelocityZ,
    sbyte RightX, sbyte RightY, sbyte RightZ, sbyte TopX, sbyte TopY, sbyte TopZ,
    sbyte SteeringAngle, sbyte GasPedalPower, sbyte BrakePedalPower, byte HandBrake, Vector3 Position);

/// <summary>
/// A GTA V vehicle recording (.yvr): an RSC7 version 1 <c>CVehicleRecording</c> holding a <c>pgArray</c> of samples.
/// Enhanced uses the same layout; only the stored vtable value differs.
/// </summary>
public sealed class VehicleRecording
{
    public const int ResourceVersion = 1;
    const int RootSize = 0x20;
    const int ItemSize = 0x20;
    const int MinimumPageSize = 0x2000;
    const ulong VirtualBase = 0x50000000;

    /// <summary>The vtable value OpenIV stores in resources it creates: the lowercase hash of the class name.</summary>
    public static ulong OpenIvVtable => GtaHash.JoaatUtf16("CVehicleRecording");

    /// <summary>The 64-bit vtable value written at the start of the resource. The game replaces it on load.</summary>
    public ulong Vtable { get; set; } = OpenIvVtable;

    public List<VehicleRecordingItem> Items { get; } = [];

    public static bool IsVehicleRecordingName(string name) => name.EndsWith(".yvr", StringComparison.OrdinalIgnoreCase);

    public static VehicleRecording Load(byte[] file)
    {
        var resource = Rsc7Resource.Load(file);
        if (resource.Version != ResourceVersion)
            throw new InvalidDataException($"Unsupported vehicle recording resource version {resource.Version}.");
        var root = resource.Resolve(VirtualBase, RootSize);
        int count = BinaryPrimitives.ReadUInt16LittleEndian(root[0x18..]);
        if (BinaryPrimitives.ReadUInt16LittleEndian(root[0x1A..]) < count)
            throw new InvalidDataException("The vehicle recording sample count exceeds its capacity.");

        var recording = new VehicleRecording { Vtable = BinaryPrimitives.ReadUInt64LittleEndian(root) };
        if (count == 0)
            return recording;
        var items = resource.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(root[0x10..]), count * ItemSize);
        for (int i = 0; i < count; i++)
        {
            var item = items.Slice(i * ItemSize, ItemSize);
            recording.Items.Add(new VehicleRecordingItem(BinaryPrimitives.ReadUInt32LittleEndian(item),
                BinaryPrimitives.ReadInt16LittleEndian(item[4..]), BinaryPrimitives.ReadInt16LittleEndian(item[6..]),
                BinaryPrimitives.ReadInt16LittleEndian(item[8..]),
                (sbyte)item[10], (sbyte)item[11], (sbyte)item[12], (sbyte)item[13], (sbyte)item[14], (sbyte)item[15],
                (sbyte)item[16], (sbyte)item[17], (sbyte)item[18], item[19],
                new Vector3(BinaryPrimitives.ReadSingleLittleEndian(item[20..]), BinaryPrimitives.ReadSingleLittleEndian(item[24..]),
                    BinaryPrimitives.ReadSingleLittleEndian(item[28..]))));
        }
        return recording;
    }

    /// <summary>
    /// Writes the stock layout: the root and its samples in one block, then the page map, in a single virtual page of
    /// at least 8 KB. When the samples fill a page below 128 KB exactly, the page map takes a second page of that size.
    /// </summary>
    public byte[] Save()
    {
        if (Items.Count > ushort.MaxValue)
            throw new InvalidDataException("A vehicle recording cannot contain more than 65,535 samples.");
        int dataSize = RootSize + Items.Count * ItemSize;
        int pageSize = Math.Max(MinimumPageSize, (int)BitOperations.RoundUpToPowerOf2((uint)dataSize));
        int pages = dataSize + 0x18 <= pageSize ? 1 : 2;
        if (pages == 2 && pageSize >= 0x20000)
            (pageSize, pages) = (pageSize * 2, 1); // The largest size class holds a single page.
        var segment = new byte[pageSize * pages];
        var span = segment.AsSpan();

        BinaryPrimitives.WriteUInt64LittleEndian(span, Vtable);
        BinaryPrimitives.WriteUInt64LittleEndian(span[0x08..], VirtualBase + (ulong)dataSize);
        if (Items.Count != 0)
            BinaryPrimitives.WriteUInt64LittleEndian(span[0x10..], VirtualBase + RootSize);
        BinaryPrimitives.WriteUInt16LittleEndian(span[0x18..], (ushort)Items.Count);
        BinaryPrimitives.WriteUInt16LittleEndian(span[0x1A..], (ushort)Items.Count);
        for (int i = 0; i < Items.Count; i++)
        {
            var item = span.Slice(RootSize + i * ItemSize, ItemSize);
            var sample = Items[i];
            BinaryPrimitives.WriteUInt32LittleEndian(item, sample.Time);
            BinaryPrimitives.WriteInt16LittleEndian(item[4..], sample.VelocityX);
            BinaryPrimitives.WriteInt16LittleEndian(item[6..], sample.VelocityY);
            BinaryPrimitives.WriteInt16LittleEndian(item[8..], sample.VelocityZ);
            item[10] = (byte)sample.RightX;
            item[11] = (byte)sample.RightY;
            item[12] = (byte)sample.RightZ;
            item[13] = (byte)sample.TopX;
            item[14] = (byte)sample.TopY;
            item[15] = (byte)sample.TopZ;
            item[16] = (byte)sample.SteeringAngle;
            item[17] = (byte)sample.GasPedalPower;
            item[18] = (byte)sample.BrakePedalPower;
            item[19] = sample.HandBrake;
            BinaryPrimitives.WriteSingleLittleEndian(item[20..], sample.Position.X);
            BinaryPrimitives.WriteSingleLittleEndian(item[24..], sample.Position.Y);
            BinaryPrimitives.WriteSingleLittleEndian(item[28..], sample.Position.Z);
        }
        span[dataSize + 8] = (byte)pages;

        // One size class holds every page: base 0x200 << shift, class (log2 page size - 9 - shift), at most class 8.
        int log2 = BitOperations.Log2((uint)pageSize);
        int shift = Math.Max(0, log2 - 17);
        int sizeClass = log2 - 9 - shift;
        uint flags = (uint)shift | sizeClass switch
        {
            8 => (uint)pages << 4,
            7 => (uint)pages << 5,
            6 => (uint)pages << 7,
            5 => (uint)pages << 11,
            _ => (uint)pages << 17,
        };

        var builder = new Rsc7Builder();
        builder.Add(segment).Offset = 0;
        return builder.Build(ResourceVersion, new Rsc7Builder.Layout(flags, 0, pages, 0, segment.Length, 0));
    }
}
