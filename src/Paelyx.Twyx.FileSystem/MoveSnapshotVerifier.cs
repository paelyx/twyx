using Paelyx.Twyx.Application.Operations;

namespace Paelyx.Twyx.FileSystem;

internal static class MoveSnapshotVerifier
{
    // Walk only directories whose identities match the snapshot, starting at the root.
    // Removing each observed name detects both unexpected entries and missing children.
    public static string? FindMismatch(CopySnapshot snapshot, bool destination, CancellationToken token)
    {
        var expected = new Dictionary<string, (FileObjectId Id, long? Size)>(StringComparer.Ordinal);
        foreach (var dir in snapshot.DirectoriesBottomUp)
        {
            token.ThrowIfCancellationRequested();
            expected.Add(destination ? dir.DestinationPath : dir.SourcePath,
                (destination ? dir.DestinationId : dir.SourceId, null));
        }
        foreach (var file in snapshot.Files)
        {
            token.ThrowIfCancellationRequested();
            expected.Add(destination ? file.DestinationPath : file.SourcePath,
                (destination ? file.DestinationId : file.SourceId, file.Size));
        }

        var root = destination ? snapshot.DestinationRootPath : snapshot.SourceRootPath;
        if (!expected.Remove(root, out var rootEntry) || !Matches(root, rootEntry.Id, snapshot.SourceIsDirectory))
            return root;

        foreach (var dir in snapshot.DirectoriesBottomUp.Reverse())
        {
            token.ThrowIfCancellationRequested();
            var path = destination ? dir.DestinationPath : dir.SourcePath;
            if (expected.ContainsKey(path) || !Matches(path, destination ? dir.DestinationId : dir.SourceId, true))
                return path;

            string? mismatch = null;
            var error = Win32DirectoryEnumerator.Enumerate(path, data =>
            {
                var child = Path.Combine(path, data.GetFileName());
                if (expected.Remove(child, out var entry) &&
                    (entry.Size is null || entry.Size == data.FileSize) &&
                    Matches(child, entry.Id, entry.Size is null))
                    return true;

                mismatch = child;
                return false;
            }, token);
            if (error != 0 || mismatch is not null)
                return mismatch ?? path;
        }

        return expected.Keys.FirstOrDefault();
    }

    private static bool Matches(string path, FileObjectId expected, bool directory) =>
        FileIdentity.TryGet(path, out var actual) && FileIdentity.SameId(actual, expected) &&
        ((actual.Attributes & (uint)FileAttributes.Directory) != 0) == directory &&
        ((actual.Attributes & (uint)FileAttributes.ReparsePoint) == 0 ||
         ReparsePointInspector.Inspect(path) is { Exists: true, IsUnsupportedReparsePoint: false });

    public static MoveStopReason DestinationFailure(string path, MoveStopReason fallback) =>
        ReparsePointInspector.Inspect(path).Win32Error is 2 or 3 ? MoveStopReason.DestinationMissing : fallback;
}
