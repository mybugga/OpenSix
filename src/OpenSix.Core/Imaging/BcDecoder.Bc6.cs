// BC6H decoder ported from bcdec by Sergii Kudlai under the MIT license. See THIRD-PARTY-NOTICES.md.
using System.Buffers.Binary;

namespace OpenSix.Core.Imaging;

public static partial class BcDecoder
{
    // Endpoint precision indexed by mode, in the same order as ReadBc6Endpoints.
    static readonly byte[] Bc6BaseBits = [10, 7, 11, 11, 11, 9, 8, 8, 8, 6, 10, 11, 12, 16];
    static readonly byte[] Bc6RedBits = [5, 6, 5, 4, 4, 5, 6, 5, 5, 6, 10, 9, 8, 4];
    static readonly byte[] Bc6GreenBits = [5, 6, 4, 5, 4, 5, 5, 6, 5, 6, 10, 9, 8, 4];
    static readonly byte[] Bc6BlueBits = [5, 6, 4, 4, 5, 5, 5, 5, 6, 6, 10, 9, 8, 4];

    static void Bc6Block(ReadOnlySpan<byte> block, Span<byte> rgba, bool signed)
    {
        Span<ushort> rgb = stackalloc ushort[16 * 3];
        DecodeBc6HalfBlock(block, rgb, signed);
        for (int i = 0; i < 16; i++)
        {
            for (int channel = 0; channel < 3; channel++)
                rgba[i * 4 + channel] = HalfToSrgb8.Value[rgb[i * 3 + channel]];
            rgba[i * 4 + 3] = 255;
        }
    }

    // ToSrgb8 of every half-float bit pattern, so a block needs no powers.
    static readonly Lazy<byte[]> HalfToSrgb8 = new(() =>
    {
        var table = new byte[65536];
        for (int bits = 0; bits < table.Length; bits++)
            table[bits] = ToSrgb8((float)BitConverter.UInt16BitsToHalf((ushort)bits));
        return table;
    });

    static byte ToSrgb8(float linear)
    {
        linear = Math.Clamp(linear, 0, 1);
        float value = linear < 0.0031308f ? 12.92f * linear : 1.055f * MathF.Pow(linear, 1f / 2.4f) - 0.055f;
        return (byte)MathF.Round(value * 255);
    }

    internal static void DecodeBc6HalfBlock(ReadOnlySpan<byte> block, Span<ushort> rgb, bool signed)
    {
        var bits = new BitReader(BinaryPrimitives.ReadUInt64LittleEndian(block), BinaryPrimitives.ReadUInt64LittleEndian(block[8..]));
        int prefix = bits.Read(2);
        if (prefix > 1)
            prefix |= bits.Read(3) << 2;

        Span<int> red = stackalloc int[4];
        Span<int> green = stackalloc int[4];
        Span<int> blue = stackalloc int[4];
        red.Clear();
        green.Clear();
        blue.Clear();
        int mode = ReadBc6Endpoints(ref bits, prefix, red, green, blue);
        if (mode < 0)
        {
            rgb[..48].Clear(); // Reserved modes decode to opaque black.
            return;
        }

        int subsets = mode < 10 ? 2 : 1;
        int partition = subsets == 2 ? bits.Read(5) : 0;
        int endpointCount = subsets * 2;
        int baseBits = Bc6BaseBits[mode];
        bool delta = mode is not (9 or 10);
        ExpandBc6Endpoints(red[..endpointCount], baseBits, Bc6RedBits[mode], delta, signed);
        ExpandBc6Endpoints(green[..endpointCount], baseBits, Bc6GreenBits[mode], delta, signed);
        ExpandBc6Endpoints(blue[..endpointCount], baseBits, Bc6BlueBits[mode], delta, signed);

        int indexBits = subsets == 2 ? 3 : 4;
        var weights = subsets == 2 ? Weight3 : Weight4;
        for (int i = 0; i < 16; i++)
        {
            int subset = SubsetOf(subsets, partition, i);
            int index = bits.Read(indexBits - (subset >> 7));
            int endpoint = (subset & 1) * 2;
            rgb[i * 3] = FinishBc6(Interpolate(red[endpoint], red[endpoint + 1], weights, index), signed);
            rgb[i * 3 + 1] = FinishBc6(Interpolate(green[endpoint], green[endpoint + 1], weights, index), signed);
            rgb[i * 3 + 2] = FinishBc6(Interpolate(blue[endpoint], blue[endpoint + 1], weights, index), signed);
        }
    }

