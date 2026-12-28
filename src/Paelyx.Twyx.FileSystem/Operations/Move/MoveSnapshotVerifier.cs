using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.FileSystem.Inspection;
using Paelyx.Twyx.FileSystem.Interop;
using Paelyx.Twyx.FileSystem.Operations.Copy;

namespace Paelyx.Twyx.FileSystem.Operations.Move;

internal static class MoveSnapshotVerifier
{
    public static bool IsSourceRootInvalidated(CopySnapshot snapshot)
    {
        var rootId = snapshot.SourceIsDirectory
            ? snapshot.DirectoriesBottomUp[^1].SourceId
            : snapshot.Files[0].SourceId;
        Matches(snapshot.SourceRootPath, rootId, snapshot.SourceIsDirectory, out var invalidated);
        return invalidated;
    }

    // Walk only directories whose identities match the snapshot, starting at the root.
    // Removing each observed name detects both unexpected entries and missing children.
    public static string? FindMismatch(CopySnapshot snapshot, bool destination, CancellationToken token, out string? invalidatedSource)
    {
        invalidatedSource = null;
        var expected = new Dictionary<string, (FileObjectId Id, CopiedFileRecord? File)>(StringComparer.Ordinal);
        foreach (var dir in snapshot.DirectoriesBottomUp)
        {
            token.ThrowIfCancellationRequested();
            expected.Add(
                destination ? dir.DestinationPath : dir.SourcePath,
                (destination ? dir.DestinationId : dir.SourceId, null));
        }

        foreach (var file in snapshot.Files)
        {
            token.ThrowIfCancellationRequested();
            expected.Add(
                destination ? file.DestinationPath : file.SourcePath,
                (destination ? file.DestinationId : file.SourceId, file));
        }

        var root = destination ? snapshot.DestinationRootPath : snapshot.SourceRootPath;
        if (!expected.Remove(root, out var rootEntry))
            return root;
        if (!Matches(root, rootEntry.Id, snapshot.SourceIsDirectory, out var invalidated))
        {
            if (!destination && invalidated)
                invalidatedSource = root;
            return root;
        }

        foreach (var dir in snapshot.DirectoriesBottomUp.Reverse())
        {
            token.ThrowIfCancellationRequested();
            var path = destination ? dir.DestinationPath : dir.SourcePath;
            using var guard = new DirectoryGuard();
            if (dir.VerifyAndHold(guard, destination, out invalidatedSource) is { } failedPath)
                return failedPath;
            if (expected.ContainsKey(path))
                return path;

            string? mismatch = null;
            var childInvalidated = false;
            var error = Win32DirectoryEnumerator.Enumerate(path, data =>
            {
                var child = Path.Combine(path, data.GetFileName());
                if (expected.Remove(child, out var entry) &&
                    Matches(child, entry.Id, entry.File is null, out childInvalidated) &&
                    (entry.File is null || entry.File.Size == data.FileSize))
                    return true;

                mismatch = child;
                return false;
            }, token);
            if (!destination && childInvalidated)
                invalidatedSource = mismatch;
            if (error != 0 || mismatch is not null)
                return mismatch ?? path;
        }

        // A missing listing entry alone does not prove that the file is gone.
        var (missing, unobserved) = expected.FirstOrDefault();
        if (!destination && unobserved.File is { } missingFile)
        {
            using var guard = new DirectoryGuard();
            if (missingFile.Parent?.VerifyAndHold(guard, destination: false, out invalidatedSource) is { } failedPath)
                return failedPath;
            Matches(missing, missingFile.SourceId, directory: false, out var changed);
            if (changed)
                invalidatedSource = missing;
        }

        return missing;
    }

    public static MoveStopReason DestinationFailure(string path, MoveStopReason fallback) =>
        ReparsePointInspector.Inspect(path).Win32Error is Win32Constants.ErrorFileNotFound or Win32Constants.ErrorPathNotFound
            ? MoveStopReason.DestinationMissing
            : fallback;

    private static bool Matches(string path, FileObjectId expected, bool directory, out bool invalidated)
    {
        if (!FileIdentity.TryGet(path, out var actual, out var error))
        {
            invalidated = Win32ErrorMapper.IsMissing(error);
            return false;
        }

        invalidated = !FileIdentity.SameId(actual, expected) ||
            ((actual.Attributes & Win32Constants.FileAttributeDirectory) != 0) != directory;
        return !invalidated && DirectoryGuard.IsSupported(path, actual);
    }
}
