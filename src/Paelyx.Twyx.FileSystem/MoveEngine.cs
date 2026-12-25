using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Operations;

namespace Paelyx.Twyx.FileSystem;

internal static partial class MoveEngine
{
    private const int ErrorNotSameDevice = 17;
    private const int ErrorAccessDenied = 5;
    private const int ErrorDirNotEmpty = 145;
    private const int ErrorHandleEof = 38;
    private const int ErrorFileNotFound = 2;

    private const uint GenericRead = 0x80000000;
    private const uint DeleteAccess = 0x00010000;
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareDelete = 0x00000004;
    private const uint OpenExisting = 3;
    private const uint FileFlagOpenReparsePoint = 0x00200000;
    private const uint FileFlagSequentialScan = 0x08000000;
    private const uint FileAttributeReadOnly = 0x00000001;
    private const uint FileAttributeDirectory = 0x00000010;
    private const uint FileAttributeReparsePoint = 0x00000400;

    private const int FileDispositionInfo = 4;
    private const int FindStreamInfoStandard = 0;
    private const int FindExInfoBasic = 1;
    private const int FindExSearchNameMatch = 0;

    public static FileOperationResult ExecuteMove(
        string sourcePath,
        string destinationPath,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token)
    {
        var displaySource = Win32PathHelper.ToDisplayPath(sourcePath);
        var displayDest = Win32PathHelper.ToDisplayPath(destinationPath);

        var precheck = CopyEngine.ValidatePreconditions(FileOperationKind.Move, displaySource, displayDest, out var sourceInspection);
        if (precheck is not null)
            return precheck;

        var sourceParent = PathComparison.GetParentPath(displaySource)!;
        var destParent = PathComparison.GetParentPath(displayDest)!;

        reportProgress(new FileOperationProgress(
            FileOperationKind.Move,
            FileOperationPhase.Moving,
            Path.GetFileName(displaySource),
            IsIndeterminate: true,
            CanCancel: false));

        var srcWin32 = Win32PathHelper.ToExtendedPath(displaySource);
        var dstWin32 = Win32PathHelper.ToExtendedPath(displayDest);

        // Attempt atomic same-volume move without overwrite or hidden copy.
        if (FileSystemOperations.MoveFileExW(srcWin32, dstWin32, dwFlags: 0))
        {
            return FileOperationResult.Success(
                FileOperationKind.Move,
                sourcePath: displaySource,
                targetPath: displayDest,
                refreshPlan: new OperationRefreshPlan(
                    [sourceParent, destParent],
                    SelectionKind: RefreshSelectionKind.KeepPositionAfterRemoval,
                    RenamedPath: new PathRename(displaySource, displayDest)));
        }

        var moveErr = Marshal.GetLastPInvokeError();
        if (moveErr != ErrorNotSameDevice)
            return FileSystemOperations.MapWin32Failure(FileOperationKind.Move, moveErr, displaySource, displayDest);

        // Confirmed cross-volume boundary!
        return ExecuteCrossVolumeMove(displaySource, displayDest, sourceInspection.IsDirectory, reportProgress, token);
    }

