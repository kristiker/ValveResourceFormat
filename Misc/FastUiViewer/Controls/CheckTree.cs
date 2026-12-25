using System.Collections.Frozen;

#if DEBUG
using FastUi.Automation;
#endif

namespace FastUi;

/// <summary>
/// Source 2 Viewer's tree of checkable items nested by their slash separated paths, with arrows that fold the items
/// below. Checking an item checks every item below it, and a group that is not one of the paths is checked while every
/// item below it is.
/// </summary>
internal sealed class CheckTree
{
    private const float Indent = 14;
    private const float ArrowSize = 10;

    /// <summary>Every node in display order, a parent before its children.</summary>
    private readonly string[] Paths;
    private readonly string[] Labels;
    private readonly int[] Depths;

    /// <summary>Index after the last node below each node.</summary>
    private readonly int[] SubtreeEnds;

    /// <summary>Index of each path given to the constructor among the nodes.</summary>
    private readonly int[] ItemNodes;
    private readonly bool[] IsItem;
    private readonly bool[] Checked;
    private readonly bool[] Expanded;

    /// <summary>Whether the top level nodes have arrows, which a lone top node holding all others does not.</summary>
    private readonly bool HasRootArrows;

    /// <summary>Node whose row the arrow keys moved the focus to, focused when it is next built; -1 for none.</summary>
    private int FocusTarget = -1;

    /// <param name="paths">Items, nested by the slashes in their paths.</param>
    /// <param name="isChecked">Whether an item starts checked.</param>
    /// <param name="foldGroups">Whether groups start folded, except a lone top node holding all others.</param>
    /// <param name="startsExpanded">Whether a group starts unfolded even when <paramref name="foldGroups"/> is set.</param>
    public CheckTree(IReadOnlyList<string> paths, Func<string, bool> isChecked, bool foldGroups, Func<string, bool>? startsExpanded = null)
    {
        var root = new TreeNode(string.Empty, -1);
        var byPath = new Dictionary<string, TreeNode>(StringComparer.OrdinalIgnoreCase);

        foreach (var path in paths)
        {
            var parent = root;
            var start = 0;

            while (true)
            {
                var slash = path.IndexOf('/', start);
                var prefix = slash < 0 ? path : path[..slash];

                if (!byPath.TryGetValue(prefix, out var node))
                {
                    node = new TreeNode(prefix, parent.Depth + 1);
                    byPath.Add(prefix, node);
                    parent.Children.Add(node);
                }

                parent = node;

                if (slash < 0)
                {
                    break;
                }

                start = slash + 1;
            }
        }

        var ordered = new List<TreeNode>(byPath.Count);
        Flatten(root, ordered);

        var count = ordered.Count;
        Paths = new string[count];
        Labels = new string[count];
        Depths = new int[count];
        SubtreeEnds = new int[count];
        IsItem = new bool[count];
        Checked = new bool[count];
        Expanded = new bool[count];

        var indices = new Dictionary<string, int>(count, StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < count; i++)
        {
            var node = ordered[i];
            Paths[i] = node.Path;
            Labels[i] = node.Path[(node.Path.LastIndexOf('/') + 1)..];
            Depths[i] = node.Depth;
            indices[node.Path] = i;
        }

        for (var i = 0; i < count; i++)
        {
            var end = i + 1;

            while (end < count && Depths[end] > Depths[i])
            {
                end++;
            }

            SubtreeEnds[i] = end;
        }

        ItemNodes = new int[paths.Count];

        for (var i = 0; i < paths.Count; i++)
        {
            var index = indices[paths[i]];
            ItemNodes[i] = index;
            IsItem[index] = true;
            Checked[index] = isChecked(paths[i]);
        }

        UpdateGroups();

        var loneRoot = root.Children.Count == 1;
        HasRootArrows = !loneRoot && root.Children.Exists(static node => node.Children.Count > 0);

        for (var i = 0; i < count; i++)
        {
            var isLoneRoot = loneRoot && Depths[i] == 0;
            Expanded[i] = !foldGroups || isLoneRoot || (startsExpanded?.Invoke(Paths[i]) ?? false);
        }
    }

    private sealed class TreeNode(string path, int depth)
    {
        public string Path { get; } = path;
        public int Depth { get; } = depth;
        public List<TreeNode> Children { get; } = [];
    }

    private static void Flatten(TreeNode node, List<TreeNode> ordered)
    {
        foreach (var child in node.Children)
        {
            ordered.Add(child);
            Flatten(child, ordered);
        }
    }

    /// <summary>Whether each item given to the constructor is checked, in the order given.</summary>
    public bool[] CheckedItems()
    {
        var items = new bool[ItemNodes.Length];

        for (var i = 0; i < items.Length; i++)
        {
            items[i] = Checked[ItemNodes[i]];
        }

        return items;
    }

