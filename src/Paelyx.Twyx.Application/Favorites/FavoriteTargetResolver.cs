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

    public static string GetComparisonKey(string path) =>
        TryCanonicalizePath(path, out var canonical)
            ? GetComparisonKeyFromCanonical(canonical)
            : PathComparison.Normalize(path);

    public static string GetComparisonKeyFromCanonical(string canonical) =>
        Path.TrimEndingDirectorySeparator(canonical);

    public static string GetDefaultName(string canonicalPath)
    {
        if (string.IsNullOrWhiteSpace(canonicalPath))
            return "";

        var normalized = canonicalPath.Replace('/', '\\');
        var rawName = FolderDisplayName.FromPath(normalized);
        return FavoriteNameValidator.SanitizeDefaultName(rawName, normalized);
    }
}
