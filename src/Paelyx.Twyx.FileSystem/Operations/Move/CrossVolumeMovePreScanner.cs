using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.FileSystem.Inspection;
using Paelyx.Twyx.FileSystem.Interop;

namespace Paelyx.Twyx.FileSystem.Operations.Move;

internal static class CrossVolumeMovePreScanner
{
    public static FileOperationResult? Scan(string displaySource, bool isDirectory, CancellationToken token)
    {
        if (!isDirectory)
        {
            var info = ReparsePointInspector.Inspect(displaySource);
            if (info.IsReadOnly)
            {
                return FileOperationResult.Failure(
                    FileOperationKind.Move,
                    FileOperationErrorCode.ReadOnlyProtected,
                    sourcePath: displaySource,
                    failedPhase: FileOperationPhase.Scanning);
            }

            return null;
        }

        var queue = new Queue<string>();
        queue.Enqueue(displaySource);
        while (queue.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            var current = queue.Dequeue();

            // Reject directories with Alternate Data Streams until directory ADS copying is supported.
            var dirStreams = StreamInspector.EnumerateAlternateDataStreams(current);
            if (dirStreams.Status == StreamEnumerationStatus.Error)
                return Win32ErrorMapper.MapFailure(FileOperationKind.Move, dirStreams.Win32Error, current, null, FileOperationPhase.Scanning);

            if (dirStreams.Status == StreamEnumerationStatus.Ok && dirStreams.AlternateStreams.Count > 0)
            {
                return FileOperationResult.Failure(
                    FileOperationKind.Move,
                    FileOperationErrorCode.UnsupportedDirectoryStreams,
                    sourcePath: current,
                    failedPhase: FileOperationPhase.Scanning);
            }

            FileOperationResult? entryError = null;
            var enumErr = Win32DirectoryEnumerator.Enumerate(current, data =>
            {
                var name = data.GetFileName();
                var fullChild = Path.Combine(current, name);

                if (ReparsePointInspector.IsUnsupportedReparseEntry(in data))
                {
                    entryError = FileOperationResult.Failure(
                        FileOperationKind.Move,
                        FileOperationErrorCode.UnsupportedReparsePoint,
                        sourcePath: fullChild,
                        failedPhase: FileOperationPhase.Scanning);
                    return false;
                }

                if ((data.dwFileAttributes & Win32Constants.FileAttributeDirectory) != 0)
                {
                    queue.Enqueue(fullChild);
                }
                else if ((data.dwFileAttributes & Win32Constants.FileAttributeReadOnly) != 0)
                {
                    entryError = FileOperationResult.Failure(
                        FileOperationKind.Move,
                        FileOperationErrorCode.ReadOnlyProtected,
                        sourcePath: fullChild,
                        failedPhase: FileOperationPhase.Scanning);
                    return false;
                }

                return true;
            }, token);

            if (entryError is not null)
                return entryError;

            if (enumErr != 0)
                return Win32ErrorMapper.MapFailure(FileOperationKind.Move, enumErr, current, null, FileOperationPhase.Scanning);
        }

        return null;
    }
}
