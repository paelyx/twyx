using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Paths;

namespace Paelyx.Twyx.Application.Favorites;

public static class FavoriteTargetResolver
{
    public static string? CaptureTarget(NavigationSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        var pane = session.Active;
        string rawPath;
        if (pane.IsParentSelected || (!pane.IsFilterActive && pane.EntryCount == 0))
        {
            if (!pane.IsReadyForDirectoryOperation)
                return null;

            rawPath = pane.Path;
        }
        else if (pane.IsReadyForEntryOperation && pane.SelectedEntry is { } selected)
        {
            rawPath = selected.Entry.IsDirectory ? selected.FullPath : selected.ParentPath;
        }
        else
        {
            return null;
        }

        return TryCanonicalizePath(rawPath, out var canonical) ? canonical : null;
    }

    public static bool TryCanonicalizePath(string? input, out string canonical)
    {
        canonical = "";
        if (string.IsNullOrWhiteSpace(input))
            return false;

        var normalized = input.Replace('/', '\\');
        var resolved = PathComparison.ResolveSegments(normalized);
        if (resolved is null)
            return false;

        if (resolved is [var drive, ':', ..] && char.IsAsciiLetterLower(drive))
            resolved = char.ToUpperInvariant(drive) + resolved[1..];

        canonical = resolved;
        return true;
    }

    public static string GetComparisonKey(string path)
    {
        if (TryCanonicalizePath(path, out var canonical))
        {
            var isDriveRoot = canonical.Length == 3 && canonical[1] == ':' && canonical[2] == '\\';
            return isDriveRoot ? canonical : Path.TrimEndingDirectorySeparator(canonical);
        }

        return PathComparison.Normalize(path);
    }

    public static bool AreSamePath(string? left, string? right)
    {
        if (left is null || right is null)
            return left is null && right is null;

        return string.Equals(GetComparisonKey(left), GetComparisonKey(right), StringComparison.OrdinalIgnoreCase);
    }

    public static string GetDefaultName(string canonicalPath)
    {
        if (string.IsNullOrWhiteSpace(canonicalPath))
            return "";

        var normalized = canonicalPath.Replace('/', '\\');
        var root = Path.GetPathRoot(normalized);
        if (!string.IsNullOrEmpty(root))
        {
            var trimmedNormalized = Path.TrimEndingDirectorySeparator(normalized);
            var trimmedRoot = Path.TrimEndingDirectorySeparator(root);
            if (string.Equals(trimmedNormalized, trimmedRoot, StringComparison.OrdinalIgnoreCase))
            {
                if (root.StartsWith(@"\\", StringComparison.Ordinal))
                {
                    var lastSlash = trimmedRoot.LastIndexOf('\\');
                    return lastSlash >= 0 && lastSlash + 1 < trimmedRoot.Length
                        ? trimmedRoot[(lastSlash + 1)..]
                        : trimmedRoot;
                }

                return root.EndsWith('\\') ? root : root + '\\';
            }
        }

        return PathComparison.GetEntryName(normalized);
    }
}
