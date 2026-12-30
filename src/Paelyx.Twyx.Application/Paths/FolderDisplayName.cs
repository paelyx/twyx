namespace Paelyx.Twyx.Application.Paths;

public static class FolderDisplayName
{
    public static string FromPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "";

        var normalized = path.Replace('/', '\\');
        var trimmedNormalized = normalized.TrimEnd('\\');
        var root = Path.GetPathRoot(normalized);
        if (!string.IsNullOrEmpty(root))
        {
            var trimmedRoot = root.TrimEnd('\\');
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

        var name = Path.GetFileName(trimmedNormalized);
        return name.Length > 0 ? name : normalized;
    }
}
