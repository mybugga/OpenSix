using System.Buffers.Binary;
using System.Text;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// The name table of a GTA VI skeleton (crSkeletonData +48): its bones' names as a tree of the parts they share, in
/// any case (<c>WPN_VFX</c> is under <c>Wpn_</c>). u16 bone count, u16 size of the tree, then its nodes level by level, each
/// u16 distance to the next node under the same one, u16 distance to the first node under it, i16 distance to its bone's place in the list after the tree (negative, to the first
/// one's under it, when no bone ends there) and its text with a zero; then the list, the bones' u16 indices in the tree's
/// order. Every distance is from the node; 0 for none.
/// </summary>
static class Gta6BoneNameTree
{
    const int NodeSize = 6;

    sealed class Node(string text)
    {
        public string Text = text;
        public int Bone = -1, At, Place;
        public List<Node> Under = [];
    }

    public static byte[] Build(IReadOnlyList<string> names)
    {
        var root = new Node("");
        for (int bone = 0; bone < names.Count; bone++)
            Add(root, names[bone], bone);

        var nodes = new List<Node>();
        int size = 4;
        for (var level = root.Under; level.Count > 0; level = [.. level.SelectMany(node => node.Under)])
            foreach (var node in level)
            {
                node.At = size;
                size += NodeSize + node.Text.Length + 1;
                nodes.Add(node);
            }
        var bones = new List<int>();
        Number(root, bones);

        var data = new byte[size + bones.Count * 2];
        BinaryPrimitives.WriteUInt16LittleEndian(data, checked((ushort)names.Count));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), checked((ushort)size));
        foreach (var node in nodes.Prepend(root))
            for (int i = 0; i < node.Under.Count; i++)
                WriteNode(data, node.Under[i], i + 1 < node.Under.Count ? node.Under[i + 1] : null, size);
        for (int i = 0; i < bones.Count; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(size + i * 2), checked((ushort)bones[i]));
        return data;
    }

    static void WriteNode(byte[] data, Node node, Node? next, int size)
    {
        int place = size + node.Place * 2 - node.At;
        var at = data.AsSpan(node.At);
        BinaryPrimitives.WriteUInt16LittleEndian(at, checked((ushort)(next == null ? 0 : next.At - node.At)));
        BinaryPrimitives.WriteUInt16LittleEndian(at[2..], checked((ushort)(node.Under.Count == 0 ? 0 : node.Under[0].At - node.At)));
        BinaryPrimitives.WriteInt16LittleEndian(at[4..], checked((short)(node.Bone < 0 ? -place : place)));
        Encoding.ASCII.GetBytes(node.Text, at[NodeSize..]);
    }

    static bool Same(char a, char b) => char.ToLowerInvariant(a) == char.ToLowerInvariant(b);

    static void Add(Node node, string name, int bone)
    {
        while (true)
        {
            var next = node.Under.FirstOrDefault(under => Same(under.Text[0], name[0]));
            if (next == null)
            {
                node.Under.Add(new Node(name) { Bone = bone });
                return;
            }
            int shared = next.Text.Zip(name).TakeWhile(pair => Same(pair.First, pair.Second)).Count();
            if (shared < next.Text.Length)
            {
                next.Under = [new Node(next.Text[shared..]) { Bone = next.Bone, Under = next.Under }];
                next.Text = next.Text[..shared];
                next.Bone = -1;
            }
            name = name[shared..];
            if (name.Length == 0)
            {
                next.Bone = bone;
                return;
            }
            node = next;
        }
    }

    // The bones in the tree's order, a node's before those under it.
    static void Number(Node node, List<int> bones)
    {
        node.Place = bones.Count;
        if (node.Bone >= 0)
            bones.Add(node.Bone);
        foreach (var under in node.Under)
            Number(under, bones);
    }
}
