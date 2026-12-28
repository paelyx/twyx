using Paelyx.Twyx.Application.Navigation.Tree;
using Paelyx.Twyx.Application.Paths;

namespace Paelyx.Twyx.Application.Navigation;

internal sealed class PaneMarks
{
    private readonly Dictionary<string, PaneMark> _byExactPath = new(StringComparer.Ordinal);
    private readonly List<string> _order = [];
    private long _nextMarkId;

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

    public bool ContainsExact(string normalizedPath) =>
        _byExactPath.ContainsKey(normalizedPath);

    public IReadOnlyList<PaneMark> Snapshot()
    {
        if (_order.Count == 0)
            return [];

        var result = new PaneMark[_order.Count];
        for (var i = 0; i < _order.Count; i++)
            result[i] = _byExactPath[_order[i]];
        return result;
    }

    public bool Toggle(string fullPath, bool isDirectory)
    {
        var normalized = PathComparison.Normalize(fullPath);
        if (normalized.Length == 0)
            return false;

        if (_byExactPath.Remove(normalized))
        {
            _order.Remove(normalized);
            Version++;
            return true;
        }

        var mark = new PaneMark(++_nextMarkId, normalized, isDirectory);
        _byExactPath[normalized] = mark;
        _order.Add(normalized);
        Version++;
        return true;
    }

    public bool Add(string fullPath, bool isDirectory)
    {
        var normalized = PathComparison.Normalize(fullPath);
        if (normalized.Length == 0)
            return false;

        if (_byExactPath.TryGetValue(normalized, out var existing))
        {
            if (existing.IsDirectory == isDirectory)
                return false;

            _byExactPath[normalized] = new PaneMark(++_nextMarkId, normalized, isDirectory);
            Version++;
            return true;
        }

        _byExactPath[normalized] = new PaneMark(++_nextMarkId, normalized, isDirectory);
        _order.Add(normalized);
        Version++;
        return true;
    }

    public bool AddRange(IEnumerable<(string FullPath, bool IsDirectory)> entries)
    {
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

                _byExactPath[normalized] = new PaneMark(++_nextMarkId, normalized, isDirectory);
                changed = true;
                continue;
            }

            _byExactPath[normalized] = new PaneMark(++_nextMarkId, normalized, isDirectory);
            _order.Add(normalized);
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

        var removed = false;
        for (var i = _order.Count - 1; i >= 0; i--)
        {
            var path = _order[i];
            if (_byExactPath.TryGetValue(path, out var mark) && markIds.Contains(mark.Id))
            {
                _byExactPath.Remove(path);
                _order.RemoveAt(i);
                removed = true;
            }
        }

