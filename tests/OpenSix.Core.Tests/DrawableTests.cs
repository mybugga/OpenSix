using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

public class DrawableTests
{
    static readonly Vector3[] Positions = [new(1, 2, 3), new(4, 5, 6), new(7, 8, 9)];
    static readonly Vector3[] Normals = [new(0, 0, 1), new(0, 1, 0), new(1, 0, 0)];
    static readonly Vector4[] Tangents = [new(1, 0, 0, 1), new(0, 1, 0, -1), new(0, 0, 1, 1)];
    static readonly Vector2[] TexCoords = [new(0, 0), new(1, 0), new(0.5f, 1)];
    const uint ShaderName = 0x1234ABCD;

    /// <summary>
    /// A one-triangle GTA V Enhanced drawable: vertices in Enhanced order (position, normal, tangent, colour, texture
    /// coordinates) described by the 52-entry start-offset table, and a shader whose DiffuseTex is "body_d".
    /// </summary>
    static byte[] EnhancedDrawable()
    {
        var b = new Rsc7Builder();
        var drawable = b.Add(new byte[0xB0]);
        var shaderGroup = b.Add(new byte[0x40]);
        var shaderList = b.Add(new byte[8]);
        var shader = b.Add(new byte[0x40]);
        var textureList = b.Add(new byte[8]);
        var texture = b.Add(new byte[0x80]);
        var textureName = b.Add("body_d\0"u8.ToArray(), alignment: 1);
        var parameters = b.Add(new byte[16]);
        var lodList = b.Add(new byte[0x10]);
        var modelList = b.Add(new byte[8]);
        var model = b.Add(new byte[0x30]);
        var geometryList = b.Add(new byte[8]);
        var shaderMapping = b.Add(new byte[2]);
        var geometry = b.Add(new byte[0x98]);
        var vertexBuffer = b.Add(new byte[0x40]);
        var offsets = b.Add(new byte[52 * 4]);
        var vertexData = b.Add(new byte[3 * 52]);
        var indexBuffer = b.Add(new byte[0x20]);
        var indexData = b.Add(new byte[6]);

        b.Pointer(drawable, 0x10, shaderGroup);
        b.Pointer(drawable, 0x50, lodList);
        b.Pointer(shaderGroup, 0x10, shaderList);
        BinaryPrimitives.WriteUInt16LittleEndian(shaderGroup.Data.AsSpan(0x18), 1);
        b.Pointer(shaderList, 0, shader);
        BinaryPrimitives.WriteUInt32LittleEndian(shader.Data, ShaderName);
        b.Pointer(shader, 0x10, textureList);
        b.Pointer(shader, 0x20, parameters);
        b.Pointer(textureList, 0, texture);
        b.Pointer(texture, 0x28, textureName);
        // Header: one texture, no samplers, one entry; the entry names texture 0 (kind 0).
        parameters.Data[1] = 1;
        parameters.Data[4] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(parameters.Data.AsSpan(8), GtaHash.Joaat("DiffuseTex"));

        b.Pointer(lodList, 0, modelList);
        BinaryPrimitives.WriteUInt16LittleEndian(lodList.Data.AsSpan(8), 1);
        b.Pointer(modelList, 0, model);
        b.Pointer(model, 0x08, geometryList);
        BinaryPrimitives.WriteUInt16LittleEndian(model.Data.AsSpan(0x10), 1);
        b.Pointer(model, 0x20, shaderMapping);
        b.Pointer(geometryList, 0, geometry);
        b.Pointer(geometry, 0x18, vertexBuffer);
        b.Pointer(geometry, 0x38, indexBuffer);

        BinaryPrimitives.WriteUInt32LittleEndian(vertexBuffer.Data.AsSpan(0x08), 3);
        BinaryPrimitives.WriteUInt32LittleEndian(vertexBuffer.Data.AsSpan(0x0C), 52);
        BinaryPrimitives.WriteUInt64LittleEndian(vertexBuffer.Data.AsSpan(0x10), 0x580409);
        b.Pointer(vertexBuffer, 0x18, vertexData);
        b.Pointer(vertexBuffer, 0x38, offsets);
        // Start offsets per Enhanced slot: position 0 (slot 0), normal 12 (slot 4), tangent 24 (slot 8),
        // colour 40 (slot 24), texture coordinates 44 (slot 28); absent slots repeat the next start.
        for (int slot = 0; slot < 52; slot++)
        {
            int start = slot switch { 0 => 0, <= 4 => 12, <= 8 => 24, <= 24 => 40, <= 28 => 44, _ => 52 };
            BinaryPrimitives.WriteInt32LittleEndian(offsets.Data.AsSpan(slot * 4), start);
        }
        for (int v = 0; v < 3; v++)
        {
            var s = vertexData.Data.AsSpan(v * 52);
            Write(s, Positions[v].X, Positions[v].Y, Positions[v].Z);
            Write(s[12..], Normals[v].X, Normals[v].Y, Normals[v].Z);
            Write(s[24..], Tangents[v].X, Tangents[v].Y, Tangents[v].Z, Tangents[v].W);
            BinaryPrimitives.WriteUInt32LittleEndian(s[40..], 0xFF00FF00u + (uint)v);
            Write(s[44..], TexCoords[v].X, TexCoords[v].Y);
        }

        BinaryPrimitives.WriteUInt32LittleEndian(indexBuffer.Data.AsSpan(0x08), 3);
        BinaryPrimitives.WriteUInt32LittleEndian(indexBuffer.Data.AsSpan(0x0C), 2);
        b.Pointer(indexBuffer, 0x18, indexData);
        for (int i = 0; i < 3; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(indexData.Data.AsSpan(i * 2), (ushort)(2 - i));

        return b.Build(159, b.Arrange());
    }

    static void Write(Span<byte> s, params float[] values)
    {
        for (int i = 0; i < values.Length; i++)
            BinaryPrimitives.WriteSingleLittleEndian(s[(i * 4)..], values[i]);
    }

    [Fact]
    public void ReadsEnhancedDrawablesInLegacyLayout()
    {
        var drawable = Drawable.LoadAll(EnhancedDrawable(), "test.ydr").Single();

        var shader = drawable.Shaders.Single();
        Assert.Equal(ShaderName, shader.NameHash);
        Assert.Equal("body_d", shader.DiffuseTexture);
        Assert.Equal("body_d", shader.Textures[DrawableShader.DiffuseSampler]);

        var geometry = drawable.Lods[0].Single();
        // Legacy slots: 0 position, 3 normal, 4 colour, 6 texture coordinates, 14 tangent; Legacy order puts the
        // tangent last.
        Assert.Equal(0x4059u, geometry.ComponentFlags);
        Assert.Equal(52, geometry.Stride);
        Assert.True(geometry.LayoutMatchesStride());
        Assert.Equal(Positions, geometry.Positions());
        Assert.Equal(Normals, geometry.Normals());
        Assert.Equal(TexCoords, geometry.TexCoords(0));
        Assert.Equal(36, geometry.OffsetOf(14));
        Assert.Equal(24, geometry.OffsetOf(4));
        for (int v = 0; v < 3; v++)
        {
            var s = geometry.Vertices.AsSpan(v * geometry.Stride);
            Assert.Equal(0xFF00FF00u + (uint)v, BinaryPrimitives.ReadUInt32LittleEndian(s[24..]));
            Assert.Equal(Tangents[v].W, BinaryPrimitives.ReadSingleLittleEndian(s[(36 + 12)..]));
        }
        Assert.Equal([2, 1, 0], geometry.Indices);
    }
}