    internal static FileOperationResult ExecuteCrossVolumeMove(
        string displaySource,
        string displayDest,
        bool isDirectory,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token,
        Action<CopySnapshot>? beforeVerificationHook = null)
    {
        var sourceParent = PathComparison.GetParentPath(displaySource)!;
        var destParent = PathComparison.GetParentPath(displayDest)!;

        // Detect ReadOnly files in source BEFORE making any changes!
        var roCheck = FindFirstReadOnlyOrUnsupported(displaySource, isDirectory, token);
        if (roCheck is not null)
            return roCheck;

        // Step 1: Perform full F5 copy and publish copy before touching source.
        var copyExec = CopyEngine.ExecuteCopy(
            FileOperationKind.Move,
            displaySource,
            displayDest,
            reportProgress,
            token,
            captureSnapshot: true);

        if (!copyExec.Result.Succeeded || copyExec.Snapshot is null)
            return copyExec.Result;

        var snapshot = copyExec.Snapshot;
        beforeVerificationHook?.Invoke(snapshot);

        // Step 2 & 3: Verify each copied file on locked open handles and delete verified original handle.
        var totalRemovals = snapshot.Files.Count + snapshot.SourceDirectoriesBottomUp.Count;
        var removedCount = 0;
        var remaining = new List<string>();
        var totalVerifyBytes = snapshot.Files.Sum(static f => f.Size);
        long verifiedBytesSoFar = 0;
        string? failureReason = null;
        string? stoppedPath = null;
        var wasCancelled = false;

        for (var i = 0; i < snapshot.Files.Count; i++)
        {
            var file = snapshot.Files[i];
            if (token.IsCancellationRequested)
            {
                wasCancelled = true;
                failureReason = "Move cancelled while removing originals. The destination copy was kept intact.";
                stoppedPath = file.SourcePath;
                CollectRemaining(remaining, snapshot.Files, i, snapshot.SourceDirectoriesBottomUp, 0);
                break;
            }

            var verifyResult = VerifyAndDeleteSingleFile(
                file,
                verifiedBytesSoFar,
                totalVerifyBytes,
                reportProgress,
                token,
                out var fileFailReason);

            if (verifyResult != VerifyDeleteOutcome.Deleted)
            {
                wasCancelled = verifyResult == VerifyDeleteOutcome.Cancelled;
                failureReason = fileFailReason ?? "Source could not be verified and was preserved.";
                stoppedPath = file.SourcePath;
                CollectRemaining(remaining, snapshot.Files, i, snapshot.SourceDirectoriesBottomUp, 0);
                break;
            }

            verifiedBytesSoFar += file.Size;
            removedCount++;
            reportProgress(new FileOperationProgress(
                FileOperationKind.Move,
                FileOperationPhase.RemovingOriginals,
                Path.GetFileName(file.SourcePath),
                ItemsProcessed: removedCount,
                TotalItems: totalRemovals,
                IsIndeterminate: false,
                CanCancel: true));
        }

        // Step 4: Remove source directories bottom-up, only if empty and from original snapshot.
        if (failureReason is null)
        {
            for (var d = 0; d < snapshot.SourceDirectoriesBottomUp.Count; d++)
            {
                var dir = snapshot.SourceDirectoriesBottomUp[d];
                if (token.IsCancellationRequested)
                {
                    wasCancelled = true;
                    failureReason = "Move cancelled while removing original folders. The destination copy was kept intact.";
                    stoppedPath = dir;
                    CollectRemaining(remaining, snapshot.Files, snapshot.Files.Count, snapshot.SourceDirectoriesBottomUp, d);
                    break;
                }

                var extendedDir = Win32PathHelper.ToExtendedPath(dir);
                if (!RemoveDirectoryW(extendedDir))
                {
                    var err = Marshal.GetLastPInvokeError();
                    failureReason = err == ErrorDirNotEmpty
                        ? $"Original folder is not empty (new or preserved files remain): {dir}"
                        : $"Could not remove original folder '{dir}' (Win32 {err}: {Marshal.GetPInvokeErrorMessage(err)}).";
                    stoppedPath = dir;
                    CollectRemaining(remaining, snapshot.Files, snapshot.Files.Count, snapshot.SourceDirectoriesBottomUp, d);
                    break;
                }

                removedCount++;
                reportProgress(new FileOperationProgress(
                    FileOperationKind.Move,
                    FileOperationPhase.RemovingOriginals,
                    Path.GetFileName(dir),
                    ItemsProcessed: removedCount,
                    TotalItems: totalRemovals,
                    IsIndeterminate: false,
                    CanCancel: true));
            }
        }

        if (failureReason is not null)
        {
            return FileOperationResult.Failure(
                FileOperationKind.Move,
                FileOperationErrorCode.PartialCompletion,
                detail: $"{failureReason}\nDestination copy was preserved: {displayDest}",
                sourcePath: displaySource,
                targetPath: displayDest,
                refreshPlan: new OperationRefreshPlan(
                    [sourceParent, destParent],
                    SelectionKind: RefreshSelectionKind.PreserveCurrent),
                remainingPaths: remaining,
                deletedCount: removedCount,
                stoppedPath: stoppedPath,
                cancelled: wasCancelled);
        }

        return FileOperationResult.Success(
            FileOperationKind.Move,
            sourcePath: displaySource,
            targetPath: displayDest,
            refreshPlan: new OperationRefreshPlan(
                [sourceParent, destParent],
                SelectionKind: RefreshSelectionKind.KeepPositionAfterRemoval,
                RenamedPath: new PathRename(displaySource, displayDest)));
    }

