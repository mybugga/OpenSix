using System.Text;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.GtaIv;

public sealed partial class WadFile
{
    Dictionary<WadAnimation, int>? cutsceneClipOrder;

    internal int CompareCutsceneClipOrder(WadAnimation first, WadAnimation second)
    {
        var order = LazyInitializer.EnsureInitialized(ref cutsceneClipOrder, BuildCutsceneClipOrder);
        return order[first].CompareTo(order[second]);
    }

    Dictionary<WadAnimation, int> BuildCutsceneClipOrder()
    {
        // OpenIV registers WAD names in disk order, groups _uv_ shader clips under their parent name,
        // and updates model and bone channels in the resulting Delphi dictionary's bucket order.
        var groups = Animations.GroupBy(animation =>
        {
            string name = animation.HasStoredName ? animation.Name : "";
            int suffix = name.IndexOf("_uv_", StringComparison.Ordinal);
            return suffix < 0 ? name : name[..suffix];
        }, StringComparer.Ordinal).ToArray();
        var hashes = groups.Select(group => DelphiDictionaryOrder.HashLittle(Encoding.Unicode.GetBytes(group.Key))).ToArray();
        var order = DelphiDictionaryOrder.For(hashes);
        var clips = new Dictionary<WadAnimation, int>(Animations.Count, ReferenceEqualityComparer.Instance);
        for (int rank = 0; rank < order.Length; rank++)
            foreach (var animation in groups[order[rank]])
                clips.Add(animation, rank);
        return clips;
    }
}
