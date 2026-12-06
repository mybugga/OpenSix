using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

internal static class WftTestFixture
{
    public static byte[] Create(bool invalidIndex = false, bool embeddedTexture = false,
        bool openFormatsData = false, bool protectedMesh = false, bool leadingEmptyChild = false, bool skinToHinge = false,
        bool rootOnly = false, string rootBone = "base", string diffuseTexture = "tiles")
    {
        const int systemSize = 0x1400, graphicsSize = 0x100;
        const int mainDrawable = 0x240, partDrawable = 0x350, damagedDrawable = 0x450;
        const int shaderGroup = 0x550, shader = 0x5A0, skeleton = 0x600, bones = 0x640;
        const int group = 0x800, child = 0x950, lod = 0xC80, model = 0xCA0, geometry = 0xCC0;
        const int vertexBuffer = 0xD20, indexBuffer = 0xD60, declaration = 0xD80;
        var file = new byte[12 + systemSize + graphicsSize];
        PutInt(file, 0, Rsc5Resource.Magic);
        PutInt(file, 4, WftFragment.ResourceType);
        PutInt(file, 8, 0xC0000000 | (graphicsSize / 256 << 15) | (systemSize / 256));
        var system = file.AsSpan(12, systemSize);
        var graphics = file.AsSpan(12 + systemSize);

        PutPointer(system, 0xB0, 0xE00);
        PutPointer(system, 0xB4, mainDrawable);
        if (!rootOnly)
        {
            PutPointer(system, 0xD0, 0xDA0);
            PutPointer(system, 0xD4, 0xDE0);
            system[0x1F2] = 1;
            system[0x1F3] = leadingEmptyChild ? (byte)2 : (byte)1;
        }
        PutPointer(system, 0xDA0, group);
        PutPointer(system, leadingEmptyChild ? 0xDE4 : 0xDE0, child);
        PutPointer(system, mainDrawable + 8, shaderGroup);
        PutPointer(system, mainDrawable + 0x0C, skeleton);
        PutPointer(system, mainDrawable + 0x40, lod);
        PutPointer(system, mainDrawable + 0x48, lod);
        PutPointer(system, partDrawable + 0x40, lod);
        PutPointer(system, damagedDrawable + 0x40, lod);
        PutString(system, 0xE00, "pack:/fragment_fixture");

        system[group + 0x10D] = 0xFF;
        system[group + 0x10E] = leadingEmptyChild ? (byte)1 : (byte)0;
        system[group + 0x10F] = 1;
        PutString(system, group + 0x11C, "hinge");
        PutShort(system, child + 0x0E, 1);
        PutPointer(system, child + 0x90, partDrawable);
        PutPointer(system, child + 0x94, damagedDrawable);

        PutPointer(system, skeleton, bones);
        PutShort(system, skeleton + 0x14, 2);
        PutPointer(system, bones, 0xE20);
        PutPointer(system, bones + 0xE0, 0xE30);
        PutPointer(system, bones + 0xE0 + 0x10, bones);
        PutFloat(system, bones + 0x4C, 1);
        PutFloat(system, bones + 0xE0 + 0x4C, 1);
        PutFloat(system, bones + 0xE0 + 0x20, 2);
        PutShort(system, bones + 0xE0 + 0x14, 1);
        PutShort(system, bones + 0xE0 + 0x16, 10);
        PutString(system, 0xE20, rootBone);
        PutString(system, 0xE30, "hinge_bone");

        PutPointer(system, shaderGroup + 8, 0xDB8);
        PutShort(system, shaderGroup + 0x0C, 1);
        PutPointer(system, 0xDB8, shader);
        PutPointer(system, shader + 0x14, 0xDBC);
        PutInt(system, shader + 0x1C, 1);
        PutPointer(system, shader + 0x24, 0xDC0);
        PutInt(system, shader + 0x28, GtaHash.Joaat(openFormatsData ? "gta_default" : "default"));
        PutPointer(system, shader + 0x34, 0xDC4);
        PutPointer(system, shader + 0x44, 0xE40);
        PutPointer(system, 0xDBC, 0xE70);
        system[0xE78] = 2;
        PutInt(system, 0xDC4, openFormatsData ? GtaHash.Joaat("texturesampler") : DrawableShader.DiffuseSampler);
        PutPointer(system, 0xE84, 0xE50);
        PutString(system, 0xE40, openFormatsData ? "gta_default" : "default");
        PutString(system, 0xE50, $"pack:/{diffuseTexture}.dds");
        if (embeddedTexture)
        {
            const int dictionary = 0xF00, texture = 0xF30;
            PutPointer(system, shaderGroup + 4, dictionary);
            PutPointer(system, 0xDBC, texture);
            PutPointer(system, dictionary + 0x18, 0xF20);
            PutShort(system, dictionary + 0x1C, 1);
            PutPointer(system, 0xF20, texture);
            PutPointer(system, texture + 0x14, 0xE50);
            PutShort(system, texture + 0x1C, 4);
            PutShort(system, texture + 0x1E, 4);
            PutInt(system, texture + 0x20, (uint)TextureFormat.DXT1);
            PutShort(system, texture + 0x24, 2);
            system[texture + 0x27] = 1;
            PutInt(system, texture + 0x48, 0x600000A0);
            PutShort(graphics, 0xA0, 0xF800);
        }

        PutPointer(system, lod, 0xDC8);
        PutShort(system, lod + 4, 1);
        PutShort(system, lod + 6, 1);
        PutPointer(system, 0xDC8, model);
        PutPointer(system, model + 4, 0xDCC);
        PutShort(system, model + 8, 1);
        PutShort(system, model + 0x0A, 1);
        PutPointer(system, model + 0x10, 0xDD0);
        system[model + 0x15] = openFormatsData ? (byte)0 : (byte)1;
        PutShort(system, model + 0x1A, 1);
        PutPointer(system, 0xDCC, geometry);

        PutPointer(system, geometry + 0x0C, vertexBuffer);
        PutPointer(system, geometry + 0x1C, indexBuffer);
        PutInt(system, geometry + 0x2C, 3);
        PutInt(system, geometry + 0x30, protectedMesh ? 0u : 1u);
        PutShort(system, geometry + 0x34, 3);
        PutShort(system, geometry + 0x36, 3);
        PutPointer(system, geometry + 0x38, 0xDD4);
        PutShort(system, geometry + 0x3C, 28);
        PutShort(system, geometry + 0x3E, 2);
        PutShort(system, 0xDD6, 1);
        PutShort(system, vertexBuffer + 4, 3);
        PutInt(system, vertexBuffer + 8, 0x60000000);
        PutInt(system, vertexBuffer + 0x0C, 28);
        PutPointer(system, vertexBuffer + 0x10, declaration);
        PutInt(system, indexBuffer + 4, 3);
        PutInt(system, indexBuffer + 8, 0x60000080);
        PutInt(system, declaration, 0x4F);
        system[declaration + 4] = 28;
        system[declaration + 7] = 5;
        BinaryPrimitives.WriteUInt64LittleEndian(system[(declaration + 8)..], 0x100A886);

        PutVertex(graphics, 0, Vector3.Zero, Vector2.Zero);
        PutVertex(graphics, 28, Vector3.UnitX, Vector2.UnitX);
        PutVertex(graphics, 56, Vector3.UnitY, Vector2.UnitY);
        if (skinToHinge)
        {
            PutFloat(system, mainDrawable + 0x30, 3);
            PutFloat(system, mainDrawable + 0x34, 2);
            PutFloat(system, mainDrawable + 0x38, 1);
            graphics[16] = graphics[44] = graphics[72] = 1;
        }
        PutShort(graphics, 0x82, 1);
        PutShort(graphics, 0x84, invalidIndex ? (ushort)3 : (ushort)2);
        if (openFormatsData)
        {
            PutShort(system, geometry + 0x3C, 24);
            PutShort(system, geometry + 0x3E, 0);
            PutInt(system, vertexBuffer + 0x0C, 24);
            PutInt(system, declaration, 0x59);
            system[declaration + 4] = 24;
            system[declaration + 7] = 4;
            BinaryPrimitives.WriteUInt64LittleEndian(system[(declaration + 8)..], 0x109A006);
            PutStaticVertex(graphics, 0, Vector3.Zero, Vector2.Zero);
            PutStaticVertex(graphics, 24, Vector3.UnitX, Vector2.UnitX);
            PutStaticVertex(graphics, 48, Vector3.UnitY, Vector2.UnitY);
            PutPointer(system, 0xE4, 0x1200);
            PutPointer(system, 0xEC, 0x1100);
            if (!rootOnly)
                PutPointer(system, 0xF8, 0x1240);
            system[0x1104] = 12;
            PutFloat(system, 0x1150, 0.5f);
            PutFloat(system, 0x1224, 1);
            PutFloat(system, 0x1228, 0.25f);
            PutIdentity(system, 0x1240);
            PutIdentity(system, child + 0x50);
            PutIdentity(system, partDrawable + 0x80);
            PutIdentity(system, damagedDrawable + 0x80);
            PutPointer(system, partDrawable + 0xC0, 0x1300);
            PutFloat(system, child + 4, 1);
            PutFloat(system, child + 8, 0.5f);
            PutFloat(system, 0x1308, 0.25f);
            PutFloat(system, 0x130C, 0.25f);
            for (int i = 0; i < 3; i++)
            {
                PutFloat(system, 0x1310 + i * 4, 0.25f);
                PutFloat(system, 0x1320 + i * 4, -0.25f);
            }
            system[0x1390] = 1;
            system[0x1391] = 2;
            PutShort(system, 0x1392, 3);
            PutPointer(system, model + 0x0C, 0x1280);
            PutFloat(system, 0x128C, 1);
            PutFloat(system, mainDrawable + 0x50, 50);
            PutFloat(system, mainDrawable + 0x58, 100);
        }
        using var output = new MemoryStream();
        output.Write(file.AsSpan(0, 12));
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(file.AsSpan(12));
        return output.ToArray();
    }

