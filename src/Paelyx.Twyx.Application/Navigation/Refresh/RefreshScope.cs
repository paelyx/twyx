using Paelyx.Twyx.Application.Paths;

namespace Paelyx.Twyx.Application.Navigation.Refresh;

internal sealed class RefreshScope
{
    private readonly HashSet<string> _deleted = new(StringComparer.Ordinal);
    private readonly HashSet<string> _affected = new(StringComparer.OrdinalIgnoreCase);

    public RefreshScope(OperationRefreshPlan plan)
    {
        Plan = plan;
        if (plan.RenamedPath is not null || plan.RenamedPaths is { Count: > 0 })
            Rewrites = new PathRewriteIndex(plan.GetAllRenames().ToArray());
        if (plan.DeletedPath is not null)
            _deleted.Add(NormalizeKey(plan.DeletedPath));
        if (plan.DeletedPaths is not null)
        {
            foreach (var path in plan.DeletedPaths)
                _deleted.Add(NormalizeKey(path));
        }

        // Index only the highest removed paths and their surviving parents.
        var roots = new HashSet<string>(StringComparer.Ordinal);
        foreach (var deleted in _deleted)
        {
            var parent = PathComparison.GetParentPath(deleted);
            if (parent is null || FindDeletedAncestor(parent) is not null)
                continue;

            roots.Add(deleted);
            _affected.Add(parent);
        }

        _deleted = roots;
        // A replacement invalidates old marks but the directory may still be open in a pane.
        InvalidatedMarkRoots = plan.InvalidatedMarkPaths is { Count: > 0 } paths
            ? PaneMarks.BuildNormalizedKeys(roots.Concat(paths))
            : PaneMarks.BuildInvalidationKeys(roots);
        foreach (var path in plan.AffectedDirectories)
        {
            var normalized = PathComparison.Normalize(path);
            if (FindDeletedAncestor(normalized) is null)
                _affected.Add(normalized);
        }
    }

    public IReadOnlySet<string> InvalidatedMarkRoots { get; }
    public PathRewriteIndex? Rewrites { get; }
    public OperationRefreshPlan Plan { get; }
    public bool Affects(string path) => _affected.Contains(PathComparison.Normalize(path));

    public string? FindDeletedAncestor(string path)
    {
        if (_deleted.Count == 0)
            return null;

        for (var current = NormalizeKey(path); current is not null; current = PathComparison.GetParentPath(current))
        {
            if (_deleted.Contains(current))
                return current;
        }

        return null;
    }

    private static string NormalizeKey(string path) =>
        PathComparison.NormalizeDriveKey(PathComparison.Normalize(path));
}
