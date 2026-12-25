using System.Buffers.Binary;
using System.Text;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.Core.Tests;

/// <summary>Animation files that are cut off, changed or something else than they say: reading one says so, whatever is wrong with it.</summary>
public class Gta6DamagedAnimationTests
{
    static IReadOnlyList<Gta6AnimationSource> Read(string extension, byte[] file)
    {
        string path = Path.Combine(Path.GetTempPath(), $"opensix-test-{Guid.NewGuid():N}{extension}");
        File.WriteAllBytes(path, file);
        try
        {
            return Gta6AnimationReaders.Read(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    static IReadOnlyList<Gta6AnimationSource> Read(string extension, string file) => Read(extension, Encoding.UTF8.GetBytes(file));

    static string Gltf(string nodes = """{"children":[1]},{}""", int keys = 2, string times = "SCALAR", int input = 0, string stride = "")
    {
        byte[] data = [.. new float[] { 0, 1, 0, 0, 0, 0, 0, 1 }.SelectMany(BitConverter.GetBytes)];
        return $$$"""
            {"nodes":[{{{nodes}}}],"buffers":[{"uri":"data:application/octet-stream;base64,{{{Convert.ToBase64String(data)}}}"}],
             "bufferViews":[{"buffer":0{{{stride}}}},{"buffer":0,"byteOffset":8}],
             "accessors":[{"bufferView":0,"componentType":5126,"count":{{{keys}}},"type":"{{{times}}}"},{"bufferView":1,"componentType":5126,"count":2,"type":"VEC3"}],
             "animations":[{"samplers":[{"input":{{{input}}},"output":1}],"channels":[{"sampler":0,"target":{"node":1,"path":"translation"}}]}]}
            """;
    }

    [Fact]
    public void GltfIsReadWhenItIsWhole()
    {
        var source = Assert.Single(Read(".gltf", Gltf()));
        Assert.Equal(new[] { -1, 0 }, source.Parents);
        Assert.Equal(1, source.Frames[^1][1].Translation.Z);
        // Some exporters write a stride of nothing for data without gaps.
        Assert.Equal(source.FrameCount, Assert.Single(Read(".gltf", Gltf(stride: ",\"byteStride\":0"))).FrameCount);
    }

    [Fact]
    public void DamagedGltfIsSaidToBe()
    {
        string whole = Gltf();
        string[] damaged =
        [
            "", whole[..(whole.Length / 2)], "[]", """{"nodes":7}""", """{"nodes":[{}],"animations":[{}]}""",
            // More keys than there is data for, another kind of data than is read there, and a part of the file that isn't there.
            Gltf(keys: 9), Gltf(keys: int.MaxValue), Gltf(keys: -1), Gltf(times: "VEC5"), Gltf(input: 7),
            // Nodes in a ring, and one that isn't there.
            Gltf("""{"children":[1]},{"children":[2]},{"children":[1]}"""), Gltf("""{"children":[1,9]},{}"""),
        ];
        foreach (string file in damaged)
            Assert.Throws<InvalidDataException>(() => Read(".gltf", file));
        Assert.Throws<InvalidDataException>(() => Read(".glb", [.. "glTF"u8, .. new byte[8], 0xFF, 0xFF, 0xFF, 0x7F, .. new byte[12]]));
    }

    static string Bvh(string frames = "2", string channels = "3 Zrotation Xrotation Yrotation", string rows = "0 0 0\n0 90 0") => $$"""
        HIERARCHY
        ROOT Hips
        {
          OFFSET 0 0 0
          CHANNELS {{channels}}
        }
        MOTION
        Frames: {{frames}}
        Frame Time: 0.0333333
        {{rows}}
        """;

    [Fact]
    public void DamagedBvhIsSaidToBe()
    {
        Assert.Equal(2, Assert.Single(Read(".bvh", Bvh())).FrameCount);
        string[] damaged =
        [
            "", "HIERARCHY", "HIERARCHY }", "HIERARCHY OFFSET 0 0 0", Bvh(rows: "0 0 0\n0 9O 0"), Bvh(rows: "0 0 0\n0 90"), Bvh(frames: "0"), Bvh(frames: "-3"), Bvh(frames: "2000000000"),
            Bvh(channels: "2000000000 Zrotation"), Bvh(channels: "-1"),
        ];
        foreach (string file in damaged)
            Assert.Throws<InvalidDataException>(() => Read(".bvh", file));
        // Without anything that moves, no number of frames is too large for what the file has.
        Assert.Throws<InvalidDataException>(() => Read(".bvh", Bvh(frames: "2000000000", channels: "0", rows: "")));
    }

    static byte[] Chunk(string name, int size, int count, byte[] data)
    {
        var chunk = new byte[32 + data.Length];
        Encoding.ASCII.GetBytes(name).CopyTo(chunk, 0);
        BinaryPrimitives.WriteInt32LittleEndian(chunk.AsSpan(24), size);
        BinaryPrimitives.WriteInt32LittleEndian(chunk.AsSpan(28), count);
        data.CopyTo(chunk, 32);
        return chunk;
    }

    // One bone, and a key of it for each frame.
    static byte[] Psa(int frames, int keys)
    {
        byte[] info = new byte[168], key = new byte[32], bone = new byte[120];
        BinaryPrimitives.WriteSingleLittleEndian(info.AsSpan(152), 30);
        BinaryPrimitives.WriteInt32LittleEndian(info.AsSpan(164), frames);
        BinaryPrimitives.WriteSingleLittleEndian(key.AsSpan(24), 1);
        BinaryPrimitives.WriteSingleLittleEndian(bone.AsSpan(88), 1);
        return [.. Chunk("ANIMHEAD", 0, 0, []), .. Chunk("BONENAMES", bone.Length, 1, bone), .. Chunk("ANIMINFO", info.Length, 1, info),
            .. Chunk("ANIMKEYS", key.Length, keys, [.. Enumerable.Repeat(key, keys).SelectMany(bytes => bytes)])];
    }

    [Fact]
    public void DamagedPsaIsSaidToBe()
    {
        byte[] whole = Psa(3, 3);
        Assert.Equal(3, Assert.Single(Read(".psa", whole)).FrameCount);
        // What comes after what is needed doesn't matter.
        Assert.Equal(3, Assert.Single(Read(".psa", [.. whole, .. Chunk("REST", -5, 7, [])])).FrameCount);
        byte[][] damaged =
        [
            [], new byte[200], whole[..^40], Psa(4, 3), Psa(0, 3), Psa(-1, 3), Psa(int.MaxValue, 3), [.. Chunk("BONENAMES", -5, 7, []), .. whole],
        ];
        foreach (var file in damaged)
            Assert.Throws<InvalidDataException>(() => Read(".psa", file));
    }
}
