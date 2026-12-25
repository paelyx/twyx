using System.Runtime.InteropServices;
using Paelyx.Twyx.Application.Navigation.Refresh;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Application.Paths;
using Paelyx.Twyx.FileSystem.Inspection;
using Paelyx.Twyx.FileSystem.Interop;

namespace Paelyx.Twyx.FileSystem.Operations.Delete;

internal static class DeletionTargetValidator
{
    public static FileOperationResult Prepare(string path, bool isDirectory, FileOperationKind kind)
    {
        var display = Win32PathHelper.ToDisplayPath(path);
        if (kind == FileOperationKind.Recycle &&
            (display.StartsWith(@"\\", StringComparison.Ordinal) || Win32PathHelper.HasAmbiguousTrailingDotOrSpace(display)))
        {
            return FileOperationResult.Failure(kind, FileOperationErrorCode.RecycleBinUnavailable, sourcePath: display);
        }

        if (PathComparison.GetParentPath(display) is not { Length: > 0 } parent)
            return FileOperationResult.Failure(kind, FileOperationErrorCode.InvalidPath, sourcePath: display);

        FileOperationResult Failure(FileOperationErrorCode error, int? win32 = null) =>
            FileOperationResult.Failure(
                kind,
                error,
                sourcePath: display,
                win32Error: win32,
                refreshPlan: new OperationRefreshPlan([parent]));

        using var parents = new DirectoryGuard();
        var parentError = parents.HoldChain(parent);
        if (parentError != FileOperationErrorCode.None)
            return Failure(parentError);

        var inspection = ReparsePointInspector.Inspect(display);
        if (!inspection.Exists)
        {
            return Failure(
                inspection.Win32Error == Win32Constants.ErrorAccessDenied
                    ? FileOperationErrorCode.AccessDenied
                    : FileOperationErrorCode.NotFound,
                inspection.Win32Error);
        }

        if (inspection.IsUnsupportedReparsePoint)
            return Failure(FileOperationErrorCode.UnsupportedReparsePoint);

        if (!FileIdentity.TryGet(display, out var id))
            return Failure(FileOperationErrorCode.IoError, Marshal.GetLastPInvokeError());

        if (inspection.IsDirectory != isDirectory || ((id.Attributes & Win32Constants.FileAttributeDirectory) != 0) != isDirectory)
            return Failure(FileOperationErrorCode.VerificationMismatch);

        if (kind == FileOperationKind.DeletePermanently && !isDirectory && (id.Attributes & Win32Constants.FileAttributeReadOnly) != 0)
            return Failure(FileOperationErrorCode.ReadOnlyProtected);

        var target = new DeletionTarget(
            display,
            isDirectory,
            id.VolumeSerialNumber,
            ((ulong)id.FileIndexHigh << 32) | id.FileIndexLow);
        return new FileOperationResult(kind, Succeeded: true, SourcePath: display, PreparedDeletion: target);
    }

    public static FileOperationResult? Verify(DeletionTarget target, FileOperationKind kind)
    {
        var current = Prepare(target.Path, target.IsDirectory, kind);
        if (!current.Succeeded)
            return current;

        return current.PreparedDeletion == target
            ? null
            : FileOperationResult.Failure(
                kind,
                FileOperationErrorCode.VerificationMismatch,
                sourcePath: target.Path,
                refreshPlan: new OperationRefreshPlan([PathComparison.GetParentPath(target.Path)!]));
    }
}
