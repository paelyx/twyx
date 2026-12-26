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

    public FileOperationResult Move(
        string sourcePath,
        string destinationPath,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token) =>
        MoveEngine.ExecuteMove(sourcePath, destinationPath, reportProgress, token);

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
