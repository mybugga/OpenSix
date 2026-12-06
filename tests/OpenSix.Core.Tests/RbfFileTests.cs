using System.Text;
using System.Xml.Linq;
using OpenSix.Core.Formats.Meta;

namespace OpenSix.Core.Tests;

public class RbfFileTests
{
    [Fact]
    public void EditsOriginalTagsAndKeepsUntouchedFloatBits()
    {
        byte[] original = BuildCutscene(24, ready: false, "001", 2f);
        var xml = XDocument.Parse(RbfFile.ToXml(original));
        Assert.Equal(original, RbfFile.EditXml(original, xml.ToString()));

        xml.Root!.SetAttributeValue("frame", "48");
        xml.Root.SetAttributeValue("ready", "true");
        xml.Root.SetAttributeValue("value", "00022");
        var values = xml.Root.Element("position")!;
        string unchanged = values.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[0];
        values.Value = unchanged + " 3.5";

        byte[] expected = BuildCutscene(48, ready: true, "00022", 3.5f);
        byte[] converted = RbfFile.EditXml(original, xml.ToString());
        Assert.Equal(expected, converted);
        Assert.Equal(BuildCutscene(24, ready: false, "001", 2f), original);
    }

    [Fact]
    public void RejectsEditsThatCannotKeepTheOriginalShapeOrTypes()
    {
        byte[] original = BuildCutscene(24, ready: false, "001", 2f);
        string xml = RbfFile.ToXml(original);
        Assert.Throws<InvalidDataException>(() => RbfFile.EditXml(original, xml.Replace("frame=\"24\"", "frame=\"twenty\"")));
        Assert.Throws<InvalidDataException>(() => RbfFile.EditXml(original, xml.Replace("ready=\"false\"", "ready=\"1\"")));
        Assert.Throws<InvalidDataException>(() => RbfFile.EditXml(original, xml.Replace("</Cutscene>", "<extra/></Cutscene>")));
        Assert.Throws<InvalidDataException>(() => RbfFile.EditXml(original, xml.Replace("float_array", "int_array")));
        Assert.Throws<InvalidDataException>(() => RbfFile.EditXml(original, xml.Replace("</position>", " 4</position>")));
        Assert.Equal(BuildCutscene(24, ready: false, "001", 2f), original);
    }

    [Fact]
    public void ImportsCutXmlWithScalarsVectorsAndNativeDataTypes()
    {
        const string projection = """
            <Cutscene name="Docks &amp; night">
              <frames value="48"/>
              <loop value="True"/>
              <weight value="HEX_FLOAT:0x3F800000"/>
              <offset x="1.5" y="-2.0" z="3.25"/>
              <markers content="char_array">0 255</markers>
              <counts content="short_array">-32768 32767</counts>
              <indices content="int_array">-7 123456</indices>
              <positions content="float_array">0.25 -2.0</positions>
              <caption content="ascii">Docks &amp; night</caption>
            </Cutscene>
            """;
        byte[] bytes = RbfFile.FromXml(projection);
        Assert.True(bytes.AsSpan().StartsWith("RBF0"u8));
        var cutscene = XDocument.Parse(RbfFile.ToXml(bytes)).Root!;
        Assert.Equal("Docks & night", (string?)cutscene.Attribute("name"));
        Assert.Equal(48, (int?)cutscene.Element("frames")!.Attribute("value"));
        Assert.True((bool?)cutscene.Element("loop")!.Attribute("value"));
        Assert.Equal(1f, (float?)cutscene.Element("weight")!.Attribute("value"));
        Assert.Equal(-2f, (float?)cutscene.Element("offset")!.Attribute("y"));
        Assert.Equal(["0", "255"], Values("markers"));
        Assert.Equal(["-32768", "32767"], Values("counts"));
        Assert.Equal(["-7", "123456"], Values("indices"));
        Assert.Equal([0.25f, -2f], Values("positions").Select(value => float.Parse(value, System.Globalization.CultureInfo.InvariantCulture)));
        Assert.Equal("Docks & night", cutscene.Element("caption")!.Value.Trim());

        string[] Values(string name) => cutscene.Element(name)!.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
    }

