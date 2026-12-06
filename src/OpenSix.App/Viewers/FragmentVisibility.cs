using OpenSix.App.Infrastructure;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App.Viewers;

sealed class FragmentVisibility
{
    internal sealed class Node(string title, bool canToggle = true) : ObservableObject
    {
        bool isShown = true;
        public string Title { get; } = title;
        public bool CanToggle { get; } = canToggle;
        public bool InitiallyExpanded => Children.Count > 0;
        public List<Node> Children { get; } = [];
        public Node? Parent { get; private set; }
        public bool IsShown { get => isShown; set => Set(ref isShown, value); }

        internal void Add(Node child)
        {
            child.Parent = this;
            Children.Add(child);
        }
    }

    readonly Node[] bones = [];
    readonly Node main;
    readonly bool separateMain;
    readonly List<Node> roots = [];
    readonly List<Node> choices = [];
    readonly Dictionary<DrawablePart, Node> partNodes = new(ReferenceEqualityComparer.Instance);

    public FragmentVisibility(Drawable drawable, IEnumerable<DrawablePart>? physicsParts = null,
        IReadOnlyList<DrawableFragmentGroup>? physicsGroups = null, bool separateMain = false)
    {
        var skeleton = drawable.Skeleton?.Bones;
        var parts = (physicsParts ?? drawable.Parts.Concat(drawable.DamagedParts)).ToArray();
        if (skeleton is { Count: > 0 } && skeleton[0].Name is "chassis" or "bodyshell")
        {
            bones = skeleton.Select((bone, index) => new Node(PartName(bone.Name, "Bone", index))).ToArray();
            this.separateMain = separateMain;
            main = separateMain ? new Node("Main geometry") : bones[0];
            if (separateMain)
            {
                roots.Add(main);
                choices.Add(main);
            }
            choices.AddRange(bones);
            for (int i = 0; i < bones.Length; i++)
            {
                int parent = skeleton[i].Parent;
                if ((uint)parent < (uint)i || separateMain &&
                    (uint)parent < (uint)bones.Length && CanAttach(bones[i], bones[parent]))
                    bones[parent].Add(bones[i]);
                else if (separateMain)
                    main.Add(bones[i]);
                else
                    roots.Add(bones[i]);
            }
            var unbound = new Dictionary<int, Node>();
            for (int i = 0; i < parts.Length; i++)
            {
                var part = parts[i];
                if ((uint)part.BoneIndex < (uint)bones.Length)
                    partNodes.Add(part, bones[part.BoneIndex]);
                else if (separateMain)
                    AddPart(part, i, null, unbound);
                else
                    partNodes.Add(part, main);
            }
            return;
        }

        main = new Node("Main geometry");
        roots.Add(main);
        choices.Add(main);
        var groups = physicsGroups ?? drawable.FragmentGroups;
        var groupRows = groups.Select((group, index) =>
            new Node(PartName(group.Name, "Group", index), canToggle: false)).ToArray();
        for (int i = 0; i < groupRows.Length; i++)
        {
            int parent = groups[i].ParentIndex;
            var row = groupRows[i];
            if ((uint)parent < (uint)groupRows.Length && CanAttach(row, groupRows[parent]))
                groupRows[parent].Add(row);
            else
                roots.Add(row);
        }
        var byChildIndex = new Dictionary<int, Node>();
        for (int i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            AddPart(part, i, (uint)part.GroupIndex < (uint)groupRows.Length ? groupRows[part.GroupIndex] : null, byChildIndex);
        }
        roots.RemoveAll(IsEmptyGroup);
    }

    void AddPart(DrawablePart part, int index, Node? group, Dictionary<int, Node> byChildIndex)
    {
        if (part.SourceIndex >= 0 && byChildIndex.TryGetValue(part.SourceIndex, out var existing))
        {
            partNodes.Add(part, existing);
            return;
        }
        var row = new Node(PartName(part.BoneName, "Part", part.SourceIndex >= 0 ? part.SourceIndex : index));
        if (group == null)
            roots.Add(row);
        else
            group.Add(row);
        choices.Add(row);
        partNodes.Add(part, row);
        if (part.SourceIndex >= 0)
            byChildIndex.Add(part.SourceIndex, row);
    }

    public IReadOnlyList<Node> Roots => roots;
    public bool UsesBones => bones.Length > 0;
    public bool MainUsesSeparateToggle => separateMain;
    public bool MainIsShown { get => main.IsShown; set => main.IsShown = value; }
    public bool HideDescendants { get; set; }

    internal void AddStandalonePart(DrawablePart part, Node row)
    {
        roots.Add(row);
        choices.Add(row);
        partNodes.Add(part, row);
    }

    public bool Includes(DrawableGeometry geometry)
    {
        if (separateMain && !main.IsShown)
            return false;
        if (UsesBones && geometry.RigidBoneIndex == null && geometry.HasBoneVisibility)
            return true;
        return Includes(geometry.RigidBoneIndex is int index && (uint)index < (uint)bones.Length ? bones[index] : main);
    }

    public bool Includes(DrawablePart part) => Includes(partNodes[part]);

    public bool[] GetBoneVisibility()
    {
        var visible = bones.Select(Includes).ToArray();
        return visible.All(shown => shown) ? [] : visible;
    }

    public void SetAll(bool shown)
    {
        foreach (var item in choices)
            item.IsShown = shown;
    }

    bool Includes(Node row)
    {
        if (!row.IsShown)
            return false;
        if (UsesBones && HideDescendants)
            for (var parent = row.Parent; parent != null && (!separateMain || parent != main); parent = parent.Parent)
                if (!parent.IsShown)
                    return false;
        return true;
    }

    static bool CanAttach(Node row, Node parent)
    {
        for (Node? ancestor = parent; ancestor != null; ancestor = ancestor.Parent)
            if (ReferenceEquals(ancestor, row))
                return false;
        return true;
    }

    static bool IsEmptyGroup(Node row)
    {
        row.Children.RemoveAll(IsEmptyGroup);
        return !row.CanToggle && row.Children.Count == 0;
    }

    static string PartName(string name, string type, int index) => string.IsNullOrWhiteSpace(name) ? $"{type} {index + 1}" : name;
}
