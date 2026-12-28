using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.FileSystem.Inspection;
using Paelyx.Twyx.FileSystem.Interop;
using Paelyx.Twyx.FileSystem.Operations.Copy;

namespace Paelyx.Twyx.FileSystem.Operations.Move;

internal static class VerifiedFileRemover
{
    public const int CompareBufferSize = 128 * 1024;

    public static VerifiedFileRemovalOutcome VerifyAndDelete(
        CopiedFileRecord record,
        long verifiedBytesBefore,
        long totalVerifyBytes,
        ref byte[]? srcBuf,
        ref byte[]? dstBuf,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token,
        out int? win32Error,
        out string? invalidatedSource)
    {
        win32Error = null;
        invalidatedSource = null;
        using var parents = new DirectoryGuard();
        if (record.Parent is not null &&
            (record.Parent.VerifyAndHold(parents, destination: false, out invalidatedSource) is not null ||
             record.Parent.VerifyAndHold(parents, destination: true, out _) is not null))
        {
            if (parents.OpenError != 0)
                win32Error = parents.OpenError;
            return VerifiedFileRemovalOutcome.Failed;
        }

        var srcWin32 = Win32PathHelper.ToExtendedPath(record.SourcePath);
        var dstWin32 = Win32PathHelper.ToExtendedPath(record.DestinationPath);

        // Open BOTH primary data stream handles with FILE_SHARE_READ only:
        // prevents writers and rename/delete substitution while verifying and deleting.
        using var srcHandle = Kernel32.CreateFileW(
            srcWin32,
            Win32Constants.GenericRead | Win32Constants.DeleteAccess,
            Win32Constants.FileShareRead,
            0,
            Win32Constants.OpenExisting,
            Win32Constants.FileFlagOpenReparsePoint | Win32Constants.FileFlagSequentialScan,
            0);

        if (srcHandle.IsInvalid)
        {
            win32Error = Marshal.GetLastPInvokeError();
            if (Win32ErrorMapper.IsMissing(win32Error))
                invalidatedSource = record.SourcePath;
            return VerifiedFileRemovalOutcome.Failed;
        }

        using var dstHandle = Kernel32.CreateFileW(
            dstWin32,
            Win32Constants.GenericRead,
            Win32Constants.FileShareRead,
            0,
            Win32Constants.OpenExisting,
            Win32Constants.FileFlagOpenReparsePoint | Win32Constants.FileFlagSequentialScan,
            0);

        if (dstHandle.IsInvalid)
        {
            win32Error = Marshal.GetLastPInvokeError();
            return VerifiedFileRemovalOutcome.Failed;
        }

        // Verify both handles still refer to the exact same object IDs captured at copy time.
        var identified = FileIdentity.TryGetFromHandle(srcHandle, out var currentSrcId);
        var replaced = identified && !FileIdentity.SameId(currentSrcId, record.SourceId);
        if (replaced)
            invalidatedSource = record.SourcePath;
        if (!identified || replaced ||
            (currentSrcId.Attributes & Win32Constants.FileAttributeDirectory) != 0 ||
            !DirectoryGuard.IsSupported(record.SourcePath, currentSrcId) ||
            (currentSrcId.Attributes & Win32Constants.FileAttributeReadOnly) != 0)
        {
            return VerifiedFileRemovalOutcome.Failed;
        }

        if (!FileIdentity.TryGetFromHandle(dstHandle, out var currentDstId) ||
            !FileIdentity.SameId(currentDstId, record.DestinationId) ||
            (currentDstId.Attributes & Win32Constants.FileAttributeDirectory) != 0 ||
            !DirectoryGuard.IsSupported(record.DestinationPath, currentDstId))
        {
            return VerifiedFileRemovalOutcome.Failed;
        }

        if (!Kernel32.GetFileSizeEx(srcHandle, out var srcSize) ||
            !Kernel32.GetFileSizeEx(dstHandle, out var dstSize) ||
            srcSize != record.Size ||
            dstSize != record.Size)
        {
            return VerifiedFileRemovalOutcome.Failed;
        }

        // Full byte-for-byte comparison on the two open handles (zero allocation for empty files).
        if (srcSize > 0)
        {
            srcBuf ??= new byte[CompareBufferSize];
            dstBuf ??= new byte[CompareBufferSize];

            var fileName = Path.GetFileName(record.SourcePath);
            var compareStatus = CompareOpenHandles(
                srcHandle,
                dstHandle,
                srcBuf,
                dstBuf,
                fileName,
                verifiedBytesBefore,
                totalVerifyBytes,
                reportProgress,
                token);

            if (compareStatus == StreamCompareOutcome.Cancelled)
                return VerifiedFileRemovalOutcome.Cancelled;

            if (compareStatus != StreamCompareOutcome.Equal)
                return VerifiedFileRemovalOutcome.Failed;
        }

        // Verify Alternate Data Streams AND keep all verified ADS handles open (blocking writes)
        // until AFTER SetFileInformationByHandle(FileDispositionInfo) marks the source for deletion.
        var heldStreamHandles = new List<SafeFileHandle>();
        try
        {
            var adsStatus = VerifyAndLockAlternateDataStreams(
                record.SourcePath,
                record.DestinationPath,
                srcWin32,
                dstWin32,
                ref srcBuf,
                ref dstBuf,
                heldStreamHandles,
                token,
                out var adsWin32);

            if (adsStatus == StreamCompareOutcome.Cancelled)
                return VerifiedFileRemovalOutcome.Cancelled;

            if (adsStatus != StreamCompareOutcome.Equal)
            {
                win32Error = adsWin32;
                return VerifiedFileRemovalOutcome.Failed;
            }

            if (token.IsCancellationRequested)
                return VerifiedFileRemovalOutcome.Cancelled;

            // Delete the verified open source handle directly (zero path re-lookup).
            if (!FileHandleOperations.TryMarkForDeletion(srcHandle, out var delErr))
            {
                win32Error = delErr;
                return VerifiedFileRemovalOutcome.RemovalFailed;
            }

            return VerifiedFileRemovalOutcome.Deleted;
        }
        finally
        {
            foreach (var h in heldStreamHandles)
                h.Dispose();
        }
    }

