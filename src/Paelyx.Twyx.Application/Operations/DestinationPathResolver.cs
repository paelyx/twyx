using Paelyx.Twyx.Application.Navigation;

namespace Paelyx.Twyx.Application.Operations;

public static class DestinationPathResolver
{
    private static readonly char[] InvalidNameChars = Path.GetInvalidFileNameChars();

    public static DestinationResolution Resolve(
        string sourcePath,
        string baseDirectory,
        string? rawInput,
        Func<string, PathProbeKind> probe,
        CancellationToken token = default)
    {
        PathProbeKind Probe(string path)
        {
            token.ThrowIfCancellationRequested();
            return probe(path);
        }

        if (string.IsNullOrWhiteSpace(rawInput))
            return Invalid(FileOperationErrorCode.InvalidPath);

        var input = rawInput.Replace('/', '\\');
        if (Path.IsPathRooted(input) && !Path.IsPathFullyQualified(input))
            return Invalid(FileOperationErrorCode.InvalidPath);

        var candidate = ResolveSegments(Path.Combine(baseDirectory, input));
        var sourceName = Path.GetFileName(Path.TrimEndingDirectorySeparator(sourcePath));
        if (candidate is null || string.IsNullOrEmpty(sourceName))
            return Invalid(FileOperationErrorCode.InvalidPath);

        var appendName = Probe(candidate) == PathProbeKind.Directory;
        if (!appendName && input.EndsWith('\\'))
            return Invalid(FileOperationErrorCode.ParentNotFound);

        var resolved = appendName ? Path.Combine(candidate, sourceName) : candidate;
        if (EntryNameValidator.ValidateSingleName(Path.GetFileName(resolved)) is not null)
            return Invalid(FileOperationErrorCode.InvalidPath);

        var parentDir = PathComparison.GetParentPath(resolved);
        if (string.IsNullOrEmpty(parentDir))
            return Invalid(FileOperationErrorCode.InvalidPath);
        if (Probe(parentDir) != PathProbeKind.Directory)
            return Invalid(FileOperationErrorCode.ParentNotFound);

        if (PathComparison.AreEqual(sourcePath, resolved))
            return Invalid(FileOperationErrorCode.SameObject);

        if (Probe(sourcePath) == PathProbeKind.Directory && PathComparison.IsSameOrDescendant(resolved, sourcePath))
            return Invalid(FileOperationErrorCode.DestinationInsideSource);

        if (Probe(resolved) is PathProbeKind.File or PathProbeKind.Directory or PathProbeKind.UnsupportedReparsePoint)
            return new(false, resolved, FileOperationErrorCode.NameAlreadyExists, TargetAlreadyExists: true);

        return new(true, resolved, AppendedSourceName: appendName);
    }

    // GetFullPath trims significant dots and spaces in existing Windows directory names.
    private static string? ResolveSegments(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.Contains('\0') ||
            path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal))
            return null;

        var root = Path.GetPathRoot(path)!;
        if (root.StartsWith(@"\\", StringComparison.Ordinal) && root[2..].Split('\\') is not [{ Length: > 0 }, { Length: > 0 }])
            return null;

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

    private static DestinationResolution Invalid(FileOperationErrorCode code) => new(false, null, code);
}