    static void ExpandBc6Endpoints(Span<int> values, int baseBits, int remainingBits, bool delta, bool signed)
    {
        int anchor = signed ? ExtendBc6Sign(values[0], baseBits) : values[0];
        values[0] = UnquantizeBc6(anchor, baseBits, signed);
        for (int i = 1; i < values.Length; i++)
        {
            int value = delta || signed ? ExtendBc6Sign(values[i], remainingBits) : values[i];
            if (delta)
            {
                value = (value + anchor) & ((1 << baseBits) - 1);
                if (signed)
                    value = ExtendBc6Sign(value, baseBits);
            }
            values[i] = UnquantizeBc6(value, baseBits, signed);
        }
    }

    static int ExtendBc6Sign(int value, int bits) => (value << (32 - bits)) >> (32 - bits);

    static int UnquantizeBc6(int value, int bits, bool signed)
    {
        if (value == 0)
            return 0;
        if (!signed)
        {
            if (bits >= 15)
                return value;
            return value == (1 << bits) - 1 ? 0xFFFF : ((value << 16) + 0x8000) >> bits;
        }
        if (bits >= 16)
            return value;
        int magnitude = Math.Abs(value);
        int unquantized = magnitude >= (1 << (bits - 1)) - 1
            ? 0x7FFF : ((magnitude << 15) + 0x4000) >> (bits - 1);
        return value < 0 ? -unquantized : unquantized;
    }

    static ushort FinishBc6(int value, bool signed)
    {
        int magnitude = (Math.Abs(value) * 31) >> (signed ? 5 : 6);
        return (ushort)(value < 0 && magnitude != 0 ? magnitude | 0x8000 : magnitude);
    }

    static int ReadBc6Reverse(ref BitReader bits, int count)
    {
        int value = 0;
        for (int i = 0; i < count; i++)
            value = (value << 1) | bits.Read(1);
        return value;
    }