    private static VerifyDeleteOutcome VerifyAndDeleteSingleFile(
        CopiedFileRecord record,
        long verifiedBytesBefore,
        long totalVerifyBytes,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token,
        out string? failureReason)
    {
        failureReason = null;
        var srcWin32 = Win32PathHelper.ToExtendedPath(record.SourcePath);
        var dstWin32 = Win32PathHelper.ToExtendedPath(record.DestinationPath);

        // Open BOTH handles with FILE_SHARE_READ only: prevents any writer or rename/delete substitution
        // while we verify identity, data, streams, and mark the source handle for deletion!
        using var srcHandle = CreateFileW(
            srcWin32,
            GenericRead | DeleteAccess,
            FileShareRead,
            0,
            OpenExisting,
            FileFlagOpenReparsePoint | FileFlagSequentialScan,
            0);

        if (srcHandle.IsInvalid)
        {
            var err = Marshal.GetLastPInvokeError();
            failureReason = $"Could not lock original file for verification/deletion ({Marshal.GetPInvokeErrorMessage(err)}): {record.SourcePath}";
            return VerifyDeleteOutcome.Failed;
        }

        using var dstHandle = CreateFileW(
            dstWin32,
            GenericRead,
            FileShareRead,
            0,
            OpenExisting,
            FileFlagOpenReparsePoint | FileFlagSequentialScan,
            0);

        if (dstHandle.IsInvalid)
        {
            var err = Marshal.GetLastPInvokeError();
            failureReason = $"Could not open copied file for verification ({Marshal.GetPInvokeErrorMessage(err)}): {record.DestinationPath}";
            return VerifyDeleteOutcome.Failed;
        }

        // Verify both handles still refer to the exact same object IDs captured at copy time!
        if (!FileIdentity.TryGetFromHandle(srcHandle, out var currentSrcId) ||
            !SameId(currentSrcId, record.SourceId))
        {
            failureReason = $"Original file was replaced or changed identity since copying: {record.SourcePath}";
            return VerifyDeleteOutcome.Failed;
        }

        if ((currentSrcId.Attributes & FileAttributeReadOnly) != 0)
        {
            failureReason = $"Original file is read-only and was preserved: {record.SourcePath}";
            return VerifyDeleteOutcome.Failed;
        }

        if (!FileIdentity.TryGetFromHandle(dstHandle, out var currentDstId) ||
            !SameId(currentDstId, record.DestinationId))
        {
            failureReason = $"Destination copy changed identity before verification: {record.DestinationPath}";
            return VerifyDeleteOutcome.Failed;
        }

        // Verify file sizes match snapshot and each other.
        if (!GetFileSizeEx(srcHandle, out var srcSize) ||
            !GetFileSizeEx(dstHandle, out var dstSize) ||
            srcSize != record.Size ||
            dstSize != record.Size)
        {
            failureReason = $"File size changed before cleanup: {record.SourcePath}";
            return VerifyDeleteOutcome.Failed;
        }

        // Full byte-for-byte comparison on the two open handles!
        var fileName = Path.GetFileName(record.SourcePath);
        var compareStatus = CompareOpenHandles(
            srcHandle,
            dstHandle,
            fileName,
            verifiedBytesBefore,
            totalVerifyBytes,
            reportProgress,
            token);

        if (compareStatus == CompareOutcome.Cancelled)
        {
            failureReason = "Verification cancelled. Destination copy and original file were both preserved.";
            return VerifyDeleteOutcome.Cancelled;
        }

        if (compareStatus != CompareOutcome.Equal)
        {
            failureReason = $"Content mismatch detected during verification; original preserved: {record.SourcePath}";
            return VerifyDeleteOutcome.Failed;
        }

        // Verify Alternate Data Streams (ADS) match if any exist!
        var adsStatus = VerifyAlternateDataStreams(srcWin32, dstWin32, token, out var adsReason);
        if (adsStatus == CompareOutcome.Cancelled)
        {
            failureReason = "Verification cancelled while checking alternate data streams. Original preserved.";
            return VerifyDeleteOutcome.Cancelled;
        }

        if (adsStatus != CompareOutcome.Equal)
        {
            failureReason = adsReason ?? $"Alternate data streams did not match; original preserved: {record.SourcePath}";
            return VerifyDeleteOutcome.Failed;
        }

        if (token.IsCancellationRequested)
        {
            failureReason = "Move cancelled before deleting original file.";
            return VerifyDeleteOutcome.Cancelled;
        }

        // Delete the verified open source handle directly (zero path re-lookup!).
        var disposition = new FileDispositionInfoStruct { DeleteFile = 1 };
        if (!SetFileInformationByHandle(srcHandle, FileDispositionInfo, ref disposition, sizeof(byte)))
        {
            var err = Marshal.GetLastPInvokeError();
            failureReason = $"Could not delete verified original file ({Marshal.GetPInvokeErrorMessage(err)}): {record.SourcePath}";
            return VerifyDeleteOutcome.Failed;
        }

        return VerifyDeleteOutcome.Deleted;
    }

