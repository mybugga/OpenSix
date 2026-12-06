using System.IO;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.Core.Formats.GtaIv;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    bool TryOpenIvTextTable(BrowserNode node)
    {
        if (!node.Name.EndsWith(".gxt", StringComparison.OrdinalIgnoreCase))
            return false;
        try
        {
            if (ReadBytes(node) is { } bytes)
            {
                var session = LegacySessionFor(node);
                new Viewers.GxtViewerWindow(node.Name, ReadLegacyTextTable(node.Name, bytes, session), session?.TextNames)
                    { Owner = Application.Current.MainWindow }.Show();
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException)
        {
            StatusMessage = $"Can't open {node.Name}: {e.Message}";
        }
        return true;
    }

    bool TryPreviewIvTextTable(BrowserNode node)
    {
        if (!node.Name.EndsWith(".gxt", StringComparison.OrdinalIgnoreCase) || node.Size is not <= 256 * 1024 ||
            ReadBytes(node) is not { } bytes)
            return false;
        using var output = new StringWriter();
        var session = LegacySessionFor(node);
        ReadLegacyTextTable(node.Name, bytes, session).WriteText(output, session?.TextNames);
        string text = output.ToString();
        PreviewText = text[..Math.Min(8192, text.Length)];
        return true;
    }

    static GxtFile ReadLegacyTextTable(string name, byte[] bytes, LegacyArchiveSession? session) => GxtFile.Load(bytes,
        session?.Kind != GameKind.MaxPayne3 && name.Equals("russian.gxt", StringComparison.OrdinalIgnoreCase));

    static void WriteLegacyOxt(string path, GxtFile table, IReadOnlyDictionary<uint, string>? names) =>
        WriteContentFile(path, output =>
        {
            using var writer = new StreamWriter(output, OxtEncoding, leaveOpen: true);
            table.WriteOxt(writer, names);
        });
}
