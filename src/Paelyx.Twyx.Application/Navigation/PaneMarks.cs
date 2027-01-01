using Paelyx.Twyx.Application.Navigation.Tree;
using Paelyx.Twyx.Application.Paths;

namespace Paelyx.Twyx.Application.Navigation;

internal sealed class PaneMarks
{
    private Dictionary<string, PaneMark> _byExactPath = new(StringComparer.Ordinal);
    private List<string> _order = [];
    private long _nextMarkId;

    public long LastId => _nextMarkId;
    public long Version { get; private set; }
    public int Count => _byExactPath.Count;
    public bool IsEmpty => _byExactPath.Count == 0;

    public bool Contains(string fullPath, bool isDirectory)
    {
        if (_byExactPath.Count == 0)
            return false;

        var normalized = PathComparison.Normalize(fullPath);
        return _byExactPath.TryGetValue(normalized, out var mark) && mark.IsDirectory == isDirectory;
    }

    public IReadOnlyList<PaneMark> Snapshot()
    {
        if (_order.Count == 0)
            return [];

        var result = new PaneMark[_order.Count];
        for (var i = 0; i < _order.Count; i++)
            result[i] = _byExactPath[_order[i]];
        return result;
    }

    public bool Toggle(string fullPath, bool isDirectory, out bool replaced)
    {
        replaced = false;
        var normalized = PathComparison.Normalize(fullPath);
        if (normalized.Length == 0)
            return false;

        if (_byExactPath.TryGetValue(normalized, out var existing))
        {
            if (existing.IsDirectory == isDirectory)
            {
                _byExactPath.Remove(normalized);
                _order.Remove(normalized);
                Version++;
                return true;
            }

            replaced = true;
        }
        else
            _order.Add(normalized);

        _byExactPath[normalized] = new PaneMark(++_nextMarkId, normalized, isDirectory);
        Version++;
        return true;
    }

    public bool AddRange(IEnumerable<(string FullPath, bool IsDirectory)> entries, out bool replaced)
    {
        replaced = false;
        var changed = false;
        foreach (var (fullPath, isDirectory) in entries)
        {
            var normalized = PathComparison.Normalize(fullPath);
            if (normalized.Length == 0)
                continue;

            if (_byExactPath.TryGetValue(normalized, out var existing))
            {
                if (existing.IsDirectory == isDirectory)
                    continue;

                replaced = true;
            }
            else
                _order.Add(normalized);

            _byExactPath[normalized] = new PaneMark(++_nextMarkId, normalized, isDirectory);
            changed = true;
        }

        if (changed)
            Version++;
        return changed;
    }

    public bool Clear()
    {
        if (_byExactPath.Count == 0)
            return false;

        _byExactPath.Clear();
        _order.Clear();
        Version++;
        return true;
    }

    public bool RemoveByIds(IReadOnlySet<long> markIds)
    {
        if (_byExactPath.Count == 0 || markIds.Count == 0)
            return false;

        var removed = _order.RemoveAll(path => markIds.Contains(_byExactPath[path].Id) && _byExactPath.Remove(path));
        if (removed > 0)
            Version++;
        return removed > 0;
    }

    internal static IReadOnlySet<string> BuildInvalidationKeys(IReadOnlySet<string> paths)
    {
        if (paths.Count == 0)
            return paths;

        foreach (var path in paths)
        {
            var normalized = PathComparison.Normalize(path);
            if (!ReferenceEquals(normalized, path) || !ReferenceEquals(PathComparison.NormalizeDriveKey(normalized), normalized))
                return BuildNormalizedKeys(paths);
        }

        return paths;
    }