    private static CompareOutcome CompareOpenHandles(
        SafeFileHandle srcHandle,
        SafeFileHandle dstHandle,
        string itemName,
        long verifiedBytesBefore,
        long totalVerifyBytes,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token)
    {
        const int bufferSize = 128 * 1024;
        var srcBuf = new byte[bufferSize];
        var dstBuf = new byte[bufferSize];
        long compared = 0;

        while (true)
        {
            if (token.IsCancellationRequested)
                return CompareOutcome.Cancelled;

            if (!ReadAllChunk(srcHandle, srcBuf, out var srcRead) ||
                !ReadAllChunk(dstHandle, dstBuf, out var dstRead))
                return CompareOutcome.Different;

            if (srcRead != dstRead)
                return CompareOutcome.Different;

            if (srcRead == 0)
                return CompareOutcome.Equal;

            if (!srcBuf.AsSpan(0, srcRead).SequenceEqual(dstBuf.AsSpan(0, dstRead)))
                return CompareOutcome.Different;

            compared += srcRead;
            reportProgress(new FileOperationProgress(
                FileOperationKind.Move,
                FileOperationPhase.Verifying,
                itemName,
                BytesProcessed: verifiedBytesBefore + compared,
                TotalBytes: totalVerifyBytes,
                IsIndeterminate: false,
                CanCancel: true));
        }
    }

