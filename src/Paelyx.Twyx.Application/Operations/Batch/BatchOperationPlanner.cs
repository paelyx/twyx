using Paelyx.Twyx.Application.Paths;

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
        var sources = new BatchEffectiveTarget[orderedItems.Count];
        for (var i = 0; i < sources.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var item = orderedItems[i];
            sources[i] = new BatchEffectiveTarget(item.NormalizedPath, item.IsDirectory, [item]);
        }

        return DeduplicateTargets(sources, token);
    }

    internal static IReadOnlyList<BatchEffectiveTarget> DeduplicateTargets(
        IReadOnlyList<BatchEffectiveTarget> sources, CancellationToken token)
    {
        // Unmarked case variants may exist. Only exact tree paths establish ancestry.
        var directories = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in sources)
        {
            token.ThrowIfCancellationRequested();
            if (source.IsDirectory)
                directories.Add(source.SourcePath);
        }

        if (directories.Count == 0)
            return sources;

        var roots = new List<BatchEffectiveTarget>();
        var descendants = new Dictionary<string, List<BatchMarkedItem>>(StringComparer.Ordinal);
        foreach (var source in sources)
        {
            token.ThrowIfCancellationRequested();
            string? ancestor = null;
            for (var parent = PathComparison.GetParentPath(source.SourcePath);
                 !string.IsNullOrEmpty(parent);
                 parent = PathComparison.GetParentPath(parent))
            {
                if (directories.Contains(parent))
                    ancestor = parent;
            }

            if (ancestor is null)
                roots.Add(source);
            else if (source.CoveredMarks.Count > 0)
            {
                if (!descendants.TryGetValue(ancestor, out var marks))
                    descendants[ancestor] = marks = [];
                marks.AddRange(source.CoveredMarks);
            }
        }

        for (var i = 0; i < roots.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var root = roots[i];
            if (descendants.TryGetValue(root.SourcePath, out var marks))
                roots[i] = root with { CoveredMarks = [.. root.CoveredMarks, .. marks] };
        }

        return roots;
    }
}
