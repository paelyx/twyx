using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.FileSystem.Inspection;
using Paelyx.Twyx.FileSystem.Interop;
using Paelyx.Twyx.FileSystem.Operations;
using Paelyx.Twyx.FileSystem.Operations.Copy;
using Paelyx.Twyx.FileSystem.Operations.Delete;
using Paelyx.Twyx.FileSystem.Operations.Move;

namespace Paelyx.Twyx.FileSystem;

public sealed class FileSystemOperations : IFileOperations
{
    private readonly Func<string, PathInspection> _inspectDestination;

    public FileSystemOperations() : this(ReparsePointInspector.Inspect) { }

    internal FileSystemOperations(Func<string, PathInspection> inspectDestination) =>
        _inspectDestination = inspectDestination;

    public PathProbeKind ProbePath(string path)
    {
        var inspection = ReparsePointInspector.Inspect(path);
        if (!inspection.Exists)
        {
            return inspection.Win32Error is Win32Constants.ErrorAccessDenied
                ? PathProbeKind.Inaccessible
                : PathProbeKind.Missing;
        }

        if (inspection.IsUnsupportedReparsePoint)
            return PathProbeKind.UnsupportedReparsePoint;

        return inspection.IsDirectory ? PathProbeKind.Directory : PathProbeKind.File;
    }

    public TransferPrecheckResult ValidateTransferTarget(
        FileOperationKind kind,
        string sourcePath,
        bool expectedIsDirectory,
        string destinationPath,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        var displaySource = Win32PathHelper.ToDisplayPath(sourcePath);
        var displayDest = Win32PathHelper.ToDisplayPath(destinationPath);

        using var parents = new DirectoryGuard();
        var failure = TransferPreconditions.Validate(kind, displaySource, displayDest, parents,
            out var sourceInspection, out var sourceId, _inspectDestination);
        if (failure is not null)
            return TransferPrecheckResult.Invalid(failure.ErrorCode, failure.Win32Error, failure.SourceInvalidated);

        if (sourceInspection.IsDirectory != expectedIsDirectory)
            return TransferPrecheckResult.Invalid(FileOperationErrorCode.VerificationMismatch, sourceInvalidated: true);

        var tokenId = new FileIdentityToken(
            sourceId.VolumeSerialNumber,
            ((ulong)sourceId.FileIndexHigh << 32) | sourceId.FileIndexLow);
        return TransferPrecheckResult.Valid(tokenId);
    }

    public FileOperationResult Rename(string sourcePath, string newName, bool isDirectory, CancellationToken token) =>
        RenameEngine.Rename(sourcePath, newName, isDirectory, token);

    public FileOperationResult CreateEmptyFile(string parentDirectory, string fileName, CancellationToken token) =>
        CreateEngine.CreateEmptyFile(parentDirectory, fileName, token);

    public FileOperationResult CreateDirectory(string parentDirectory, string folderName, CancellationToken token) =>
        CreateEngine.CreateDirectory(parentDirectory, folderName, token);

    public FileOperationResult Copy(
        string sourcePath,
        string destinationPath,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token) =>
        CopyEngine.ExecuteCopy(FileOperationKind.Copy, sourcePath, destinationPath, reportProgress, token).Result;

    public FileOperationResult Copy(
        string sourcePath,
        string destinationPath,
        Action<FileOperationProgress> reportProgress,
        bool? expectedIsDirectory,
        FileIdentityToken? expectedSource,
        CancellationToken token) =>
        CopyEngine.ExecuteCopy(
            FileOperationKind.Copy,
            sourcePath,
            destinationPath,
            reportProgress,
            token,
            expectedDirectory: expectedIsDirectory,
            expectedSource: ToFileObjectId(expectedSource)).Result;

    public FileOperationResult Move(
        string sourcePath,
        string destinationPath,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token) =>
        MoveEngine.ExecuteMove(sourcePath, destinationPath, reportProgress, token);

    public FileOperationResult Move(
        string sourcePath,
        string destinationPath,
        Action<FileOperationProgress> reportProgress,
        bool? expectedIsDirectory,
        FileIdentityToken? expectedSource,
        CancellationToken token) =>
        MoveEngine.ExecuteMove(
            sourcePath,
            destinationPath,
            reportProgress,
            token,
            expectedDirectory: expectedIsDirectory,
            expectedSource: ToFileObjectId(expectedSource));

    private static FileObjectId? ToFileObjectId(FileIdentityToken? token) =>
        token is { } id
            ? new FileObjectId(id.VolumeSerialNumber, (uint)(id.FileIndex >> 32), (uint)id.FileIndex, 0)
            : null;

    public FileOperationResult PrepareDeletion(string path, bool isDirectory, FileOperationKind kind, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return DeletionTargetValidator.Prepare(path, isDirectory, kind);
    }

    public FileOperationResult DeletePermanently(
        DeletionTarget target,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token) =>
        DeleteEngine.ExecuteDeletePermanently(target, reportProgress, token);
}
