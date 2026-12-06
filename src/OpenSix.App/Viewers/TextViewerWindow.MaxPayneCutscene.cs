using OpenSix.App.Services;
using OpenSix.Core.Formats.Meta;

namespace OpenSix.App.Viewers;

public partial class TextViewerWindow
{
    internal static TextViewerWindow CreateMaxPayneCutsceneViewer(AppSettings settings, string name, byte[] original, string xml,
        Func<byte[], string?> write, Func<bool> canEdit) => new(settings, name, original, xml, write, canEdit);

    TextViewerWindow(AppSettings settings, string name, byte[] original, string xml, Func<byte[], string?> write, Func<bool> canEdit)
        : this(settings, name, original, hex: false, isXml: true, contentKind: "Max Payne 3 cutscene XML", displayText: xml,
            textExportName: name + ".xml")
    {
        format = new TextFormat(MetaXmlWriter.Utf8WithBom, MetaXmlWriter.Utf8WithBom.GetPreamble(), "\r\n");
        this.canEdit = canEdit;
        byte[] savedSource = original;
        encodeProjectedFile = edited => RbfFile.EditXml(savedSource, edited);
        saveBack = encoded =>
        {
            string? error = write(encoded);
            if (error == null)
                savedSource = encoded;
            return error;
        };
        UpdateEditing();
    }
}
