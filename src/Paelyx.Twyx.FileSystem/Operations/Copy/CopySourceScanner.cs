using System.Runtime.InteropServices;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Application.Paths;
using Paelyx.Twyx.FileSystem.Inspection;
using Paelyx.Twyx.FileSystem.Interop;

namespace Paelyx.Twyx.FileSystem.Operations.Copy;

internal static class CopySourceScanner
{
    public static CopyScanResult Scan(
        FileOperationKind kind,
        string displaySource,
        bool isDirectory,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token)
    {
        var files = new List<ScannedFile>();
        var dirs = new List<ScannedDirectory>();
        long totalBytes = 0;

        if (!isDirectory)
        {
            token.ThrowIfCancellationRequested();
            if (!TryInspectFileMetadata(displaySource, out var size, out var lastWrite, out var id, out var isRo, out var metaErr))
                return CopyScanResult.Failed(Win32ErrorMapper.MapFailure(kind, metaErr, displaySource, null, FileOperationPhase.Scanning));

            files.Add(new ScannedFile(displaySource, "", Path.GetFileName(displaySource), size, lastWrite, id, isRo));
            return new CopyScanResult(files, dirs, size, null);
        }

        if (!FileIdentity.TryGet(displaySource, out var rootId))
        {
            var err = Marshal.GetLastPInvokeError();
            return CopyScanResult.Failed(
                Win32ErrorMapper.MapFailure(kind, err == 0 ? Win32Constants.ErrorAccessDenied : err, displaySource, null, FileOperationPhase.Scanning));
        }

        var queue = new Queue<(string FullPath, string RelativePath, int Depth)>();
        dirs.Add(new ScannedDirectory(displaySource, "", PathComparison.GetEntryName(displaySource), 0, rootId));
        queue.Enqueue((displaySource, "", 0));

        while (queue.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            var (currentDir, currentRel, depth) = queue.Dequeue();
            FileOperationResult? entryError = null;

            var enumErr = Win32DirectoryEnumerator.Enumerate(currentDir, data =>
            {
                var name = data.GetFileName();
                var fullChild = Path.Combine(currentDir, name);
                var relChild = currentRel.Length == 0 ? name : Path.Combine(currentRel, name);
                var attrs = data.dwFileAttributes;

                if (ReparsePointInspector.IsUnsupportedReparseEntry(in data))
                {
                    entryError = FileOperationResult.Failure(
                        kind,
                        FileOperationErrorCode.UnsupportedReparsePoint,
                        sourcePath: fullChild,
                        failedPhase: FileOperationPhase.Scanning);
                    return false;
                }

                if (!FileIdentity.TryGet(fullChild, out var childId))
                {
                    var idErr = Marshal.GetLastPInvokeError();
                    entryError = Win32ErrorMapper.MapFailure(
                        kind,
                        idErr == 0 ? Win32Constants.ErrorAccessDenied : idErr,
                        fullChild,
                        null,
                        FileOperationPhase.Scanning);
                    return false;
                }

                if ((attrs & Win32Constants.FileAttributeDirectory) != 0)
                {
                    dirs.Add(new ScannedDirectory(fullChild, relChild, name, depth + 1, childId));
                    queue.Enqueue((fullChild, relChild, depth + 1));
                }
                else
                {
                    var size = data.FileSize;
                    var lastWrite = data.ftLastWriteTime.ToDateTimeUtc();
                    var isRo = (attrs & Win32Constants.FileAttributeReadOnly) != 0;
                    files.Add(new ScannedFile(fullChild, relChild, name, size, lastWrite, childId, isRo));
                    totalBytes += size;
                }

                reportProgress(new FileOperationProgress(
                    kind,
                    FileOperationPhase.Scanning,
                    TotalItems: dirs.Count + files.Count,
                    IsIndeterminate: true,
                    CanCancel: true));
                return true;
            }, token);

            if (entryError is not null)
                return CopyScanResult.Failed(entryError);

            if (enumErr != 0)
                return CopyScanResult.Failed(Win32ErrorMapper.MapFailure(kind, enumErr, currentDir, null, FileOperationPhase.Scanning));
        }

        return new CopyScanResult(files, dirs, totalBytes, null);
    }

    private static bool TryInspectFileMetadata(
        string path,
        out long size,
        out DateTime lastWriteUtc,
        out FileObjectId id,
        out bool isReadOnly,
        out int error)
    {
        size = 0;
        lastWriteUtc = default;
        id = default;
        isReadOnly = false;
        error = 0;

        var query = Win32PathHelper.TrimTrailingSeparatorForFind(Win32PathHelper.ToExtendedPath(path));
        var handle = Kernel32.FindFirstFileExW(
            query,
            Win32Constants.FindExInfoBasic,
            out var data,
            Win32Constants.FindExSearchNameMatch,
            0,
            0);

        if (handle == Win32Constants.InvalidHandleValue)
        {
            error = Marshal.GetLastPInvokeError();
            return false;
        }

        Kernel32.FindClose(handle);
        size = data.FileSize;
        lastWriteUtc = data.ftLastWriteTime.ToDateTimeUtc();
        isReadOnly = (data.dwFileAttributes & Win32Constants.FileAttributeReadOnly) != 0;

        if (!FileIdentity.TryGet(path, out id))
        {
            error = Marshal.GetLastPInvokeError();
            if (error == 0)
                error = Win32Constants.ErrorAccessDenied;
            return false;
        }

        return true;
    }
}
