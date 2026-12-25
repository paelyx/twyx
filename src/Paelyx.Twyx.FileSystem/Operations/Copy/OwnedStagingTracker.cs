using System.Runtime.InteropServices;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.FileSystem.Inspection;
using Paelyx.Twyx.FileSystem.Interop;

namespace Paelyx.Twyx.FileSystem.Operations.Copy;

internal sealed class OwnedStagingTracker
{
    private readonly List<OwnedEntry> _created = [];

    public FileObjectId? RootDirectoryId { get; private set; }

    public (string? StagingPath, FileOperationResult? Error) AllocateRoot(
        FileOperationKind kind,
        string destParent,
        bool isDirectory,
        string displaySource,
        string displayDest)
    {
        for (var attempt = 0; attempt < 16; attempt++)
        {
            var candidate = Path.Combine(destParent, Win32PathHelper.GenerateTempName());
            if (ReparsePointInspector.Inspect(candidate).Exists)
                continue;

            if (!isDirectory)
                return (candidate, null);

            var candidateWin32 = Win32PathHelper.ToExtendedPath(candidate);
            if (Kernel32.CreateDirectoryW(candidateWin32, 0))
            {
                if (!FileIdentity.TryGet(candidate, out var id))
                {
                    var idErr = Marshal.GetLastPInvokeError();
                    return (null, Win32ErrorMapper.MapFailure(
                        kind,
                        idErr == 0 ? Win32Constants.ErrorAccessDenied : idErr,
                        displaySource,
                        displayDest,
                        FileOperationPhase.Copying));
                }

                RecordCreated(candidate, id, isDirectory: true, isRoot: true);
                return (candidate, null);
            }

            var err = Marshal.GetLastPInvokeError();
            if (err is Win32Constants.ErrorAlreadyExists or Win32Constants.ErrorFileExists)
                continue;

            return (null, Win32ErrorMapper.MapFailure(kind, err, displaySource, displayDest, FileOperationPhase.Copying));
        }

        return (null, FileOperationResult.Failure(
            kind,
            FileOperationErrorCode.IoError,
            sourcePath: displaySource,
            targetPath: displayDest,
            failedPhase: FileOperationPhase.Copying));
    }

    public void RecordCreated(string fullPath, FileObjectId id, bool isDirectory, bool isRoot = false)
    {
        if (isRoot && isDirectory)
            RootDirectoryId = id;
        _created.Add(new OwnedEntry(fullPath, id, isDirectory));
    }

    /// <summary>
    /// Deletes ONLY objects explicitly created by Twyx, in reverse creation order (leaves to root),
    /// verifying FileObjectId and non-reparse status on an open handle before clearing ReadOnly or deleting.
    /// Never traverses unknown entries, never follows junctions, and leaves foreign items intact.
    /// </summary>
    public string? CleanupAllOwned()
    {
        string? firstFailedPath = null;

        for (var i = _created.Count - 1; i >= 0; i--)
        {
            var entry = _created[i];
            if (!TryDeleteOwnedEntry(entry))
                firstFailedPath ??= entry.FullPath;
        }

        return firstFailedPath;
    }

    private static bool TryDeleteOwnedEntry(OwnedEntry entry)
    {
        var extended = Win32PathHelper.ToExtendedPath(entry.FullPath);
        var flags = Win32Constants.FileFlagOpenReparsePoint |
                    (entry.IsDirectory ? Win32Constants.FileFlagBackupSemantics : 0u);

        using var handle = Kernel32.CreateFileW(
            extended,
            Win32Constants.DeleteAccess | Win32Constants.FileReadAttributes | Win32Constants.FileWriteAttributes,
            Win32Constants.FileShareRead,
            0,
            Win32Constants.OpenExisting,
            flags,
            0);

        if (handle.IsInvalid)
            return Marshal.GetLastPInvokeError() == Win32Constants.ErrorFileNotFound;

        if (!FileIdentity.TryGetFromHandle(handle, out var currentId))
            return false;

        // Never touch an object whose identity changed or became a reparse point.
        if (!FileIdentity.SameId(currentId, entry.Id) ||
            (currentId.Attributes & Win32Constants.FileAttributeReparsePoint) != 0)
            return false;

        var isCurrentlyDir = (currentId.Attributes & Win32Constants.FileAttributeDirectory) != 0;
        if (isCurrentlyDir != entry.IsDirectory)
            return false;

        // Clear ReadOnly ONLY on our verified owned temporary handle.
        if (!FileHandleOperations.TryClearReadOnly(handle, currentId.Attributes, out _))
            return false;

        // Delete the verified handle directly (for directories, only succeeds if empty).
        return FileHandleOperations.TryMarkForDeletion(handle, out _);
    }

    private readonly record struct OwnedEntry(string FullPath, FileObjectId Id, bool IsDirectory);
}