    // BC6H packs endpoint fields differently in each mode. Read them in their bitstream order.
    static int ReadBc6Endpoints(ref BitReader bits, int mode, scoped Span<int> red, scoped Span<int> green, scoped Span<int> blue)
    {
        switch (mode)
        {
            case 0b00000:
                green[2] |= bits.Read(1) << 4;
                blue[2] |= bits.Read(1) << 4;
                blue[3] |= bits.Read(1) << 4;
                red[0] |= bits.Read(10);
                green[0] |= bits.Read(10);
                blue[0] |= bits.Read(10);
                red[1] |= bits.Read(5);
                green[3] |= bits.Read(1) << 4;
                green[2] |= bits.Read(4);
                green[1] |= bits.Read(5);
                blue[3] |= bits.Read(1);
                green[3] |= bits.Read(4);
                blue[1] |= bits.Read(5);
                blue[3] |= bits.Read(1) << 1;
                blue[2] |= bits.Read(4);
                red[2] |= bits.Read(5);
                blue[3] |= bits.Read(1) << 2;
                red[3] |= bits.Read(5);
                blue[3] |= bits.Read(1) << 3;
                return 0;

            case 0b00001:
                green[2] |= bits.Read(1) << 5;
                green[3] |= bits.Read(1) << 4;
                green[3] |= bits.Read(1) << 5;
                red[0] |= bits.Read(7);
                blue[3] |= bits.Read(1);
                blue[3] |= bits.Read(1) << 1;
                blue[2] |= bits.Read(1) << 4;
                green[0] |= bits.Read(7);
                blue[2] |= bits.Read(1) << 5;
                blue[3] |= bits.Read(1) << 2;
                green[2] |= bits.Read(1) << 4;
                blue[0] |= bits.Read(7);
                blue[3] |= bits.Read(1) << 3;
                blue[3] |= bits.Read(1) << 5;
                blue[3] |= bits.Read(1) << 4;
                red[1] |= bits.Read(6);
                green[2] |= bits.Read(4);
                green[1] |= bits.Read(6);
                green[3] |= bits.Read(4);
                blue[1] |= bits.Read(6);
                blue[2] |= bits.Read(4);
                red[2] |= bits.Read(6);
                red[3] |= bits.Read(6);
                return 1;

            case 0b00010:
                red[0] |= bits.Read(10);
                green[0] |= bits.Read(10);
                blue[0] |= bits.Read(10);
                red[1] |= bits.Read(5);
                red[0] |= bits.Read(1) << 10;
                green[2] |= bits.Read(4);
                green[1] |= bits.Read(4);
                green[0] |= bits.Read(1) << 10;
                blue[3] |= bits.Read(1);
                green[3] |= bits.Read(4);
                blue[1] |= bits.Read(4);
                blue[0] |= bits.Read(1) << 10;
                blue[3] |= bits.Read(1) << 1;
                blue[2] |= bits.Read(4);
                red[2] |= bits.Read(5);
                blue[3] |= bits.Read(1) << 2;
                red[3] |= bits.Read(5);
                blue[3] |= bits.Read(1) << 3;
                return 2;

            case 0b00110:
                red[0] |= bits.Read(10);
                green[0] |= bits.Read(10);
                blue[0] |= bits.Read(10);
                red[1] |= bits.Read(4);
                red[0] |= bits.Read(1) << 10;
                green[3] |= bits.Read(1) << 4;
                green[2] |= bits.Read(4);
                green[1] |= bits.Read(5);
                green[0] |= bits.Read(1) << 10;
                green[3] |= bits.Read(4);
                blue[1] |= bits.Read(4);
                blue[0] |= bits.Read(1) << 10;
                blue[3] |= bits.Read(1) << 1;
                blue[2] |= bits.Read(4);
                red[2] |= bits.Read(4);
                blue[3] |= bits.Read(1);
                blue[3] |= bits.Read(1) << 2;
                red[3] |= bits.Read(4);
                green[2] |= bits.Read(1) << 4;
                blue[3] |= bits.Read(1) << 3;
                return 3;

            case 0b01010:
                red[0] |= bits.Read(10);
                green[0] |= bits.Read(10);
                blue[0] |= bits.Read(10);
                red[1] |= bits.Read(4);
                red[0] |= bits.Read(1) << 10;
                blue[2] |= bits.Read(1) << 4;
                green[2] |= bits.Read(4);
                green[1] |= bits.Read(4);
                green[0] |= bits.Read(1) << 10;
                blue[3] |= bits.Read(1);
                green[3] |= bits.Read(4);
                blue[1] |= bits.Read(5);
                blue[0] |= bits.Read(1) << 10;
                blue[2] |= bits.Read(4);
                red[2] |= bits.Read(4);
                blue[3] |= bits.Read(1) << 1;
                blue[3] |= bits.Read(1) << 2;
                red[3] |= bits.Read(4);
                blue[3] |= bits.Read(1) << 4;
                blue[3] |= bits.Read(1) << 3;
                return 4;

            case 0b01110:
                red[0] |= bits.Read(9);
                blue[2] |= bits.Read(1) << 4;
                green[0] |= bits.Read(9);
                green[2] |= bits.Read(1) << 4;
                blue[0] |= bits.Read(9);
                blue[3] |= bits.Read(1) << 4;
                red[1] |= bits.Read(5);
                green[3] |= bits.Read(1) << 4;
                green[2] |= bits.Read(4);
                green[1] |= bits.Read(5);
                blue[3] |= bits.Read(1);
                green[3] |= bits.Read(4);
                blue[1] |= bits.Read(5);
                blue[3] |= bits.Read(1) << 1;
                blue[2] |= bits.Read(4);
                red[2] |= bits.Read(5);
                blue[3] |= bits.Read(1) << 2;
                red[3] |= bits.Read(5);
                blue[3] |= bits.Read(1) << 3;
                return 5;

            case 0b10010:
                red[0] |= bits.Read(8);
                green[3] |= bits.Read(1) << 4;
                blue[2] |= bits.Read(1) << 4;
                green[0] |= bits.Read(8);
                blue[3] |= bits.Read(1) << 2;
                green[2] |= bits.Read(1) << 4;
                blue[0] |= bits.Read(8);
                blue[3] |= bits.Read(1) << 3;
                blue[3] |= bits.Read(1) << 4;
                red[1] |= bits.Read(6);
                green[2] |= bits.Read(4);
                green[1] |= bits.Read(5);
                blue[3] |= bits.Read(1);
                green[3] |= bits.Read(4);
                blue[1] |= bits.Read(5);
                blue[3] |= bits.Read(1) << 1;
                blue[2] |= bits.Read(4);
                red[2] |= bits.Read(6);
                red[3] |= bits.Read(6);
                return 6;

            case 0b10110:
                red[0] |= bits.Read(8);
                blue[3] |= bits.Read(1);
                blue[2] |= bits.Read(1) << 4;
                green[0] |= bits.Read(8);
                green[2] |= bits.Read(1) << 5;
                green[2] |= bits.Read(1) << 4;
                blue[0] |= bits.Read(8);
                green[3] |= bits.Read(1) << 5;
                blue[3] |= bits.Read(1) << 4;
                red[1] |= bits.Read(5);
                green[3] |= bits.Read(1) << 4;
                green[2] |= bits.Read(4);
                green[1] |= bits.Read(6);
                green[3] |= bits.Read(4);
                blue[1] |= bits.Read(5);
                blue[3] |= bits.Read(1) << 1;
                blue[2] |= bits.Read(4);
                red[2] |= bits.Read(5);
                blue[3] |= bits.Read(1) << 2;
                red[3] |= bits.Read(5);
                blue[3] |= bits.Read(1) << 3;
                return 7;

            case 0b11010:
                red[0] |= bits.Read(8);
                blue[3] |= bits.Read(1) << 1;
                blue[2] |= bits.Read(1) << 4;
                green[0] |= bits.Read(8);
                blue[2] |= bits.Read(1) << 5;
                green[2] |= bits.Read(1) << 4;
                blue[0] |= bits.Read(8);
                blue[3] |= bits.Read(1) << 5;
                blue[3] |= bits.Read(1) << 4;
                red[1] |= bits.Read(5);
                green[3] |= bits.Read(1) << 4;
                green[2] |= bits.Read(4);
                green[1] |= bits.Read(5);
                blue[3] |= bits.Read(1);
                green[3] |= bits.Read(4);
                blue[1] |= bits.Read(6);
                blue[2] |= bits.Read(4);
                red[2] |= bits.Read(5);
                blue[3] |= bits.Read(1) << 2;
                red[3] |= bits.Read(5);
                blue[3] |= bits.Read(1) << 3;
                return 8;

            case 0b11110:
                red[0] |= bits.Read(6);
                green[3] |= bits.Read(1) << 4;
                blue[3] |= bits.Read(1);
                blue[3] |= bits.Read(1) << 1;
                blue[2] |= bits.Read(1) << 4;
                green[0] |= bits.Read(6);
                green[2] |= bits.Read(1) << 5;
                blue[2] |= bits.Read(1) << 5;
                blue[3] |= bits.Read(1) << 2;
                green[2] |= bits.Read(1) << 4;
                blue[0] |= bits.Read(6);
                green[3] |= bits.Read(1) << 5;
                blue[3] |= bits.Read(1) << 3;
                blue[3] |= bits.Read(1) << 5;
                blue[3] |= bits.Read(1) << 4;
                red[1] |= bits.Read(6);
                green[2] |= bits.Read(4);
                green[1] |= bits.Read(6);
                green[3] |= bits.Read(4);
                blue[1] |= bits.Read(6);
                blue[2] |= bits.Read(4);
                red[2] |= bits.Read(6);
                red[3] |= bits.Read(6);
                return 9;

            case 0b00011:
                red[0] |= bits.Read(10);
                green[0] |= bits.Read(10);
                blue[0] |= bits.Read(10);
                red[1] |= bits.Read(10);
                green[1] |= bits.Read(10);
                blue[1] |= bits.Read(10);
                return 10;

            case 0b00111:
                red[0] |= bits.Read(10);
                green[0] |= bits.Read(10);
                blue[0] |= bits.Read(10);
                red[1] |= bits.Read(9);
                red[0] |= bits.Read(1) << 10;
                green[1] |= bits.Read(9);
                green[0] |= bits.Read(1) << 10;
                blue[1] |= bits.Read(9);
                blue[0] |= bits.Read(1) << 10;
                return 11;

            case 0b01011:
                red[0] |= bits.Read(10);
                green[0] |= bits.Read(10);
                blue[0] |= bits.Read(10);
                red[1] |= bits.Read(8);
                red[0] |= ReadBc6Reverse(ref bits, 2) << 10;
                green[1] |= bits.Read(8);
                green[0] |= ReadBc6Reverse(ref bits, 2) << 10;
                blue[1] |= bits.Read(8);
                blue[0] |= ReadBc6Reverse(ref bits, 2) << 10;
                return 12;

            case 0b01111:
                red[0] |= bits.Read(10);
                green[0] |= bits.Read(10);
                blue[0] |= bits.Read(10);
                red[1] |= bits.Read(4);
                red[0] |= ReadBc6Reverse(ref bits, 6) << 10;
                green[1] |= bits.Read(4);
                green[0] |= ReadBc6Reverse(ref bits, 6) << 10;
                blue[1] |= bits.Read(4);
                blue[0] |= ReadBc6Reverse(ref bits, 6) << 10;
                return 13;
            default:
                return -1;
        }
    }
}
