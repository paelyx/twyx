namespace Paelyx.Twyx.Application.Paths;

// Effective batch roots are disjoint. Resolve each original path once, without chaining destinations.
internal sealed class PathRewriteIndex
{
    private readonly Dictionary<string, string> _destinations;

    public PathRewriteIndex(IReadOnlyList<PathRename> renames)
    {
        Renames = renames;
        _destinations = new(renames.Count, StringComparer.Ordinal);
        foreach (var rename in renames)
            _destinations[Key(rename.OldPath)] = PathComparison.Normalize(rename.NewPath);
    }

    public IReadOnlyList<PathRename> Renames { get; }

    public bool TryRewrite(string path, out string rewritten)
    {
        for (var prefix = Key(path); prefix is not null; prefix = PathComparison.GetParentPath(prefix))
        {
            if (_destinations.TryGetValue(prefix, out var destination))
                return PathComparison.TryRewritePrefix(path, prefix, destination, out rewritten);
        }

        rewritten = path;
        return false;
    }

    public bool TryGetDestination(string path, out string destination) =>
        _destinations.TryGetValue(Key(path), out destination!);

    private static string Key(string path) =>
        PathComparison.NormalizeDriveKey(PathComparison.Normalize(path));
}
