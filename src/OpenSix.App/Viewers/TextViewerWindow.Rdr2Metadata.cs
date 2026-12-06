using OpenSix.App.Services;

namespace OpenSix.App.Viewers;

public partial class TextViewerWindow
{
    internal static TextViewerWindow CreateRdr2MetadataViewer(AppSettings settings, string name, byte[] original, byte[] xml)
    {
        var (decodedXml, xmlFormat) = DecodeText(xml);
        return new TextViewerWindow(settings, name, original, hex: false, isXml: true,
            contentKind: "Red Dead Redemption 2 metadata", displayText: decodedXml, textExportName: name + ".xml")
        {
            format = xmlFormat,
        };
    }
}