        if (removed)
            Version++;
        return removed;
    }

    public bool RemoveConfirmedDeletedSubtrees(IReadOnlyCollection<string> deletedPaths)
    {
        if (_byExactPath.Count == 0 || deletedPaths.Count == 0)
            return false;

        var normalizedDeleted = new List<string>(deletedPaths.Count);
        foreach (var path in deletedPaths)
        {
            var norm = PathComparison.Normalize(path);
            if (norm.Length > 0)
                normalizedDeleted.Add(norm);
        }

        if (normalizedDeleted.Count == 0)
            return false;

        var removed = false;
        for (var i = _order.Count - 1; i >= 0; i--)
        {
            var path = _order[i];
            foreach (var deleted in normalizedDeleted)
            {
                if (IsExactSameOrDescendant(path, deleted))
                {
                    _byExactPath.Remove(path);
                    _order.RemoveAt(i);
                    removed = true;
                    break;
                }
            }
        }

        if (removed)
            Version++;
        return removed;
    }

    public bool ApplyPathRename(PathRename rename)
    {
        if (_byExactPath.Count == 0)
            return false;

        var changed = false;
        var updatedOrder = new List<string>(_order.Count);
        var updatedMap = new Dictionary<string, PaneMark>(_byExactPath.Count, StringComparer.Ordinal);

        foreach (var path in _order)
        {
            var mark = _byExactPath[path];
            if (PathComparison.TryRewritePrefix(mark.NormalizedPath, rename.OldPath, rename.NewPath, out var rewritten))
            {
                var normalized = PathComparison.Normalize(rewritten);
                if (!string.Equals(normalized, mark.NormalizedPath, StringComparison.Ordinal))
                    changed = true;

                if (updatedMap.TryAdd(normalized, mark with { NormalizedPath = normalized }))
                    updatedOrder.Add(normalized);
                else
                    changed = true;
            }
            else if (updatedMap.TryAdd(mark.NormalizedPath, mark))
            {
                updatedOrder.Add(mark.NormalizedPath);
            }
        }

        if (!changed)
            return false;

        _byExactPath.Clear();
        _order.Clear();
        foreach (var path in updatedOrder)
        {
            _byExactPath[path] = updatedMap[path];
            _order.Add(path);
        }

        Version++;
        return true;
    }

    public bool RewriteRootCasing(string oldRoot, string newRoot)
    {
        if (_byExactPath.Count == 0)
            return false;

        var normOld = PathComparison.Normalize(oldRoot);
        var normNew = PathComparison.Normalize(newRoot);
        if (normOld.Length == 0 || normNew.Length == 0 ||
            string.Equals(normOld, normNew, StringComparison.Ordinal) ||
            !string.Equals(normOld, normNew, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var changed = false;
        var updatedOrder = new List<string>(_order.Count);
        var updatedMap = new Dictionary<string, PaneMark>(_byExactPath.Count, StringComparer.Ordinal);

        foreach (var path in _order)
        {
            var mark = _byExactPath[path];
            if (PathComparison.IsSameOrDescendant(mark.NormalizedPath, normOld))
            {
                var suffix = mark.NormalizedPath[normOld.Length..];
                var rewritten = PathComparison.Normalize(normNew + suffix);
                if (!string.Equals(rewritten, mark.NormalizedPath, StringComparison.Ordinal))
                    changed = true;
                if (updatedMap.TryAdd(rewritten, mark with { NormalizedPath = rewritten }))
                    updatedOrder.Add(rewritten);
            }
            else if (updatedMap.TryAdd(mark.NormalizedPath, mark))
            {
                updatedOrder.Add(mark.NormalizedPath);
            }
        }

        if (!changed)
            return false;

        _byExactPath.Clear();
        _order.Clear();
        foreach (var path in updatedOrder)
        {
            _byExactPath[path] = updatedMap[path];
            _order.Add(path);
        }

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
        List<(int OrderIndex, PaneMark Mark, string ChildName, bool IsDirectChild, string Remainder)>? affected = null;
        for (var i = 0; i < _order.Count; i++)
        {
            var path = _order[i];
            if (!TrySplitUnderParent(path, normParent, out var childName, out var remainder))
                continue;

            affected ??= [];
            affected.Add((i, _byExactPath[path], childName, remainder.Length == 0, remainder));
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
                folded[name] = (seen.PreviousCount, seen.PreviousCount <= 1 && seen.Index is null ? i : -1);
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
        {
            for (var i = _order.Count - 1; i >= 0; i--)
            {
                if (removals.Contains(_order[i]))
                {
                    _byExactPath.Remove(_order[i]);
                    _order.RemoveAt(i);
                }
            }
        }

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

            _byExactPath.Clear();
            _order.Clear();
            foreach (var path in nextOrder)
            {
                _byExactPath[path] = nextMap[path];
                _order.Add(path);
            }
        }

        Version++;
        return true;
    }

    public int CountHiddenInTree(DirectoryTree? tree)
    {
        if (_byExactPath.Count == 0)
            return 0;
        if (tree is null)
            return _byExactPath.Count;

        return Math.Max(0, _byExactPath.Count - CollectVisibleMarkIdsInTree(tree).Count);
    }

    public int CountHiddenInProjection(PaneProjection projection)
    {
        if (_byExactPath.Count == 0)
            return 0;

        return Math.Max(0, _byExactPath.Count - CollectVisibleMarkIdsInProjection(projection).Count);
    }

    public HashSet<long> CollectVisibleMarkIdsInTree(DirectoryTree? tree)
    {
        var visibleIds = new HashSet<long>();
        if (_byExactPath.Count == 0 || tree is null)
            return visibleIds;

        var parentsWithMarks = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in _order)
        {
            if (PathComparison.GetParentPath(path) is { Length: > 0 } parent)
                parentsWithMarks.Add(parent);
        }

        var pending = new Stack<BranchNode>();
        pending.Push(tree.Root);

        while (pending.TryPop(out var node))
        {
            if (!node.IsAttached)
                continue;

            var normNodePath = PathComparison.Normalize(node.Path);
            if (node.Listing is { Error: null } listing && parentsWithMarks.Contains(normNodePath))
            {
                var entries = listing.Entries;
                for (var i = 0; i < entries.Length; i++)
                {
                    var entry = entries[i];
                    var fullPath = PathComparison.Normalize(Path.Combine(normNodePath, entry.Name));
                    if (_byExactPath.TryGetValue(fullPath, out var mark) && mark.IsDirectory == entry.IsDirectory)
                        visibleIds.Add(mark.Id);
                }
            }

            foreach (var child in node.Children)
            {
                if (child.State == BranchState.Expanded)
                    pending.Push(child);
            }
        }

        return visibleIds;
    }

    public HashSet<long> CollectVisibleMarkIdsInProjection(PaneProjection projection)
    {
        var visibleIds = new HashSet<long>();
        if (_byExactPath.Count == 0)
            return visibleIds;

        var count = projection.Count;
        for (var i = 0; i < count; i++)
        {
            if (!projection.IsEligible(i))
                continue;

            var entry = projection.EntryAt(i);
            var normalized = PathComparison.Normalize(entry.FullPath);
            if (_byExactPath.TryGetValue(normalized, out var mark) && mark.IsDirectory == entry.Entry.IsDirectory)
                visibleIds.Add(mark.Id);
        }

        return visibleIds;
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

    private static bool IsExactSameOrDescendant(string normalizedPath, string normalizedAncestor)
    {
        if (string.Equals(normalizedPath, normalizedAncestor, StringComparison.Ordinal))
            return true;

        if (normalizedPath.Length <= normalizedAncestor.Length ||
            !normalizedPath.StartsWith(normalizedAncestor, StringComparison.Ordinal))
        {
            return false;
        }

        return normalizedAncestor.EndsWith('\\') || normalizedPath[normalizedAncestor.Length] == '\\';
    }
}
