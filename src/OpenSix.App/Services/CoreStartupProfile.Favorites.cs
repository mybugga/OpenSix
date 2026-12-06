using System.Collections.ObjectModel;
using System.IO;
using System.Xml;
using System.Xml.Linq;

namespace OpenSix.App.Services;

internal sealed partial class CoreStartupProfile
{
    void ImportFavorites(AppSettings settings)
    {
        if (settings.ImportedCoreFavorites)
            return;
        string path = Path.Combine(sourceDirectory, "Favorites.xml");
        if (!File.Exists(path))
            return;
        try
        {
            using var input = File.OpenRead(path);
            using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
            if (XDocument.Load(reader).Root is not { } favorites || favorites.Name != "favorites")
                return;
            foreach (var favorite in ReadFavorites(favorites))
                settings.Favorites.Add(favorite);
            settings.ImportedCoreFavorites = true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or XmlException)
        {
        }
    }

    static ObservableCollection<Favorite> ReadFavorites(XElement parent)
    {
        var result = new ObservableCollection<Favorite>();
        foreach (var entry in parent.Elements())
        {
            string? name = entry.Attribute("name")?.Value;
            if (string.IsNullOrWhiteSpace(name))
                continue;
            if (entry.Name == "folder")
            {
                result.Add(new Favorite { Name = name, Children = ReadFavorites(entry) });
            }
            else if (entry.Name == "item" && ReadFavoriteLocation(entry) is { } location)
            {
                result.Add(new Favorite { Name = name, Path = location, Filter = entry.Element("filter")?.Value ?? "" });
            }
        }
        return result;
    }

    static string? ReadFavoriteLocation(XElement entry)
    {
        string? archive = entry.Element("archive")?.Value.Trim();
        if (string.IsNullOrEmpty(archive) || !Path.IsPathFullyQualified(archive))
            return null;
        string? item = entry.Element("locationItem")?.Value.Trim().TrimStart('\\', '/');
        if (Path.IsPathRooted(item))
            return null;
        try
        {
            return Path.GetFullPath(Path.Combine(archive, item ?? ""));
        }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException)
        {
            return null;
        }
    }
}
