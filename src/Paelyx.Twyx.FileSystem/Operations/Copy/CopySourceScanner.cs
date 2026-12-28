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
        FileObjectId rootId,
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
                return CopyScanResult.Failed(Win32ErrorMapper.MapFailure(kind, metaErr, displaySource, null, FileOperationPhase.Scanning)
                    with
                { SourceInvalidated = Win32ErrorMapper.IsMissing(metaErr) });

            if (!FileIdentity.SameId(id, rootId))
                return CopyScanResult.Failed(FileOperationResult.Failure(kind, FileOperationErrorCode.VerificationMismatch, sourcePath: displaySource, sourceInvalidated: true));
            if (kind == FileOperationKind.Move && isRo)
                return CopyScanResult.Failed(FileOperationResult.Failure(kind, FileOperationErrorCode.ReadOnlyProtected, sourcePath: displaySource));

            files.Add(new ScannedFile(displaySource, "", Path.GetFileName(displaySource), size, lastWrite, id, isRo));
            return new CopyScanResult(files, dirs, size, null);
        }

        void ReportScan() => reportProgress(new FileOperationProgress(
            kind, FileOperationPhase.Scanning, TotalItems: dirs.Count + files.Count, IsIndeterminate: true, CanCancel: true));

        dirs.Add(new ScannedDirectory(displaySource, "", PathComparison.GetEntryName(displaySource), 0, rootId));
        for (var i = 0; i < dirs.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            using (var guard = new DirectoryGuard())
            {
                var current = dirs[i];
                if (current.VerifyAndHold(guard, kind, FileOperationPhase.Scanning) is { } changed)
                    return CopyScanResult.Failed(changed);

                var streams = StreamInspector.EnumerateAlternateDataStreams(current.FullPath);
                if (streams.Status == StreamEnumerationStatus.Error)
                    return CopyScanResult.Failed(Win32ErrorMapper.MapFailure(
                        kind, streams.Win32Error, current.FullPath, null, FileOperationPhase.Scanning));
                if (streams.Status == StreamEnumerationStatus.Ok && streams.AlternateStreams.Count > 0)
                    return CopyScanResult.Failed(FileOperationResult.Failure(
                        kind, FileOperationErrorCode.UnsupportedDirectoryStreams, sourcePath: current.FullPath,
                        failedPhase: FileOperationPhase.Scanning));

                if (ScanChildren(current) is { } failure)
                    return CopyScanResult.Failed(failure);
            }

            ReportScan();
        }

        return new CopyScanResult(files, dirs, totalBytes, null);

        FileOperationResult? ScanChildren(ScannedDirectory current)
        {
            var currentDir = current.FullPath;
            var currentRel = current.RelativePath;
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

                if (!FileIdentity.TryGet(fullChild, out var childId, out var idErr))
                {
                    entryError = Win32ErrorMapper.MapFailure(
                        kind,
                        idErr == 0 ? Win32Constants.ErrorAccessDenied : idErr,
                        fullChild,
                        null,
                        FileOperationPhase.Scanning)
                        .WithInvalidatedSource(Win32ErrorMapper.IsMissing(idErr) ? fullChild : null, isRoot: false);
                    return false;
                }

                if (((attrs ^ childId.Attributes) & Win32Constants.FileAttributeDirectory) != 0 ||
                    !DirectoryGuard.IsSupported(fullChild, childId))
                {
                    entryError = FileOperationResult.Failure(
                        kind, FileOperationErrorCode.VerificationMismatch, sourcePath: fullChild, failedPhase: FileOperationPhase.Scanning);
                    return false;
                }

                if ((attrs & Win32Constants.FileAttributeDirectory) != 0)
                {
                    dirs.Add(new ScannedDirectory(fullChild, relChild, name, current.Depth + 1, childId, current));
                }
                else
                {
                    var size = data.FileSize;
                    var lastWrite = data.ftLastWriteTime.ToDateTimeUtc();
                    var isRo = (attrs & Win32Constants.FileAttributeReadOnly) != 0;
                    if (kind == FileOperationKind.Move && isRo)
                    {
                        entryError = FileOperationResult.Failure(
                            kind, FileOperationErrorCode.ReadOnlyProtected, sourcePath: fullChild, failedPhase: FileOperationPhase.Scanning);
                        return false;
                    }

                    files.Add(new ScannedFile(fullChild, relChild, name, size, lastWrite, childId, isRo, current));
                    totalBytes += size;
                }

                if ((files.Count + dirs.Count) % 128 == 0)
                    ReportScan();
                return true;
            }, token);

            return entryError ?? (enumErr == 0 ? null :
                Win32ErrorMapper.MapFailure(kind, enumErr, currentDir, null, FileOperationPhase.Scanning));
        }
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