    internal static StreamCompareOutcome CompareStreamSets(
        StreamEnumerationResult srcStreams,
        StreamEnumerationResult dstStreams,
        out int? win32Error)
    {
        win32Error = null;

        // Any actual enumeration error MUST preserve the original.
        if (srcStreams.Status == StreamEnumerationStatus.Error)
        {
            win32Error = srcStreams.Win32Error;
            return StreamCompareOutcome.Different;
        }

        if (dstStreams.Status == StreamEnumerationStatus.Error)
        {
            win32Error = dstStreams.Win32Error;
            return StreamCompareOutcome.Different;
        }

        if (srcStreams.Status == StreamEnumerationStatus.UnsupportedByFileSystem &&
            dstStreams.Status == StreamEnumerationStatus.UnsupportedByFileSystem)
        {
            return StreamCompareOutcome.Equal;
        }

        if (srcStreams.Status == StreamEnumerationStatus.UnsupportedByFileSystem)
            return dstStreams.AlternateStreams.Count == 0 ? StreamCompareOutcome.Equal : StreamCompareOutcome.Different;

        if (dstStreams.Status == StreamEnumerationStatus.UnsupportedByFileSystem)
            return srcStreams.AlternateStreams.Count == 0 ? StreamCompareOutcome.Equal : StreamCompareOutcome.Different;

        if (srcStreams.AlternateStreams.Count != dstStreams.AlternateStreams.Count)
            return StreamCompareOutcome.Different;

        foreach (var (name, size) in srcStreams.AlternateStreams)
        {
            if (!dstStreams.AlternateStreams.TryGetValue(name, out var dstSize) || dstSize != size)
                return StreamCompareOutcome.Different;
        }

        return StreamCompareOutcome.Equal;
    }

