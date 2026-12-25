namespace Paelyx.Twyx.Application.Operations;

public interface IFileOperations
{
    PathProbeKind ProbePath(string path);

    FileOperationResult Rename(string sourcePath, string newName, bool isDirectory, CancellationToken token);

    FileOperationResult CreateEmptyFile(string parentDirectory, string fileName, CancellationToken token);

    FileOperationResult CreateDirectory(string parentDirectory, string folderName, CancellationToken token);

    FileOperationResult Copy(
        string sourcePath,
        string destinationPath,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token);

    FileOperationResult Move(
        string sourcePath,
        string destinationPath,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token);

    FileOperationResult PrepareDeletion(string path, bool isDirectory, FileOperationKind kind, CancellationToken token);

    FileOperationResult DeletePermanently(
        DeletionTarget target,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token);
}
