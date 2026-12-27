using Paelyx.Twyx.Application.Paths;

namespace Paelyx.Twyx.Application.Operations.Validation;

public static class DestinationPathResolver
{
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

        var candidate = PathComparison.ResolveSegments(Path.Combine(baseDirectory, input));
        var sourceName = PathComparison.GetEntryName(sourcePath);
        if (candidate is null || string.IsNullOrEmpty(sourceName))
            return Invalid(FileOperationErrorCode.InvalidPath);

        var candidateKind = Probe(candidate);
        if (candidateKind == PathProbeKind.Inaccessible)
            return Invalid(FileOperationErrorCode.AccessDenied);

        var appendName = candidateKind == PathProbeKind.Directory;
        if (!appendName && input.EndsWith('\\'))
            return Invalid(FileOperationErrorCode.ParentNotFound);

        var resolved = appendName ? Path.Combine(candidate, sourceName) : candidate;
        if (EntryNameValidator.ValidateSingleName(Path.GetFileName(resolved)) is not null)
            return Invalid(FileOperationErrorCode.InvalidPath);

        var parentDir = PathComparison.GetParentPath(resolved);
        if (string.IsNullOrEmpty(parentDir))
            return Invalid(FileOperationErrorCode.InvalidPath);
        var parentKind = appendName ? candidateKind : Probe(parentDir);
        if (parentKind == PathProbeKind.Inaccessible)
            return Invalid(FileOperationErrorCode.AccessDenied);
        if (parentKind != PathProbeKind.Directory)
            return Invalid(FileOperationErrorCode.ParentNotFound);

        if (PathComparison.AreEqual(sourcePath, resolved))
            return Invalid(FileOperationErrorCode.SameObject);

        if (Probe(sourcePath) == PathProbeKind.Directory && PathComparison.IsSameOrDescendant(resolved, sourcePath))
            return Invalid(FileOperationErrorCode.DestinationInsideSource);

        var resolvedKind = appendName ? Probe(resolved) : candidateKind;
        if (resolvedKind == PathProbeKind.Inaccessible)
            return Invalid(FileOperationErrorCode.AccessDenied);
        if (resolvedKind is PathProbeKind.File or PathProbeKind.Directory or PathProbeKind.UnsupportedReparsePoint)
            return new(false, resolved, FileOperationErrorCode.NameAlreadyExists, TargetAlreadyExists: true);

        return new(true, resolved, AppendedSourceName: appendName);
    }

    private static DestinationResolution Invalid(FileOperationErrorCode code) => new(false, null, code);
}
