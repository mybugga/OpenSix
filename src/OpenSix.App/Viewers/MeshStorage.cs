using System.Reflection;
using System.Windows.Media.Media3D;

namespace OpenSix.App.Viewers;

/// <summary>
/// The arrays behind WPF's vertex collections, so that skinning can write a pose straight into a collection that is not
/// on display: setting a ped's hundred thousand vertices one by one through the indexer costs several milliseconds a frame,
/// all of it on the interface thread. WPF keeps the items in a private <c>FrugalStructList</c>, which holds an array once
/// it has more than six. When its internals are not as expected, <see cref="Of(Point3DCollection)"/> returns null and the
/// caller sets the items through the indexer.
/// </summary>
static class MeshStorage
{
    const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;
    static readonly Func<object, Array?>? points = Reader(typeof(Point3DCollection));
    static readonly Func<object, Array?>? vectors = Reader(typeof(Vector3DCollection));

    /// <summary>The collection's own array, at least as long as it, or null.</summary>
    public static Point3D[]? Of(Point3DCollection collection) =>
        points?.Invoke(collection) is Point3D[] array && array.Length >= collection.Count ? array : null;

    /// <summary>The collection's own array, at least as long as it, or null.</summary>
    public static Vector3D[]? Of(Vector3DCollection collection) =>
        vectors?.Invoke(collection) is Vector3D[] array && array.Length >= collection.Count ? array : null;

    static Func<object, Array?>? Reader(Type collectionType)
    {
        try
        {
            if (collectionType.GetField("_collection", Fields) is not { } list ||
                list.FieldType.GetField("_listStore", Fields) is not { } store)
                return null;
            return collection =>
            {
                // Lists of up to six items keep them in fields rather than an array.
                var items = store.GetValue(list.GetValue(collection));
                return items?.GetType().GetField("_entries", Fields)?.GetValue(items) as Array;
            };
        }
        catch (Exception error) when (error is MemberAccessException or TypeLoadException or NotSupportedException)
        {
            return null;
        }
    }
}