    [Fact]
    public void RejectsLossyOrUnsupportedXmlImport()
    {
        Assert.Throws<InvalidDataException>(() => RbfFile.FromXml("<cut value='4294967295'/>"));
        Assert.Throws<OverflowException>(() => RbfFile.FromXml("<cut content='short_array'>32768</cut>"));
        Assert.Throws<InvalidDataException>(() => RbfFile.FromXml("<cut xmlns='urn:namespaced'/>"));
        Assert.Throws<InvalidDataException>(() => RbfFile.FromXml("<cut><child/>text</cut>"));
        Assert.Throws<InvalidDataException>(() => RbfFile.FromXml("<cut content='matrix34'>0 1 2</cut>"));
    }

    // GTA VI's variant: FB FF and a version after the magic, 64-bit integers and doubles, vector2_array data (the hair
    // colour database's curves); it reads but does not edit.
    [Fact]
    public void ReadsTheGta6VariantWithWideScalars()
    {
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        writer.Write("RBF0"u8);
        writer.Write((ushort)0xFFFB);
        writer.Write((ushort)1);
        WriteNamedId(0x0000, "Material");
        writer.Write(0u);
        writer.Write((ushort)0);
        WriteNamedId(0x1001, "Average");
        writer.Write(-5L);
        WriteNamedId(0x4002, "Thickness");
        writer.Write(0.001);
        WriteNamedId(0x5003, "Color0");
        writer.Write(0.25f);
        writer.Write(0.5f);
        writer.Write(1f);
        WriteNamedId(0x0004, "Curve");
        writer.Write(0u);
        writer.Write((ushort)1);
        WriteNamedId(0x6005, "content");
        WriteAnsi("vector2_array");
        writer.Write((ushort)0xFFFD);
        writer.Write(16);
        foreach (float value in (ReadOnlySpan<float>)[0, 0, 1, 0.5f])
            writer.Write(value);
        writer.Write((ushort)0xFFFF);
        writer.Write((ushort)0xFFFF);
        byte[] data = output.ToArray();

        var root = XDocument.Parse(RbfFile.ToXml(data)).Root!;
        Assert.Equal("Material", root.Name.LocalName);
        Assert.Equal(-5, (long?)root.Element("Average")!.Attribute("value"));
        Assert.Equal(0.001, (double?)root.Element("Thickness")!.Attribute("value"));
        Assert.Equal(0.5f, (float?)root.Element("Color0")!.Attribute("y"));
        Assert.Equal([0f, 0f, 1f, 0.5f], root.Element("Curve")!.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(value => float.Parse(value, System.Globalization.CultureInfo.InvariantCulture)));
        Assert.Throws<InvalidDataException>(() => RbfFile.EditXml(data, root.ToString()));

        void WriteNamedId(ushort id, string name)
        {
            writer.Write(id);
            WriteAnsi(name);
        }

        void WriteAnsi(string text)
        {
            var bytes = Encoding.ASCII.GetBytes(text);
            writer.Write((ushort)bytes.Length);
            writer.Write(bytes);
        }
    }

    static byte[] BuildCutscene(int frame, bool ready, string value, float position)
    {
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        writer.Write("RBF0"u8);
        WriteNamedId(0x0000, "Cutscene");
        writer.Write(0x12AB3400u);
        writer.Write((ushort)3);
        WriteNamedId(0x1001, "frame");
        writer.Write(frame);
        WriteNamedId(ready ? (ushort)0x2002 : (ushort)0x3002, "ready");
        WriteNamedId(0x6003, "value");
        WriteAnsi(value);
        WriteNamedId(0x0004, "position");
        writer.Write(0u);
        writer.Write((ushort)1);
        WriteNamedId(0x6005, "content");
        WriteAnsi("float_array");
        writer.Write((ushort)0xFFFD);
        writer.Write(8);
        writer.Write(0x30000001);
        writer.Write(position);
        writer.Write((ushort)0xFFFF);
        writer.Write((ushort)0xFFFF);
        return output.ToArray();

        void WriteNamedId(ushort id, string name)
        {
            writer.Write(id);
            WriteAnsi(name);
        }

        void WriteAnsi(string text)
        {
            var bytes = Encoding.ASCII.GetBytes(text);
            writer.Write((ushort)bytes.Length);
            writer.Write(bytes);
        }
    }
}
