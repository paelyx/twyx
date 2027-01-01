namespace Paelyx.Twyx.Application.Operations.Batch;

public static class BatchOperationPlanner
{
    internal static void Sort<T>(T[] items, Func<T, string> path, CancellationToken token)
    {
        try
        {
            Array.Sort(items, (left, right) =>
            {
                token.ThrowIfCancellationRequested();
                var order = StringComparer.OrdinalIgnoreCase.Compare(path(left), path(right));
                return order != 0 ? order : StringComparer.Ordinal.Compare(path(left), path(right));
            });
        }
        catch (InvalidOperationException ex) when (ex.InnerException is OperationCanceledException && token.IsCancellationRequested)
        {
            // Array.Sort wraps exceptions from its comparer.
            throw new OperationCanceledException(token);
        }
    }

    public static IReadOnlyList<BatchEffectiveTarget> DeduplicateTargets(
        IReadOnlyList<BatchMarkedItem> orderedItems, CancellationToken token = default)
    {
        var roots = FindRoots(orderedItems, item => item.NormalizedPath, item => item.IsDirectory, token);
        Dictionary<int, List<BatchMarkedItem>>? groups = null;
        var count = orderedItems.Count;
        if (roots is not null)
        {
            groups = [];
            for (var i = 0; i < roots.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                var root = roots[i];
                if (root == i)
                    continue;

                if (!groups.TryGetValue(root, out var marks))
                    groups[root] = marks = [orderedItems[root]];
                marks.Add(orderedItems[i]);
                count--;
            }
        }

        var targets = new BatchEffectiveTarget[count];
        var next = 0;
        for (var i = 0; i < orderedItems.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            if (roots is not null && roots[i] != i)
                continue;
            var item = orderedItems[i];
            targets[next++] = groups is not null && groups.TryGetValue(i, out var marks)
                ? new(item.NormalizedPath, item.IsDirectory, marks)
                : new(item.NormalizedPath, item.IsDirectory, [item]);
        }

        return targets;
    }

    internal static IReadOnlyList<BatchEffectiveTarget> DeduplicateTargets(
        IReadOnlyList<BatchEffectiveTarget> sources, CancellationToken token)
    {
        var roots = FindRoots(sources, item => item.SourcePath, item => item.IsDirectory, token);
        if (roots is null)
            return sources;

        var targets = new List<BatchEffectiveTarget>();
        for (var i = 0; i < roots.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            if (roots[i] == i)
                targets.Add(sources[i]);
        }

        return targets;
    }

    private static int[]? FindRoots<T>(IReadOnlyList<T> items, Func<T, string> path, Func<T, bool> isDirectory,
        CancellationToken token)
    {
        var directories = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < items.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            if (isDirectory(items[i]))
                directories.TryAdd(DriveKey(path(items[i])), i);
        }

        if (directories.Count == 0)
            return null;

        var lookup = directories.GetAlternateLookup<ReadOnlySpan<char>>();
        var roots = new int[items.Count];
        for (var i = 0; i < items.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            roots[i] = i;
            var key = DriveKey(path(items[i]));
            for (var parent = Path.GetDirectoryName(key.AsSpan()); !parent.IsEmpty; parent = Path.GetDirectoryName(parent))
                if (lookup.TryGetValue(parent, out var ancestor))
                    roots[i] = ancestor;
        }

        return roots;
    }

    // Only the drive letter is case-insensitive. Keep the original clipboard paths intact.
    private static string DriveKey(string path) =>
        path is [>= 'a' and <= 'z', ':', '\\', ..] ? $"{char.ToUpperInvariant(path[0])}{path.AsSpan(1)}" : path;
}
