using OpenSix.App.Services;

namespace OpenSix.App.Viewers;

public partial class TextViewerWindow
{
    /// <param name="contentKind">What the XML describes, e.g. "Grand Theft Auto VI facial identity" for a resource OpenSix
    /// describes as XML rather than one holding metadata.</param>
    internal static TextViewerWindow CreateGta6MetadataViewer(AppSettings settings, string name, byte[] original, byte[] xml,
        string contentKind = "Grand Theft Auto VI metadata")
    {
        var (decodedXml, xmlFormat) = DecodeText(xml);
        return new TextViewerWindow(settings, name, original, hex: false, isXml: true,
            contentKind: contentKind, displayText: decodedXml, textExportName: name + ".xml")
        {
            format = xmlFormat,
        };
    }

    /// <summary>A GTA VI text database (<c>.zldbmt</c>) as read-only "label = text" lines.</summary>
    internal static TextViewerWindow CreateGta6TextDatabaseViewer(AppSettings settings, string name, byte[] original, string text) =>
        new(settings, name, original, hex: false, contentKind: "Grand Theft Auto VI text database", displayText: text,
            textExportName: System.IO.Path.ChangeExtension(name, ".txt"));
}
