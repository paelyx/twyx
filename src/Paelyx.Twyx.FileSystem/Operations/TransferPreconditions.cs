using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Application.Paths;
using Paelyx.Twyx.FileSystem.Inspection;
using Paelyx.Twyx.FileSystem.Interop;

namespace Paelyx.Twyx.FileSystem.Operations;

internal static class TransferPreconditions
{
    public static FileOperationResult? Validate(
        FileOperationKind kind,
        string displaySource,
        string displayDest,
        DirectoryGuard parents,
        out PathInspection sourceInspection,
        out FileObjectId sourceId,
        Func<string, PathInspection>? inspectDestination = null)
    {
        sourceId = default;
        sourceInspection = ReparsePointInspector.Inspect(displaySource);
        if (!sourceInspection.Exists)
        {
            return FileOperationResult.Failure(
                kind,
                sourceInspection.Win32Error switch
                {
                    Win32Constants.ErrorAccessDenied => FileOperationErrorCode.AccessDenied,
                    Win32Constants.ErrorFileNotFound or Win32Constants.ErrorPathNotFound => FileOperationErrorCode.NotFound,
                    _ => FileOperationErrorCode.IoError
                },
                sourcePath: displaySource,
                targetPath: displayDest,
                win32Error: sourceInspection.Win32Error,
                sourceInvalidated: sourceInspection.Win32Error is Win32Constants.ErrorFileNotFound or Win32Constants.ErrorPathNotFound);
        }

        if (sourceInspection.IsUnsupportedReparsePoint)
        {
            return FileOperationResult.Failure(
                kind,
                FileOperationErrorCode.UnsupportedReparsePoint,
                sourcePath: displaySource,
                targetPath: displayDest);
        }

        var destParent = PathComparison.GetParentPath(displayDest);
        if (string.IsNullOrEmpty(destParent))
        {
            return FileOperationResult.Failure(
                kind,
                FileOperationErrorCode.InvalidPath,
                sourcePath: displaySource,
                targetPath: displayDest);
        }

        var parentInspection = ReparsePointInspector.Inspect(destParent);
        if (!parentInspection.Exists || !parentInspection.IsDirectory)
        {
            return FileOperationResult.Failure(
                kind,
                FileOperationErrorCode.ParentNotFound,
                sourcePath: displaySource,
                targetPath: displayDest);
        }

        if (PathComparison.AreEqual(displaySource, displayDest) ||
            FileIdentity.AreSameObject(displaySource, displayDest))
        {
            return FileOperationResult.Failure(
                kind,
                FileOperationErrorCode.SameObject,
                sourcePath: displaySource,
                targetPath: displayDest);
        }

        if (PathComparison.GetParentPath(displaySource) is not { Length: > 0 } sourceParent)
            return FileOperationResult.Failure(kind, FileOperationErrorCode.InvalidPath, sourcePath: displaySource);

        var error = parents.HoldChain(sourceParent);
        if (error != FileOperationErrorCode.None)
            return FileOperationResult.Failure(kind, error, sourcePath: displaySource);

        if (!FileIdentity.TryGet(displaySource, out sourceId, out var openError))
            return FileOperationResult.Failure(kind, FileOperationErrorCode.VerificationMismatch, sourcePath: displaySource,
                sourceInvalidated: Win32ErrorMapper.IsMissing(openError));

        var typeChanged = ((sourceId.Attributes & Win32Constants.FileAttributeDirectory) != 0) != sourceInspection.IsDirectory;
        if (typeChanged || !DirectoryGuard.IsSupported(displaySource, sourceId))
            return FileOperationResult.Failure(kind, FileOperationErrorCode.VerificationMismatch, sourcePath: displaySource,
                sourceInvalidated: typeChanged);

        error = parents.HoldChain(destParent, sourceInspection.IsDirectory ? sourceId : null);
        if (error == FileOperationErrorCode.None && sourceInspection.IsDirectory)
        {
            // A drive alias can hide ancestors above its apparent root.
            var physical = parents.GetFinalPath();
            if (physical is null)
                error = FileOperationErrorCode.VerificationMismatch;
            else if (!PathComparison.AreEqual(physical, destParent))
                error = parents.HoldChain(physical, sourceId);

            if (PathComparison.IsSameOrDescendant(displayDest, displaySource))
                error = FileOperationErrorCode.DestinationInsideSource;
        }

        if (error != FileOperationErrorCode.None)
            return FileOperationResult.Failure(kind, error, sourcePath: displaySource, targetPath: displayDest);

        var destination = (inspectDestination ?? ReparsePointInspector.Inspect)(displayDest);
        if (destination.Exists)
        {
            return FileOperationResult.Failure(
                kind,
                FileOperationErrorCode.NameAlreadyExists,
                sourcePath: displaySource,
                targetPath: displayDest);
        }

        if (!Win32ErrorMapper.IsMissing(destination.Win32Error))
        {
            return FileOperationResult.Failure(kind, FileOperationErrorCode.DestinationInspectionFailed,
                sourcePath: displaySource, targetPath: displayDest, win32Error: destination.Win32Error,
                failedPhase: FileOperationPhase.Scanning);
        }

        return null;
    }
}
