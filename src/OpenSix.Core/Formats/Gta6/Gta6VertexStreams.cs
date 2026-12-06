using System.Numerics;
using System.Text;
using System.Xml;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>An element of a GTA VI vertex buffer: its declaration slot, DXGI format, stride and offset in the buffer.</summary>
public readonly record struct Gta6VertexElement(int Slot, int Format, int Stride, int Offset)
{
    /// <summary>What the declaration slot holds.</summary>
    public string Semantic => Slot switch
    {
        0 => "Position",
        >= 1 and <= 3 => $"Slot{Slot}",
        4 => "Normal",
        >= 5 and <= 7 => $"Slot{Slot}",
        >= 8 and <= 12 => $"Tangent{Slot - 8}",
        16 or 17 => $"BlendWeights{Slot - 16}",
        20 or 21 => $"BlendIndices{Slot - 20}",
        >= 24 and <= 26 => $"Colour{Slot - 24}",
        >= 28 and <= 35 => $"TexCoord{Slot - 28}",
        _ => $"Slot{Slot}",
    };

    /// <summary>The DXGI name of the format, as far as GTA VI's streams use them.</summary>
    public string FormatName => Format switch
    {
        3 => "R32G32B32A32_UINT",
        2 => "R32G32B32A32_FLOAT",
        6 => "R32G32B32_FLOAT",
        10 => "R16G16B16A16_FLOAT",
        12 => "R16G16B16A16_UINT",
        16 => Slot == 0 ? "PACKED_POSITION" : "R32G32_FLOAT",
        24 => "R10G10B10A2_UNORM",
        28 => "R8G8B8A8_UNORM",
        30 => "R8G8B8A8_UINT",
        34 => "R16G16_FLOAT",
        38 => "R16G16_SINT",
        41 => "PACKED_NORMAL",
        57 => "R16_UINT",
        62 => "R8_UINT",
        _ => $"FORMAT_{Format}",
    };
}

/// <summary>One vertex buffer of a <see cref="Gta6VertexStreams"/> resource.</summary>
public sealed class Gta6VertexStream
{
    public int Index { get; }
    public int VertexCount { get; }
    public IReadOnlyList<Gta6VertexElement> Elements { get; }
    public Vector3 Minimum => Vertices.Minimum;
    public Vector3 Maximum => Vertices.Maximum;
    internal Gta6DrawableGeometry.Vertices Vertices { get; }

    internal Gta6VertexStream(int index, IReadOnlyList<Gta6VertexElement> elements, Gta6DrawableGeometry.Vertices vertices)
    {
        Index = index;
        VertexCount = vertices.Count;
        Elements = elements;
        Vertices = vertices;
    }

    /// <summary>The buffer drawn with a model's index buffer, as a geometry the model viewer can show.</summary>
    public DrawableGeometry ToGeometry(ushort[] indices, int shaderIndex) => Vertices.ToGeometry(indices, shaderIndex);
}

/// <summary>
/// A GTA VI (Xbox Series) vertex stream resource (<c>.zvert</c>, type 18): vertex buffers a drawable streams in
/// separately. Big static props (the boats, cargo ship and cars of <c>levels/americas/props/vehicles_static</c>) keep part
/// of their mesh clusters' vertices here, while the clusters' index buffers stay in the drawable's model, which names the
/// streams by the hash of their archive path (<see cref="Gta6StreamedCluster"/>). The resource is a pgBase with an atArray
/// of grcVertexBuffer pointers at +10, the buffers laid out exactly as a geometry's.
/// </summary>
public sealed class Gta6VertexStreams
{
    public const uint ResourceKind = 18;

    public IReadOnlyList<Gta6VertexStream> Buffers { get; }

    Gta6VertexStreams(IReadOnlyList<Gta6VertexStream> buffers) => Buffers = buffers;

    /// <param name="data">The resource's inflated data: its system section, then its graphics section.</param>
    /// <param name="resourceFlags">The resource record's page flags.</param>
    public static Gta6VertexStreams Load(byte[] data, ulong resourceFlags)
    {
        var resource = new Gta6Resource(data, resourceFlags);
        var buffers = new List<Gta6VertexStream>();
        foreach (long offset in resource.PointerArray(0x10))
        {
            var (elements, _) = Gta6DrawableGeometry.ReadDeclaration(resource, offset);
            var vertices = Gta6DrawableGeometry.ReadVertices(resource, offset);
            buffers.Add(new Gta6VertexStream(buffers.Count,
                [.. elements.Select(element => new Gta6VertexElement(element.Slot, element.Format, element.Stride, element.Offset))], vertices));
        }
        return new Gta6VertexStreams(buffers);
    }

    /// <summary>
    /// The resource described as XML for the text viewer: each buffer's vertex count, bounds and elements, and, when the
    /// drawable that streams it is known, the clusters drawn from each buffer.
    /// </summary>
    public byte[] ToXml(string? owner = null, IEnumerable<Gta6StreamedCluster>? clusters = null)
    {
        var used = clusters?.ToLookup(cluster => cluster.BufferIndex);
        var settings = new XmlWriterSettings { Indent = true, Encoding = new UTF8Encoding(false) };
        using var output = new MemoryStream();
        using (var writer = XmlWriter.Create(output, settings))
        {
            writer.WriteStartElement("VertexStreams");
            if (owner != null)
                writer.WriteAttributeString("streamedBy", owner);
            foreach (var buffer in Buffers)
            {
                writer.WriteStartElement("VertexBuffer");
                writer.WriteAttributeString("index", Invariant(buffer.Index));
                writer.WriteAttributeString("vertices", Invariant(buffer.VertexCount));
                WriteVector(writer, "BoundsMin", buffer.Minimum);
                WriteVector(writer, "BoundsMax", buffer.Maximum);
                writer.WriteStartElement("Elements");
                foreach (var element in buffer.Elements)
                {
                    writer.WriteStartElement("Element");
                    writer.WriteAttributeString("semantic", element.Semantic);
                    writer.WriteAttributeString("slot", Invariant(element.Slot));
                    writer.WriteAttributeString("format", element.FormatName);
                    writer.WriteAttributeString("stride", Invariant(element.Stride));
                    writer.WriteAttributeString("offset", $"0x{element.Offset:X}");
                    writer.WriteEndElement();
                }
                writer.WriteEndElement();
                if (used != null)
                {
                    writer.WriteStartElement("Clusters");
                    foreach (var cluster in used[buffer.Index])
                    {
                        writer.WriteStartElement("Cluster");
                        writer.WriteAttributeString("lod", Invariant(cluster.Lod));
                        writer.WriteAttributeString("geometry", Invariant(cluster.Geometry));
                        writer.WriteAttributeString("group", Invariant(cluster.Group));
                        writer.WriteAttributeString("piece", Invariant(cluster.Piece));
                        writer.WriteAttributeString("triangles", Invariant(cluster.Indices.Length / 3));
                        writer.WriteEndElement();
                    }
                    writer.WriteEndElement();
                }
                writer.WriteEndElement();
            }
            writer.WriteEndElement();
        }
        return output.ToArray();
    }

    static string Invariant(int value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    static void WriteVector(XmlWriter writer, string name, Vector3 value)
    {
        writer.WriteStartElement(name);
        writer.WriteAttributeString("x", value.X.ToString("F6", System.Globalization.CultureInfo.InvariantCulture));
        writer.WriteAttributeString("y", value.Y.ToString("F6", System.Globalization.CultureInfo.InvariantCulture));
        writer.WriteAttributeString("z", value.Z.ToString("F6", System.Globalization.CultureInfo.InvariantCulture));
        writer.WriteEndElement();
    }
}
