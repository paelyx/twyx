using System.Runtime.InteropServices;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.FileSystem.Inspection;
using Paelyx.Twyx.FileSystem.Interop;

namespace Paelyx.Twyx.FileSystem.Operations.Copy;

internal sealed class OwnedStagingTracker
{
    private readonly List<OwnedEntry> _created = [];
    private readonly Dictionary<string, OwnedEntry> _byPath = new(StringComparer.Ordinal);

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
        var entry = new OwnedEntry(fullPath, id, isDirectory);
        _created.Add(entry);
        _byPath.Add(fullPath, entry);
    }

    // The parent of the staging root is already pinned for the whole transfer.
    public bool HoldParents(string path, DirectoryGuard guard, bool skipRoot = false)
    {
        if (_created.Count == 0 || path == _created[0].FullPath)
            return true;

        var chain = new Stack<OwnedEntry>();
        while (path != _created[0].FullPath)
        {
            if (Path.GetDirectoryName(path) is not { } parent ||
                !_byPath.TryGetValue(parent, out var entry) || !entry.IsDirectory)
                return false;

            if (!skipRoot || parent != _created[0].FullPath)
                chain.Push(entry);
            path = parent;
        }

        while (chain.TryPop(out var dir))
        {
            if (guard.Hold(dir.FullPath, out var id, allowWrite: false) != FileOperationErrorCode.None || !Matches(dir, id))
                return false;
        }

        return true;
    }

    private static bool Matches(OwnedEntry entry, FileObjectId id) =>
        FileIdentity.SameId(entry.Id, id) &&
        ((id.Attributes & Win32Constants.FileAttributeDirectory) != 0) == entry.IsDirectory &&
        (id.Attributes & Win32Constants.FileAttributeReparsePoint) == 0;

    public FileOperationResult? Publish(FileOperationKind kind, string source, string destination, CancellationToken token)
    {
        FileOperationResult Mismatch() => FileOperationResult.Failure(kind, FileOperationErrorCode.VerificationMismatch,
            sourcePath: source, targetPath: destination, failedPhase: FileOperationPhase.Copying);

        if (_created.Count == 0)
            return Mismatch();

        var root = _created[0];
        using var handle = FileIdentity.OpenForRename(root.FullPath, allowWrite: false);
        if (handle.IsInvalid || !FileIdentity.TryGetFromHandle(handle, out var id) || !Matches(root, id))
            return Mismatch();

        if (root.IsDirectory && !VerifyContents(root, token))
            return Mismatch();

        token.ThrowIfCancellationRequested();
        var error = Kernel32.RenameWithoutReplace(handle, destination);
        return error == 0 ? null : Win32ErrorMapper.MapFailure(kind, error, source, destination, FileOperationPhase.Copying);
    }

    private bool VerifyContents(OwnedEntry root, CancellationToken token)
    {
        // Keep the rename handle on the root. Descendant handles must close before a Windows directory rename.
        var pending = new Stack<OwnedEntry>();
        pending.Push(root);
        var seen = 1;
        while (pending.TryPop(out var dir))
        {
            token.ThrowIfCancellationRequested();
            using var guard = new DirectoryGuard();
            if (dir != root && !HoldParents(dir.FullPath, guard, skipRoot: true))
                return false;
            if (dir != root && (guard.Hold(dir.FullPath, out var id, allowWrite: false) != FileOperationErrorCode.None || !Matches(dir, id)))
                return false;

            var mismatch = false;
            var error = Win32DirectoryEnumerator.Enumerate(dir.FullPath, data =>
            {
                var path = Path.Combine(dir.FullPath, data.GetFileName());
                if (!_byPath.TryGetValue(path, out var child) ||
                    !FileIdentity.TryGet(path, out var current) || !Matches(child, current))
                {
                    mismatch = true;
                    return false;
                }

                seen++;
                if (child.IsDirectory)
                    pending.Push(child);
                return true;
            }, token);

            if (error != 0 || mismatch)
                return false;
        }

        return seen == _created.Count;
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
            using var guard = new DirectoryGuard();
            if (!HoldParents(entry.FullPath, guard) || !TryDeleteOwnedEntry(entry))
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

        if (!Matches(entry, currentId))
            return false;

        // Clear ReadOnly ONLY on our verified owned temporary handle.
        if (!FileHandleOperations.TryClearReadOnly(handle, currentId.Attributes, out _))
            return false;

        // Delete the verified handle directly (for directories, only succeeds if empty).
        return FileHandleOperations.TryMarkForDeletion(handle, out _);
    }

    private readonly record struct OwnedEntry(string FullPath, FileObjectId Id, bool IsDirectory);
}
