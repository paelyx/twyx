namespace Paelyx.Twyx.Application.Paths;

public static class PathComparison
{
    private static readonly char[] InvalidNameChars = Path.GetInvalidFileNameChars();

    internal static string? ResolveAbsolutePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        var normalized = path.Replace('/', '\\');
        var driveRooted = normalized is [var drive, ':', '\\', ..] && char.IsAsciiLetter(drive);
        if (!driveRooted && !normalized.StartsWith(@"\\", StringComparison.Ordinal))
            return null;

        return ResolveSegments(normalized);
    }

    // GetFullPath trims significant dots and spaces in existing Windows directory names.
    internal static string? ResolveSegments(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.Contains('\0') ||
            path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal))
            return null;

        var root = Path.GetPathRoot(path)!;
        if (root.StartsWith(@"\\", StringComparison.Ordinal))
        {
            var parts = root[2..].Split('\\');
            if (parts.Length != 2 || parts.Any(part =>
                    string.IsNullOrWhiteSpace(part) || part is "." or ".." || part.IndexOfAny(InvalidNameChars) >= 0))
                return null;
        }

        var segments = new List<string>();
        foreach (var segment in path[root.Length..].Split('\\'))
        {
            if (segment is "" or ".")
                continue;

            if (segment == "..")
            {
                if (segments.Count > 0)
                    segments.RemoveAt(segments.Count - 1);
                continue;
            }

            if (segment.IndexOfAny(InvalidNameChars) >= 0)
                return null;

            segments.Add(segment);
        }

        return Path.Join(root, string.Join('\\', segments));
    }

    public static string Normalize(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "";

        var normalized = path.Replace('/', '\\');
        var root = Path.GetPathRoot(normalized);
        if (!string.IsNullOrEmpty(root) && normalized.Length == root.Length)
            return normalized;

        return normalized.TrimEnd('\\');
    }

    public static bool AreEqual(string? left, string? right)
    {
        if (left is null || right is null)
            return left is null && right is null;

        return string.Equals(Normalize(left), Normalize(right), StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsSameOrDescendant(string path, string ancestor)
    {
        var normPath = Normalize(path);
        var normAncestor = Normalize(ancestor);
        if (normPath.Length == 0 || normAncestor.Length == 0)
            return false;

        if (string.Equals(normPath, normAncestor, StringComparison.OrdinalIgnoreCase))
            return true;

        if (normPath.Length <= normAncestor.Length)
            return false;

        if (!normPath.StartsWith(normAncestor, StringComparison.OrdinalIgnoreCase))
            return false;

        return normAncestor.EndsWith('\\') || normPath[normAncestor.Length] == '\\';
    }

    internal static bool IsExactSameOrDescendant(string normalizedPath, string normalizedAncestor)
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

    // Only the drive letter is case-insensitive. Keep the original clipboard paths intact.
    internal static string NormalizeDriveKey(string path) =>
        path is [>= 'a' and <= 'z', ':', '\\', ..] ? $"{char.ToUpperInvariant(path[0])}{path.AsSpan(1)}" : path;

    public static bool TryRewritePrefix(string path, string oldPrefix, string newPrefix, out string rewritten)
    {
        var normPath = Normalize(path);
        var normOld = Normalize(oldPrefix);
        var normNew = Normalize(newPrefix);

        if (!IsExactSameOrDescendant(NormalizeDriveKey(normPath), NormalizeDriveKey(normOld)))
        {
            rewritten = path;
            return false;
        }

        if (normPath.Length == normOld.Length)
        {
            rewritten = normNew;
            return true;
        }

        var suffix = normPath[normOld.Length..];
        if (normNew.EndsWith('\\') && suffix.StartsWith('\\'))
            suffix = suffix[1..];
        else if (!normNew.EndsWith('\\') && !suffix.StartsWith('\\'))
            suffix = "\\" + suffix;

        rewritten = normNew + suffix;
        return true;
    }

    public static string? GetParentPath(string path)
    {
        var norm = Normalize(path);
        if (norm.Length == 0)
            return null;

        var trimmed = Path.TrimEndingDirectorySeparator(norm);
        return Path.GetDirectoryName(trimmed);
    }

    public static string GetEntryName(string path) =>
        Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
}