    private static StreamCompareOutcome VerifyAndLockAlternateDataStreams(
        string displaySource,
        string displayDest,
        string srcWin32,
        string dstWin32,
        ref byte[]? srcBuf,
        ref byte[]? dstBuf,
        List<SafeFileHandle> heldHandles,
        CancellationToken token,
        out int? win32Error)
    {
        var srcStreams = StreamInspector.EnumerateAlternateDataStreams(displaySource);
        var dstStreams = StreamInspector.EnumerateAlternateDataStreams(displayDest);

        var setOutcome = CompareStreamSets(srcStreams, dstStreams, out win32Error);
        if (setOutcome != StreamCompareOutcome.Equal)
            return setOutcome;

        if (srcStreams.AlternateStreams.Count == 0)
            return StreamCompareOutcome.Equal;

        foreach (var (streamName, streamSize) in srcStreams.AlternateStreams)
        {
            if (token.IsCancellationRequested)
                return StreamCompareOutcome.Cancelled;

            // Open with FILE_SHARE_READ | FILE_SHARE_DELETE on source (shares with our own DeleteAccess on srcHandle,
            // while still blocking any external writer via absent FILE_SHARE_WRITE).
            var srcAds = Kernel32.CreateFileW(
                srcWin32 + streamName,
                Win32Constants.GenericRead,
                Win32Constants.FileShareRead | Win32Constants.FileShareDelete,
                0,
                Win32Constants.OpenExisting,
                Win32Constants.FileFlagSequentialScan,
                0);
            if (srcAds.IsInvalid)
            {
                win32Error = Marshal.GetLastPInvokeError();
                srcAds.Dispose();
                return StreamCompareOutcome.Different;
            }

            heldHandles.Add(srcAds);

            var dstAds = Kernel32.CreateFileW(
                dstWin32 + streamName,
                Win32Constants.GenericRead,
                Win32Constants.FileShareRead,
                0,
                Win32Constants.OpenExisting,
                Win32Constants.FileFlagSequentialScan,
                0);
            if (dstAds.IsInvalid)
            {
                win32Error = Marshal.GetLastPInvokeError();
                dstAds.Dispose();
                return StreamCompareOutcome.Different;
            }

            heldHandles.Add(dstAds);

            if (!Kernel32.GetFileSizeEx(srcAds, out var actualSrcAdsSize) ||
                !Kernel32.GetFileSizeEx(dstAds, out var actualDstAdsSize) ||
                actualSrcAdsSize != streamSize ||
                actualDstAdsSize != streamSize)
            {
                return StreamCompareOutcome.Different;
            }

            if (streamSize > 0)
            {
                srcBuf ??= new byte[CompareBufferSize];
                dstBuf ??= new byte[CompareBufferSize];

                var status = CompareOpenHandles(srcAds, dstAds, srcBuf, dstBuf, streamName, 0, 0, _ => { }, token);
                if (status != StreamCompareOutcome.Equal)
                    return status;
            }
        }

        // Re-enumerate streams after all known streams are locked to ensure no new ADS appeared concurrently.
        var recheck = StreamInspector.EnumerateAlternateDataStreams(displaySource);
        if (recheck.Status != StreamEnumerationStatus.Ok ||
            recheck.AlternateStreams.Count != srcStreams.AlternateStreams.Count)
        {
            return StreamCompareOutcome.Different;
        }

        return StreamCompareOutcome.Equal;
    }

    private static StreamCompareOutcome CompareOpenHandles(
        SafeFileHandle srcHandle,
        SafeFileHandle dstHandle,
        byte[] srcBuf,
        byte[] dstBuf,
        string itemName,
        long verifiedBytesBefore,
        long totalVerifyBytes,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token)
    {
        long compared = 0;

        while (true)
        {
            if (token.IsCancellationRequested)
                return StreamCompareOutcome.Cancelled;

            if (!FileHandleOperations.ReadAllChunk(srcHandle, srcBuf, out var srcRead) ||
                !FileHandleOperations.ReadAllChunk(dstHandle, dstBuf, out var dstRead))
                return StreamCompareOutcome.Different;

            if (srcRead != dstRead)
                return StreamCompareOutcome.Different;

            if (srcRead == 0)
                return StreamCompareOutcome.Equal;

            if (!srcBuf.AsSpan(0, srcRead).SequenceEqual(dstBuf.AsSpan(0, dstRead)))
                return StreamCompareOutcome.Different;

            compared += srcRead;
            if (totalVerifyBytes > 0)
            {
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
    }
}