    /// <summary>The paths of the checked items.</summary>
    public FrozenSet<string> CheckedPaths()
    {
        var paths = new List<string>();

        foreach (var index in ItemNodes)
        {
            if (Checked[index])
            {
                paths.Add(Paths[index]);
            }
        }

        return paths.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    }

#if DEBUG
    /// <summary>Every path of the tree, groups included, top to bottom.</summary>
    public ReadOnlySpan<string> AllPaths => Paths;

    public bool HasPath(string path) => Array.Exists(Paths, other => other.Equals(path, StringComparison.OrdinalIgnoreCase));

#endif
    /// <summary>Checks or unchecks an item and every item below it, as a click on it does.</summary>
    public void SetChecked(string path, bool value)
    {
        var index = Array.FindIndex(Paths, other => other.Equals(path, StringComparison.OrdinalIgnoreCase));

        if (index >= 0)
        {
            SetChecked(index, value);
        }
    }

    private void SetChecked(int index, bool value)
    {
        for (var i = index; i < SubtreeEnds[index]; i++)
        {
            Checked[i] = value;
        }

        UpdateGroups();
    }

    /// <summary>Checks each group that is not an item while every item below it is checked.</summary>
    private void UpdateGroups()
    {
        // Children come after their parent, so going backwards settles nested groups first
        for (var i = Paths.Length - 1; i >= 0; i--)
        {
            if (IsItem[i] || SubtreeEnds[i] == i + 1)
            {
                continue;
            }

            var all = true;

            for (var child = i + 1; child < SubtreeEnds[i]; child++)
            {
                all &= Checked[child];
            }

            Checked[i] = all;
        }
    }

    /// <summary>Builds the rows that are not folded away; returns true when a check changed.</summary>
    public bool Build(Ui ui)
    {
        var changed = false;
#if DEBUG
        if (ControlProbe.IsActive)
        {
            ControlProbe.Tree(this, ref changed);
        }
#endif

        // Rows sit closer than the section's other controls
        using var rows = ui.Node().ExpandWidth().FlowDir(Axis.Y).Gap(1).Enter();
        var i = 0;
        var previous = -1;

        while (i < Paths.Length)
        {
            using var id = ui.PushId(i);
            var hasChildren = SubtreeEnds[i] > i + 1;
            var hasArrowColumn = Depths[i] > 0 || HasRootArrows;
            var indent = Depths[i] * Indent;

            if (!HasRootArrows)
            {
                // Without root arrows the first level of arrows sits where the top level boxes are
                indent -= Indent;
            }

            using (ui.Node().ExpandWidth().PaddingLeft(MathF.Max(indent, 0)).AlignContentY(0.5f).Enter())
            {
                if (hasArrowColumn)
                {
                    var arrow = ui.Node(Indent, 18).AlignContent(0.5f);

                    if (hasChildren)
                    {
                        var icon = Expanded[i] ? "ChevronDown" : "ChevronRight";
                        arrow.Image(Sidebar.Icons.Get(icon, (int)ui.Px(ArrowSize)), arrow.OnHover() ? Theme.Contrast : Theme.ContrastSoft);

                        if (arrow.OnClick())
                        {
                            Expanded[i] = !Expanded[i];
                        }
                    }
                }

                var value = Checked[i];

                if (Sidebar.Checkbox(ui, Labels[i], ref value, out var row, compact: true))
                {
                    SetChecked(i, value);
                    changed = true;
                }

                if (i == FocusTarget)
                {
                    FocusTarget = -1;
                    ui.Focus(row);
                }
                else if (row.Focusable() && ui.KeysTaken)
                {
                    HandleKeys(ui, i, previous, hasArrowColumn && hasChildren);
                }
            }

            previous = i;
            i = Expanded[i] ? i + 1 : SubtreeEnds[i];
        }

        return changed;
    }

    /// <summary>
    /// Keys of the row the keyboard focused: Up and Down move to the row above or below, Left folds the row or goes to
    /// its parent, and Right unfolds it or goes to its first child.
    /// </summary>
    private void HandleKeys(Ui ui, int index, int previous, bool canFold)
    {
        var input = ui.Input;
        var next = Expanded[index] ? index + 1 : SubtreeEnds[index];
        var target = -1;

        if (input.Take(UiKey.Up))
        {
            target = previous;
        }
        else if (input.Take(UiKey.Down) && next < Paths.Length)
        {
            target = next;
        }
        else if (input.Take(UiKey.Left))
        {
            if (canFold && Expanded[index])
            {
                Expanded[index] = false;
            }
            else
            {
                target = ParentOf(index);
            }
        }
        else if (input.Take(UiKey.Right) && canFold)
        {
            if (Expanded[index])
            {
                target = index + 1;
            }
            else
            {
                Expanded[index] = true;
            }
        }

        if (target >= 0)
        {
            FocusTarget = target;
            ui.RequestFrame();
        }
    }

    /// <summary>Index of the node holding <paramref name="index"/>, or -1 for a top level node.</summary>
    private int ParentOf(int index)
    {
        for (var i = index - 1; i >= 0; i--)
        {
            if (Depths[i] < Depths[index])
            {
                return i;
            }
        }

        return -1;
    }
}