    private static CompareOutcome VerifyAlternateDataStreams(
        string srcWin32,
        string dstWin32,
        CancellationToken token,
        out string? reason)
    {
        reason = null;
        var srcOk = TryEnumerateAlternateStreams(srcWin32, out var srcStreams, out _);
        var dstOk = TryEnumerateAlternateStreams(dstWin32, out var dstStreams, out _);
        if (!srcOk || !dstOk)
        {
            // Some filesystems (FAT32/exFAT) do not support ADS; if neither supports stream enumeration, skip ADS.
            if (!srcOk && !dstOk)
                return CompareOutcome.Equal;

            reason = "Could not enumerate alternate data streams for verification.";
            return CompareOutcome.Different;
        }

        if (srcStreams!.Count == 0 && dstStreams!.Count == 0)
            return CompareOutcome.Equal;

        if (srcStreams.Count != dstStreams!.Count)
        {
            reason = "Alternate data stream count differed between source and destination copy.";
            return CompareOutcome.Different;
        }

        foreach (var (streamName, srcSize) in srcStreams)
        {
            if (token.IsCancellationRequested)
                return CompareOutcome.Cancelled;

            if (!dstStreams.TryGetValue(streamName, out var dstSize) || dstSize != srcSize)
            {
                reason = $"Alternate data stream '{streamName}' differed between source and destination copy.";
                return CompareOutcome.Different;
            }

            using var srcAds = CreateFileW(srcWin32 + streamName, GenericRead, FileShareRead | FileShareDelete, 0, OpenExisting, FileFlagSequentialScan, 0);
            using var dstAds = CreateFileW(dstWin32 + streamName, GenericRead, FileShareRead, 0, OpenExisting, FileFlagSequentialScan, 0);
            if (srcAds.IsInvalid || dstAds.IsInvalid)
            {
                reason = $"Could not open alternate data stream '{streamName}' for verification.";
                return CompareOutcome.Different;
            }

            var status = CompareOpenHandles(srcAds, dstAds, streamName, 0, 0, _ => { }, token);
            if (status != CompareOutcome.Equal)
                return status;
        }

        return CompareOutcome.Equal;
    }

    private static bool TryEnumerateAlternateStreams(
        string win32Path,
        out Dictionary<string, long>? streams,
        out int error)
    {
        streams = null;
        error = 0;

        var handle = FindFirstStreamW(win32Path, FindStreamInfoStandard, out var data, 0);
        if (handle == new nint(-1))
        {
            error = Marshal.GetLastPInvokeError();
            if (error == ErrorHandleEof)
            {
                streams = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
                return true;
            }

            return false;
        }

        var map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        try
        {
            do
            {
                var name = ExtractStreamName(in data);
                if (!string.Equals(name, "::$DATA", StringComparison.OrdinalIgnoreCase) &&
                    name.EndsWith(":$DATA", StringComparison.OrdinalIgnoreCase))
                {
                    map[name] = data.StreamSize;
                }
            } while (FindNextStreamW(handle, out data));
        }
        finally
        {
            FindClose(handle);
        }

        streams = map;
        return true;
    }

    private static FileOperationResult? FindFirstReadOnlyOrUnsupported(
        string displaySource,
        bool isDirectory,
        CancellationToken token)
    {
        if (!isDirectory)
        {
            var info = ReparsePointInspector.Inspect(displaySource);
            if (info.IsReadOnly)
            {
                return FileOperationResult.Failure(
                    FileOperationKind.Move,
                    FileOperationErrorCode.ReadOnlyProtected,
                    $"Cannot move read-only file across volumes: {displaySource}",
                    sourcePath: displaySource);
            }

            return null;
        }

        var queue = new Queue<string>();
        queue.Enqueue(displaySource);
        while (queue.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            var current = queue.Dequeue();
            var search = Path.Combine(Win32PathHelper.ToExtendedPath(current), "*");
            var handle = FindFirstFileExW(search, FindExInfoBasic, out var data, FindExSearchNameMatch, 0, 0);
            if (handle == new nint(-1))
            {
                var err = Marshal.GetLastPInvokeError();
                if (err == ErrorFileNotFound)
                    continue;
                return FileSystemOperations.MapWin32Failure(FileOperationKind.Move, err, current, null);
            }

            try
            {
                do
                {
                    token.ThrowIfCancellationRequested();
                    var name = data.GetFileName();
                    if (name is "." or "..")
                        continue;

                    var fullChild = Path.Combine(current, name);
                    if ((data.dwFileAttributes & FileAttributeReparsePoint) != 0 &&
                        !ReparsePointInspector.IsSupportedTransparentReparseTag(data.dwReserved0))
                    {
                        return FileOperationResult.Failure(
                            FileOperationKind.Move,
                            FileOperationErrorCode.UnsupportedReparsePoint,
                            $"Unsupported link or reparse point: {fullChild}",
                            sourcePath: fullChild);
                    }

                    if ((data.dwFileAttributes & FileAttributeDirectory) != 0)
                    {
                        queue.Enqueue(fullChild);
                    }
                    else if ((data.dwFileAttributes & FileAttributeReadOnly) != 0)
                    {
                        return FileOperationResult.Failure(
                            FileOperationKind.Move,
                            FileOperationErrorCode.ReadOnlyProtected,
                            $"Cannot move read-only file across volumes: {fullChild}",
                            sourcePath: fullChild);
                    }
                } while (FindNextFileW(handle, out data));
            }
            finally
            {
                FindClose(handle);
            }
        }

        return null;
    }

