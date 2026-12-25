namespace Paelyx.Twyx.Application.Paths;

public static class PathComparison
{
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

    public static bool TryRewritePrefix(string path, string oldPrefix, string newPrefix, out string rewritten)
    {
        var normPath = Normalize(path);
        var normOld = Normalize(oldPrefix);
        var normNew = Normalize(newPrefix);

        if (!IsSameOrDescendant(normPath, normOld) || !normPath.StartsWith(normOld, StringComparison.Ordinal))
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
