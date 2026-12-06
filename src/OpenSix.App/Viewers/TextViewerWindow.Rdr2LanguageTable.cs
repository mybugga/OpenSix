using OpenSix.App.Services;

namespace OpenSix.App.Viewers;

public partial class TextViewerWindow
{
    /// <summary>
    /// The text editor for an RDR2 language table: OpenIV's "label = text" view, rebuilt into the table when saved.
    /// </summary>
    internal static TextViewerWindow CreateRdr2LanguageTableEditor(AppSettings settings, string name, byte[] original, string text,
        Func<string, byte[]> encode, Func<byte[], string?> write, Func<bool> canEdit) =>
        new(settings, name, original, text, encode, write, canEdit);

    TextViewerWindow(AppSettings settings, string name, byte[] original, string text, Func<string, byte[]> encode,
        Func<byte[], string?> write, Func<bool> canEdit)
        : this(settings, name, original, hex: false, contentKind: "Red Dead Redemption 2 language table", displayText: text,
            textExportName: System.IO.Path.ChangeExtension(name, ".txt"))
    {
        this.canEdit = canEdit;
        encodeProjectedFile = encode;
        saveBack = write;
        UpdateEditing();
    }
}