    static void PutIdentity(Span<byte> data, int offset)
    {
        for (int i = 0; i < 4; i++)
            PutFloat(data, offset + i * 20, 1);
    }

    static void PutVertex(Span<byte> data, int offset, Vector3 point, Vector2 uv)
    {
        PutFloat(data, offset, point.X);
        PutFloat(data, offset + 4, point.Y);
        PutFloat(data, offset + 8, point.Z);
        data[offset + 12] = 255;
        PutInt(data, offset + 20, 511u << 20);
        BinaryPrimitives.WriteHalfLittleEndian(data[(offset + 24)..], (Half)uv.X);
        BinaryPrimitives.WriteHalfLittleEndian(data[(offset + 26)..], (Half)uv.Y);
    }

    static void PutStaticVertex(Span<byte> data, int offset, Vector3 point, Vector2 uv)
    {
        PutFloat(data, offset, point.X);
        PutFloat(data, offset + 4, point.Y);
        PutFloat(data, offset + 8, point.Z);
        PutInt(data, offset + 12, 511u << 20);
        PutInt(data, offset + 16, 0xFF112233);
        BinaryPrimitives.WriteHalfLittleEndian(data[(offset + 20)..], (Half)uv.X);
        BinaryPrimitives.WriteHalfLittleEndian(data[(offset + 22)..], (Half)uv.Y);
    }

    static void PutPointer(Span<byte> data, int offset, int target) => PutInt(data, offset, 0x50000000u + (uint)target);
    static void PutInt(Span<byte> data, int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data[offset..], value);
    static void PutShort(Span<byte> data, int offset, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(data[offset..], value);
    static void PutFloat(Span<byte> data, int offset, float value) => BinaryPrimitives.WriteSingleLittleEndian(data[offset..], value);
    static void PutString(Span<byte> data, int offset, string value) => Encoding.ASCII.GetBytes(value.AsSpan(), data[offset..]);
}