    private static bool ReadAllChunk(SafeFileHandle handle, byte[] buffer, out int totalRead)
    {
        totalRead = 0;
        while (totalRead < buffer.Length)
        {
            if (!ReadFile(handle, ref buffer[totalRead], (uint)(buffer.Length - totalRead), out var bytesRead, 0))
                return false;

            if (bytesRead == 0)
                break;

            totalRead += (int)bytesRead;
        }

        return true;
    }

    private static bool SameId(FileObjectId a, FileObjectId b) =>
        a.VolumeSerialNumber == b.VolumeSerialNumber &&
        a.FileIndexHigh == b.FileIndexHigh &&
        a.FileIndexLow == b.FileIndexLow;

    private static void CollectRemaining(
        List<string> remaining,
        IReadOnlyList<CopiedFileRecord> files,
        int fileStartIndex,
        IReadOnlyList<string> dirs,
        int dirStartIndex)
    {
        for (var i = fileStartIndex; i < files.Count; i++)
            remaining.Add(files[i].SourcePath);
        for (var d = dirStartIndex; d < dirs.Count; d++)
            remaining.Add(dirs[d]);
    }

    private static unsafe string ExtractStreamName(in Win32FindStreamData data)
    {
        fixed (char* ptr = data.cStreamName)
        {
            return new string(ptr);
        }
    }

    private enum VerifyDeleteOutcome { Deleted, Failed, Cancelled }
    private enum CompareOutcome { Equal, Different, Cancelled }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileDispositionInfoStruct
    {
        public byte DeleteFile;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private unsafe struct Win32FindStreamData
    {
        public long StreamSize;
        public fixed char cStreamName[296];
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        nint lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        nint hTemplateFile);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileSizeEx(SafeFileHandle hFile, out long lpFileSize);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ReadFile(
        SafeFileHandle hFile,
        ref byte lpBuffer,
        uint nNumberOfBytesToRead,
        out uint lpNumberOfBytesRead,
        nint lpOverlapped);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetFileInformationByHandle(
        SafeFileHandle hFile,
        int fileInformationClass,
        ref FileDispositionInfoStruct lpFileInformation,
        uint dwBufferSize);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RemoveDirectoryW(string lpPathName);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial nint FindFirstStreamW(
        string lpFileName,
        int infoLevel,
        out Win32FindStreamData lpFindStreamData,
        uint dwFlags);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FindNextStreamW(nint hFindStream, out Win32FindStreamData lpFindStreamData);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial nint FindFirstFileExW(
        string lpFileName,
        int fInfoLevelId,
        out Win32FindDataW lpFindFileData,
        int fSearchOp,
        nint lpSearchFilter,
        uint dwAdditionalFlags);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FindNextFileW(nint hFindFile, out Win32FindDataW lpFindFileData);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FindClose(nint hFindFile);
}
