namespace Paelyx.Twyx.Application.Operations;

public interface IFileOperations
{
    PathProbeKind ProbePath(string path);

    TransferPrecheckResult ValidateTransferTarget(
        FileOperationKind kind,
        string sourcePath,
        bool expectedIsDirectory,
        string destinationPath,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var srcKind = ProbePath(sourcePath);
        if (srcKind == PathProbeKind.Inaccessible)
            return TransferPrecheckResult.Invalid(FileOperationErrorCode.AccessDenied, sourcePath, destinationPath);
        if (srcKind == PathProbeKind.Missing)
            return TransferPrecheckResult.Invalid(FileOperationErrorCode.NotFound, sourcePath, destinationPath);
        if (srcKind == PathProbeKind.UnsupportedReparsePoint)
            return TransferPrecheckResult.Invalid(FileOperationErrorCode.UnsupportedReparsePoint, sourcePath, destinationPath);

        var actualDir = srcKind == PathProbeKind.Directory;
        if (actualDir != expectedIsDirectory)
            return TransferPrecheckResult.Invalid(FileOperationErrorCode.VerificationMismatch, sourcePath, destinationPath);

        if (Paths.PathComparison.AreEqual(sourcePath, destinationPath))
            return TransferPrecheckResult.Invalid(FileOperationErrorCode.SameObject, sourcePath, destinationPath);

        if (actualDir && Paths.PathComparison.IsSameOrDescendant(destinationPath, sourcePath))
            return TransferPrecheckResult.Invalid(FileOperationErrorCode.DestinationInsideSource, sourcePath, destinationPath);

        var destParent = Paths.PathComparison.GetParentPath(destinationPath);
        if (string.IsNullOrEmpty(destParent))
            return TransferPrecheckResult.Invalid(FileOperationErrorCode.InvalidPath, sourcePath, destinationPath);

        var parentKind = ProbePath(destParent);
        if (parentKind == PathProbeKind.Inaccessible)
            return TransferPrecheckResult.Invalid(FileOperationErrorCode.AccessDenied, sourcePath, destinationPath);
        if (parentKind != PathProbeKind.Directory)
            return TransferPrecheckResult.Invalid(FileOperationErrorCode.ParentNotFound, sourcePath, destinationPath);

        var dstKind = ProbePath(destinationPath);
        if (dstKind == PathProbeKind.Inaccessible)
            return TransferPrecheckResult.Invalid(FileOperationErrorCode.AccessDenied, sourcePath, destinationPath);
        if (dstKind is PathProbeKind.File or PathProbeKind.Directory or PathProbeKind.UnsupportedReparsePoint)
            return TransferPrecheckResult.Invalid(FileOperationErrorCode.NameAlreadyExists, sourcePath, destinationPath);

        return TransferPrecheckResult.Valid(sourcePath, destinationPath, actualDir);
    }

    FileOperationResult Rename(string sourcePath, string newName, bool isDirectory, CancellationToken token);

    FileOperationResult CreateEmptyFile(string parentDirectory, string fileName, CancellationToken token);

    FileOperationResult CreateDirectory(string parentDirectory, string folderName, CancellationToken token);

    FileOperationResult Copy(
        string sourcePath,
        string destinationPath,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token);

    FileOperationResult Copy(
        string sourcePath,
        string destinationPath,
        Action<FileOperationProgress> reportProgress,
        bool? expectedIsDirectory,
        FileIdentityToken? expectedSource,
        CancellationToken token) =>
        Copy(sourcePath, destinationPath, reportProgress, token);

    FileOperationResult Move(
        string sourcePath,
        string destinationPath,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token);

    FileOperationResult Move(
        string sourcePath,
        string destinationPath,
        Action<FileOperationProgress> reportProgress,
        bool? expectedIsDirectory,
        FileIdentityToken? expectedSource,
        CancellationToken token) =>
        Move(sourcePath, destinationPath, reportProgress, token);

    FileOperationResult PrepareDeletion(string path, bool isDirectory, FileOperationKind kind, CancellationToken token);

    FileOperationResult DeletePermanently(
        DeletionTarget target,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token);
}
