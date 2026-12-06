using System.Buffers.Binary;
using OpenSix.Core.Formats.Meta;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.Rdr2;

public sealed record Rdr2MetadataDocument(byte[] Xml, IReadOnlyList<string> Issues)
{
    public static Rdr2MetadataDocument Read(byte[] data, MetaNames names, Func<byte[], Rsc8Resource>? readResource = null)
    {
        try
        {
            return ReadDocument(data, names, readResource);
        }
        catch (Exception error) when (error is ArgumentOutOfRangeException or IndexOutOfRangeException or OverflowException)
        {
            throw new InvalidDataException("The RDR2 metadata contains an invalid table or field range.", error);
        }
    }

    static Rdr2MetadataDocument ReadDocument(byte[] data, MetaNames names, Func<byte[], Rsc8Resource>? readResource)
    {
        if (RbfFile.IsRbf(data))
            return new Rdr2MetadataDocument([.. MetaXmlWriter.Utf8WithBom.GetPreamble(),
                .. MetaXmlWriter.Utf8WithBom.GetBytes(RbfFile.ToXml(data))], []);

        MetaFile file;
        if (MetaFile.IsPso(data))
            file = MetaFile.LoadRdr2Pso(data);
        else if (data.Length >= 16 && BinaryPrimitives.ReadUInt32LittleEndian(data) == Rsc8Resource.Magic)
            file = MetaFile.LoadRdr2Resource(readResource != null ? readResource(data) : Rsc8Resource.Load(data));
        else
            throw new InvalidDataException("This file is not RDR2 PSO, RBF, or an RSC8 meta resource.");

        var reader = new MetaReader(file);
        byte[] xml = new MetaXmlWriter(file, names).WriteBytes(reader.ReadRoot());
        return new Rdr2MetadataDocument(xml, reader.Issues);
    }

    public static bool IsMetadataName(string name) => Path.GetExtension(name).ToLowerInvariant() is
        ".ymt" or ".ymf" or ".yas" or ".ych" or ".ymap" or ".ytyp";
}
