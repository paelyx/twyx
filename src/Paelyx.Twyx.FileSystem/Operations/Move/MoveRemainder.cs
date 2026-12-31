using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Application.Paths;
using Paelyx.Twyx.FileSystem.Inspection;
using Paelyx.Twyx.FileSystem.Interop;
using Paelyx.Twyx.FileSystem.Operations.Copy;

namespace Paelyx.Twyx.FileSystem.Operations.Move;

internal sealed class MoveRemainder : IMoveRemainder
{
    private readonly CopySnapshot _remaining;

    public MoveRemainder(CopySnapshot snapshot, int removed)
    {
        // Removal visits files first and then directories bottom up. Surviving parents
        // retain the original chain of identities used by MoveSnapshotVerifier.
        _remaining = snapshot with
        {
            Files = snapshot.Files.Skip(removed).ToArray(),
            DirectoriesBottomUp = snapshot.DirectoriesBottomUp.Skip(Math.Max(0, removed - snapshot.Files.Count)).ToArray()
        };
    }

    public FileOperationResult? Verify(CancellationToken token)
    {
        var root = _remaining.SourceRootPath;
        using var parents = new DirectoryGuard();
        if (parents.HoldChain(PathComparison.GetParentPath(root)!, expected: _remaining.SourceParentId) != FileOperationErrorCode.None)
            return Mismatch(root);

        var mismatch = MoveSnapshotVerifier.FindMismatch(_remaining, destination: false, token, out var invalidated);
        return mismatch is null ? null : Mismatch(mismatch).WithInvalidatedSource(invalidated, invalidated == root);
    }

    public FileOperationResult ResumeMove(string destination, Action<FileOperationProgress> report, CancellationToken token) =>
        MoveEngine.ExecuteMove(_remaining.SourceRootPath, destination, report, token,
            expectedDirectory: true, expectedSource: _remaining.DirectoriesBottomUp[^1].SourceId, remainder: this);

    // A cross-volume retry must copy exactly what was reviewed, even if a change
    // occurred between the rename attempt and the new scan.
    public FileOperationResult? CheckScan(CopyScanResult scan)
    {
        var files = _remaining.Files.ToDictionary(file => file.SourcePath, StringComparer.Ordinal);
        var directories = _remaining.DirectoriesBottomUp.ToDictionary(dir => dir.SourcePath, StringComparer.Ordinal);
        foreach (var file in scan.Files)
            if (!files.Remove(file.FullPath, out var original) || !FileIdentity.SameId(file.Id, original.SourceId) ||
                file.Size != original.Size)
                return Mismatch(file.FullPath);
        foreach (var dir in scan.Directories)
            if (!directories.Remove(dir.FullPath, out var original) || !FileIdentity.SameId(dir.Id, original.SourceId))
                return Mismatch(dir.FullPath);
        var missing = files.Keys.FirstOrDefault() ?? directories.Keys.FirstOrDefault();
        return missing is null ? null : Mismatch(missing);
    }

    private FileOperationResult Mismatch(string path) =>
        FileOperationResult.Failure(FileOperationKind.Move, FileOperationErrorCode.VerificationMismatch,
            sourcePath: _remaining.SourceRootPath, stoppedPath: path, failedPhase: FileOperationPhase.Verifying);
}
