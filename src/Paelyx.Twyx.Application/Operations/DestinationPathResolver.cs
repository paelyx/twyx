using Paelyx.Twyx.Application.Navigation;

namespace Paelyx.Twyx.Application.Operations;

public static class DestinationPathResolver
{
    public static DestinationResolution Resolve(
        string sourcePath,
        string baseDirectory,
        string? rawInput,
        Func<string, PathProbeKind> probe)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
            return Invalid(FileOperationErrorCode.InvalidPath, "Destination path must not be empty.");

        var input = rawInput.Trim();

        // Reject drive-relative paths such as "C:name" or root-relative "\name"
        if (IsDriveRelative(input))
            return Invalid(FileOperationErrorCode.InvalidPath, "Drive-relative paths such as 'C:name' are not supported.");

        if (input.StartsWith('\\') && !input.StartsWith(@"\\", StringComparison.Ordinal))
            return Invalid(FileOperationErrorCode.InvalidPath, "Root-relative paths are not supported. Specify a full path or relative path.");

        if (input.StartsWith('/') && !input.StartsWith("//", StringComparison.Ordinal))
            return Invalid(FileOperationErrorCode.InvalidPath, "Root-relative paths are not supported. Specify a full path or relative path.");

        var hadTrailingSeparator = input.EndsWith('\\') || input.EndsWith('/');
        var normalizedInput = input.Replace('/', '\\');

        string candidate;
        try
        {
            candidate = Path.IsPathFullyQualified(normalizedInput)
                ? Path.GetFullPath(normalizedInput)
                : Path.GetFullPath(Path.Combine(baseDirectory, normalizedInput));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Invalid(FileOperationErrorCode.InvalidPath, $"Invalid destination path: {ex.Message}");
        }

        var sourceName = Path.GetFileName(Path.TrimEndingDirectorySeparator(sourcePath));
        if (string.IsNullOrEmpty(sourceName))
            return Invalid(FileOperationErrorCode.InvalidPath, "Cannot operate on a root directory.");

        var probed = probe(candidate);
        string resolved;

        if (probed == PathProbeKind.Directory)
        {
            resolved = Path.Combine(PathComparison.Normalize(candidate), sourceName);
        }
        else if (hadTrailingSeparator)
        {
            return Invalid(
                FileOperationErrorCode.ParentNotFound,
                $"Destination directory does not exist: {PathComparison.Normalize(candidate)}");
        }
        else
        {
            resolved = PathComparison.Normalize(candidate);
        }

        var finalName = Path.GetFileName(Path.TrimEndingDirectorySeparator(resolved));
        var nameError = EntryNameValidator.ValidateSingleName(finalName);
        if (nameError is not null)
            return Invalid(FileOperationErrorCode.InvalidPath, $"Invalid destination name '{finalName}'.");

        var parentDir = PathComparison.GetParentPath(resolved);
        if (string.IsNullOrEmpty(parentDir))
            return Invalid(FileOperationErrorCode.InvalidPath, "Invalid destination parent directory.");

        var parentKind = probe(parentDir);
        if (parentKind != PathProbeKind.Directory)
        {
            return Invalid(
                FileOperationErrorCode.ParentNotFound,
                $"Destination folder does not exist: {parentDir}");
        }

        if (PathComparison.AreEqual(sourcePath, resolved))
        {
            return Invalid(
                FileOperationErrorCode.SameObject,
                "Source and destination are the same path.");
        }

        var sourceKind = probe(sourcePath);
        if (sourceKind == PathProbeKind.Directory &&
            PathComparison.IsSameOrDescendant(resolved, sourcePath))
        {
            return Invalid(
                FileOperationErrorCode.DestinationInsideSource,
                "Cannot place a folder inside itself.");
        }

        var targetKind = probe(resolved);
        var exists = targetKind is PathProbeKind.File or PathProbeKind.Directory or PathProbeKind.UnsupportedReparsePoint;
        if (exists)
        {
            return new DestinationResolution(
                IsValid: false,
                ResolvedPath: resolved,
                ErrorCode: FileOperationErrorCode.NameAlreadyExists,
                ErrorDetail: "Name already exists",
                TargetAlreadyExists: true);
        }

        return new DestinationResolution(IsValid: true, ResolvedPath: resolved);
    }

    private static bool IsDriveRelative(string input) =>
        input.Length >= 2 &&
        char.IsAsciiLetter(input[0]) &&
        input[1] == ':' &&
        (input.Length == 2 || input[2] is not ('\\' or '/'));

    private static DestinationResolution Invalid(FileOperationErrorCode code, string detail) =>
        new(IsValid: false, ResolvedPath: null, ErrorCode: code, ErrorDetail: detail);
}
