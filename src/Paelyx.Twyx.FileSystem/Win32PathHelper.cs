namespace Paelyx.Twyx.FileSystem;

internal static class Win32PathHelper
{
    public static string ToExtendedPath(string path)
    {
        var display = ToDisplayPath(path);
        var full = Path.GetFullPath(display);

        if (full.StartsWith(@"\\?\", StringComparison.Ordinal))
            return full;

        if (full.StartsWith(@"\\", StringComparison.Ordinal))
            return @"\\?\UNC\" + full[2..];

        return @"\\?\" + full;
    }

    public static string ToDisplayPath(string path)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            return @"\\" + path[8..];

        if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
            return path[4..];

        return path;
    }

    public static string ToShellPath(string path) =>
        Path.GetFullPath(ToDisplayPath(path));

    public static string TrimTrailingSeparatorForFind(string extendedPath)
    {
        // Keep root like \\?\C:\ intact; trim trailing slash on non-root paths.
        if (extendedPath.Length <= 7 && extendedPath.EndsWith(":\\", StringComparison.Ordinal))
            return extendedPath;

        return extendedPath.TrimEnd('\\');
    }
}