    internal static HashSet<string> BuildNormalizedKeys(IEnumerable<string> paths)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in paths)
            keys.Add(PathComparison.NormalizeDriveKey(PathComparison.Normalize(path)));
        return keys;
    }

    public bool RemoveInvalidatedSubtrees(IReadOnlySet<string> normalizedKeys, long lastId)
    {
        if (_byExactPath.Count == 0 || normalizedKeys.Count == 0)
            return false;

        var removed = _order.RemoveAll(path =>
        {
            if (_byExactPath[path].Id > lastId)
                return false;

            for (var current = PathComparison.NormalizeDriveKey(path);
                 current is not null;
                 current = PathComparison.GetParentPath(current))
            {
                if (normalizedKeys.Contains(current))
                    return _byExactPath.Remove(path);
            }

            return false;
        });

        if (removed > 0)
            Version++;
        return removed > 0;
    }

    public bool ApplyPathRewrites(PathRewriteIndex index, string root, long lastId)
    {
        if (IsEmpty)
            return false;

        root = PathComparison.Normalize(root);
        var changed = false;
        var updated = new Dictionary<string, PaneMark>(Count, StringComparer.Ordinal);
        var order = new List<string>(Count);
        foreach (var path in _order)
        {
            var mark = _byExactPath[path];
            if (mark.Id > lastId)
            {
                // A redirected pane can no longer own a fresh mark under its previous root.
                if (!PathComparison.IsExactSameOrDescendant(path, root))
                {
                    changed = true;
                    continue;
                }
            }
            else if (index.TryRewrite(path, out var rewritten))
            {
                changed = true;
                if (rewritten == root || !PathComparison.IsExactSameOrDescendant(rewritten, root))
                    continue;

                // A mark placed on the destination after the operation began takes precedence.
                if (_byExactPath.TryGetValue(rewritten, out var existing) && existing.Id > lastId)
                    continue;

                mark = mark with { NormalizedPath = rewritten };
            }

            if (updated.TryAdd(mark.NormalizedPath, mark))
                order.Add(mark.NormalizedPath);
        }

        if (!changed)
            return false;

        _byExactPath = updated;
        _order = order;
        Version++;
        return true;
    }

    public bool ReconcileDirectory(string parentPath, DirectoryListing? oldListing, DirectoryListing newListing)
    {
        if (_byExactPath.Count == 0 || newListing.Error is not null)
            return false;

        var normParent = PathComparison.Normalize(parentPath);
        if (normParent.Length == 0)
            return false;

        // Collect all marks strictly inside parentPath (direct children and deeper descendants).
        List<(PaneMark Mark, string ChildName, bool IsDirectChild, string Remainder)>? affected = null;
        for (var i = 0; i < _order.Count; i++)
        {
            var path = _order[i];
            if (!TrySplitUnderParent(path, normParent, out var childName, out var remainder))
                continue;

            affected ??= [];
            affected.Add((_byExactPath[path], childName, remainder.Length == 0, remainder));
        }

        if (affected is null)
            return false;

        // Index only the child names referenced by marks, matching BranchReconciler.ReattachChildren rules.
        var exact = new Dictionary<string, int>(StringComparer.Ordinal);
        var folded = new Dictionary<string, (int PreviousCount, int? Index)>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in affected)
        {
            exact[item.ChildName] = -1;
            folded[item.ChildName] = default;
        }

        if (oldListing is { Error: null })
        {
            foreach (var entry in oldListing.Entries)
            {
                if (folded.TryGetValue(entry.Name, out var seen))
                    folded[entry.Name] = (seen.PreviousCount + 1, null);
            }
        }

        var newEntries = newListing.Entries;
        for (var i = 0; i < newEntries.Length; i++)
        {
            var name = newEntries[i].Name;
            if (exact.ContainsKey(name))
                exact[name] = i;
            if (folded.TryGetValue(name, out var seen))
                folded[name] = (seen.PreviousCount, seen.PreviousCount == 1 && seen.Index is null ? i : -1);
        }

        // Prevent a disappearing mark from folding onto a surviving case variant that is already matched exactly by another mark.
        var exactMatchedEntryIndices = new HashSet<int>();
        foreach (var item in affected)
        {
            if (exact[item.ChildName] is >= 0 and int idx)
                exactMatchedEntryIndices.Add(idx);
        }

        var changed = false;
        var rewrites = new List<(string OldPath, PaneMark UpdatedMark)>();
        var removals = new HashSet<string>(StringComparer.Ordinal);

        foreach (var item in affected)
        {
            var matchedIndex = exact[item.ChildName];
            if (matchedIndex < 0)
            {
                var candidate = folded[item.ChildName].Index ?? -1;
                if (candidate >= 0 && !exactMatchedEntryIndices.Contains(candidate))
                    matchedIndex = candidate;
            }

            if (matchedIndex < 0)
            {
                removals.Add(item.Mark.NormalizedPath);
                changed = true;
                continue;
            }

            var entry = newEntries[matchedIndex];
            var expectedIsDirectory = item.IsDirectChild ? item.Mark.IsDirectory : true;
            if (entry.IsDirectory != expectedIsDirectory)
            {
                removals.Add(item.Mark.NormalizedPath);
                changed = true;
                continue;
            }

            if (!string.Equals(entry.Name, item.ChildName, StringComparison.Ordinal))
            {
                var newChildPath = Path.Combine(normParent, entry.Name);
                var newFullPath = item.IsDirectChild
                    ? PathComparison.Normalize(newChildPath)
                    : PathComparison.Normalize(newChildPath + item.Remainder);
                rewrites.Add((item.Mark.NormalizedPath, item.Mark with { NormalizedPath = newFullPath }));
                changed = true;
            }
        }

        if (!changed)
            return false;

        if (removals.Count > 0)
            _order.RemoveAll(path => removals.Contains(path) && _byExactPath.Remove(path));

        if (rewrites.Count > 0)
        {
            var rewriteMap = new Dictionary<string, PaneMark>(rewrites.Count, StringComparer.Ordinal);
            foreach (var (oldPath, updated) in rewrites)
                rewriteMap[oldPath] = updated;

            var nextOrder = new List<string>(_order.Count);
            var nextMap = new Dictionary<string, PaneMark>(_byExactPath.Count, StringComparer.Ordinal);
            foreach (var path in _order)
            {
                var mark = rewriteMap.TryGetValue(path, out var updated) ? updated : _byExactPath[path];
                if (nextMap.TryAdd(mark.NormalizedPath, mark))
                    nextOrder.Add(mark.NormalizedPath);
            }

            _byExactPath = nextMap;
            _order = nextOrder;
        }

        Version++;
        return true;
    }

    public ((long Id, string Name)[] VisibleMarks, IReadOnlySet<long>? HiddenIds) PartitionTreeMarks(DirectoryTree? tree)
    {
        if (_byExactPath.Count == 0)
            return ([], null);

        if (tree is not null && !tree.HasExpandedBranches)
            return PartitionFlatTreeMarks(tree.Root);

        var hiddenIds = new HashSet<long>(Count);
        var byParent = new Dictionary<string, Dictionary<string, PaneMark>>(StringComparer.Ordinal);
        foreach (var mark in _byExactPath.Values)
        {
            hiddenIds.Add(mark.Id);
            if (PathComparison.GetParentPath(mark.NormalizedPath) is not { Length: > 0 } parent)
                continue;

            if (!byParent.TryGetValue(parent, out var children))
                byParent[parent] = children = new(StringComparer.Ordinal);
            children.Add(mark.Name, mark);
        }

        if (tree is null || byParent.Count == 0)
        {
            hiddenIds.TrimExcess();
            return ([], hiddenIds);
        }

        var visibleMarks = new List<(long Id, string Name)>();
        var pending = new Stack<BranchNode>();
        pending.Push(tree.Root);

        while (pending.TryPop(out var node))
        {
            if (!node.IsAttached)
                continue;

            var normNodePath = PathComparison.Normalize(node.Path);
            if (node.Listing is { Error: null } listing && byParent.TryGetValue(normNodePath, out var marks))
            {
                var remaining = marks.Count;
                foreach (var entry in listing.Entries)
                {
                    if (!marks.TryGetValue(entry.Name, out var mark) || mark.IsDirectory != entry.IsDirectory)
                        continue;

                    hiddenIds.Remove(mark.Id);
                    visibleMarks.Add((mark.Id, entry.Name));
                    if (--remaining == 0)
                        break;
                }

                if (hiddenIds.Count == 0)
                    return ([.. visibleMarks], null);
            }

            foreach (var child in node.Children)
            {
                if (child.State == BranchState.Expanded)
                    pending.Push(child);
            }
        }

        hiddenIds.TrimExcess();
        return ([.. visibleMarks], hiddenIds);
    }

    private ((long Id, string Name)[] VisibleMarks, IReadOnlySet<long>? HiddenIds) PartitionFlatTreeMarks(BranchNode root)
    {
        var hiddenIds = new HashSet<long>(Count);
        if (!root.IsAttached || root.Listing is not { Error: null } listing)
        {
            foreach (var mark in _byExactPath.Values)
                hiddenIds.Add(mark.Id);
            return ([], hiddenIds);
        }

        var normRoot = PathComparison.Normalize(root.Path);
        Dictionary<string, PaneMark>? directChildren = null;

        foreach (var mark in _byExactPath.Values)
        {
            hiddenIds.Add(mark.Id);
            if (!IsDirectChild(mark.NormalizedPath, normRoot))
                continue;

            directChildren ??= new Dictionary<string, PaneMark>(StringComparer.Ordinal);
            directChildren[mark.Name] = mark;
        }

        if (directChildren is null)
            return ([], hiddenIds);

        var visibleMarks = new List<(long Id, string Name)>(directChildren.Count);
        var remaining = directChildren.Count;
        foreach (var entry in listing.Entries)
        {
            if (!directChildren.TryGetValue(entry.Name, out var mark) || mark.IsDirectory != entry.IsDirectory)
                continue;

            hiddenIds.Remove(mark.Id);
            visibleMarks.Add((mark.Id, entry.Name));
            if (--remaining == 0)
                break;
        }

        if (hiddenIds.Count == 0)
            return ([.. visibleMarks], null);

        if (hiddenIds.Count < Count / 2)
            hiddenIds.TrimExcess();

        return ([.. visibleMarks], hiddenIds);
    }

    private static bool IsDirectChild(string normalizedPath, string normalizedParent)
    {
        if (normalizedPath.Length <= normalizedParent.Length ||
            !normalizedPath.StartsWith(normalizedParent, StringComparison.Ordinal))
        {
            return false;
        }

        int start;
        if (normalizedParent.EndsWith('\\'))
            start = normalizedParent.Length;
        else if (normalizedPath[normalizedParent.Length] == '\\')
            start = normalizedParent.Length + 1;
        else
            return false;

        return start < normalizedPath.Length && normalizedPath.IndexOf('\\', start) < 0;
    }

    private static bool TrySplitUnderParent(string normalizedPath, string normalizedParent, out string childName, out string remainder)
    {
        childName = "";
        remainder = "";

        if (normalizedPath.Length <= normalizedParent.Length ||
            !normalizedPath.StartsWith(normalizedParent, StringComparison.Ordinal))
        {
            return false;
        }

        int start;
        if (normalizedParent.EndsWith('\\'))
        {
            start = normalizedParent.Length;
        }
        else if (normalizedPath[normalizedParent.Length] == '\\')
        {
            start = normalizedParent.Length + 1;
        }
        else
        {
            return false;
        }

        if (start >= normalizedPath.Length)
            return false;

        var slash = normalizedPath.IndexOf('\\', start);
        if (slash < 0)
        {
            childName = normalizedPath[start..];
            remainder = "";
        }
        else
        {
            childName = normalizedPath[start..slash];
            remainder = normalizedPath[slash..];
        }

        return childName.Length > 0;
    }
}
