namespace Paelyx.Twyx.FileSystem.Interop;

internal static class Win32PathHelper
{
    public static string GenerateTempName() => $"~twyx-{Guid.NewGuid().ToString("N")[..10]}.tmp";

    public static string ToExtendedPath(string path)
    {
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
            return path;

        var normalized = path.Replace('/', '\\');

        // Preserve verbatim segments (including trailing dots/spaces such as "a.", "a ", "dir.\a.")
        // without passing them through Path.GetFullPath, which strips trailing dots and spaces.
        if (TryNormalizeVerbatimRootedPath(normalized, out var verbatim))
            return verbatim;

        var full = Path.GetFullPath(normalized);
        return PrependExtendedPrefix(full);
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
        ToDisplayPath(path).Replace('/', '\\');

    public static bool HasAmbiguousTrailingDotOrSpace(string path)
    {
        var display = ToDisplayPath(path).Replace('/', '\\');
        var body = StripRoot(display, out _);
        if (body.Length == 0)
            return false;

        foreach (var segment in body.Split('\\'))
        {
            if (segment.Length > 0 && segment[^1] is '.' or ' ')
                return true;
        }

        return false;
    }

    public static bool IsVolumeRoot(string extendedPath) =>
        extendedPath.Length == 7 &&
        extendedPath.StartsWith(@"\\?\", StringComparison.Ordinal) &&
        char.IsAsciiLetter(extendedPath[4]) &&
        extendedPath[5] == ':' &&
        extendedPath[6] == '\\';

    public static string TrimTrailingSeparatorForFind(string extendedPath)
    {
        // Keep volume roots like \\?\C:\ intact; trim trailing slash on non-root paths.
        if (extendedPath.Length <= 7 && extendedPath.EndsWith(":\\", StringComparison.Ordinal))
            return extendedPath;

        return extendedPath.TrimEnd('\\');
    }

    private static bool TryNormalizeVerbatimRootedPath(string normalized, out string extended)
    {
        extended = "";
        var body = StripRoot(normalized, out var root);
        if (root is null)
            return false;

        var stack = new List<string>();
        foreach (var segment in body.Split('\\'))
        {
            if (segment.Length == 0 || segment == ".")
                continue;

            if (segment == "..")
            {
                if (stack.Count > 0)
                    stack.RemoveAt(stack.Count - 1);
                continue;
            }

            stack.Add(segment);
        }

        var combined = stack.Count == 0 ? root : root + string.Join('\\', stack);
        extended = PrependExtendedPrefix(combined);
        return true;
    }

    private static string StripRoot(string path, out string? root)
    {
        // Drive-rooted: C:\...
        if (path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\')
        {
            root = path[..3];
            return path[3..];
        }

        // UNC: \\server\share or \\server\share\...
        if (path.StartsWith(@"\\", StringComparison.Ordinal) && path.Length > 2)
        {
            var serverEnd = path.IndexOf('\\', 2);
            if (serverEnd > 2 && serverEnd + 1 < path.Length)
            {
                var shareEnd = path.IndexOf('\\', serverEnd + 1);
                if (shareEnd < 0)
                {
                    root = path + "\\";
                    return "";
                }

                root = path[..(shareEnd + 1)];
                return path[(shareEnd + 1)..];
            }
        }

        root = null;
        return path;
    }

    private static string PrependExtendedPrefix(string absolutePath)
    {
        if (absolutePath.StartsWith(@"\\?\", StringComparison.Ordinal))
            return absolutePath;

        if (absolutePath.StartsWith(@"\\", StringComparison.Ordinal))
            return @"\\?\UNC\" + absolutePath[2..];

        return @"\\?\" + absolutePath;
    }
}
