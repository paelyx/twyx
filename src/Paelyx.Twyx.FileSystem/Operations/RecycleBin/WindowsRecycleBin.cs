using System.Runtime.ExceptionServices;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Application.Paths;
using Paelyx.Twyx.FileSystem.Interop;
using Paelyx.Twyx.FileSystem.Operations.Delete;

namespace Paelyx.Twyx.FileSystem.Operations.RecycleBin;

public sealed class WindowsRecycleBin : IRecycleBin
{
    public FileOperationResult Recycle(DeletionTarget target, CancellationToken token) =>
        RecycleInternal(target, token, out _);

    internal static FileOperationResult RecycleInternal(
        DeletionTarget target,
        CancellationToken token,
        out RecycledItemHandle? recycledHandle,
        Func<string, string, string, bool, (FileOperationResult Result, RecycledItemHandle? Handle)>? shellInvoker = null)
    {
        recycledHandle = null;
        token.ThrowIfCancellationRequested();

        if (DeletionTargetValidator.Verify(target, FileOperationKind.Recycle) is { } failure)
            return failure;

        var displayTarget = target.Path;
        var parentDir = PathComparison.GetParentPath(displayTarget)!;
        var shellPath = Win32PathHelper.ToShellPath(displayTarget);
        var (result, handle) = RunOnSta(
            "Twyx.RecycleBin.STA",
            () => shellInvoker is null
                ? ShellRecycleInterop.RecycleOnSta(shellPath, target, parentDir)
                : shellInvoker(shellPath, displayTarget, parentDir, target.IsDirectory));

        recycledHandle = handle;
        return result ?? FileOperationResult.Failure(
            FileOperationKind.Recycle,
            FileOperationErrorCode.RecycleBinUnavailable,
            sourcePath: displayTarget,
            failedPhase: FileOperationPhase.Recycling);
    }

    internal static bool TryRestoreRecycledItem(RecycledItemHandle handle)
    {
        if (string.IsNullOrEmpty(handle.RecycledFileSystemPath))
            return false;

        var originalParent = PathComparison.GetParentPath(handle.OriginalPath);
        var originalName = PathComparison.GetEntryName(handle.OriginalPath);
        if (string.IsNullOrEmpty(originalParent) || string.IsNullOrEmpty(originalName))
            return false;

        return RunOnSta(
            threadName: null,
            () => ShellRecycleInterop.RestoreOnSta(handle.RecycledFileSystemPath, originalParent, originalName));
    }

    private static T RunOnSta<T>(string? threadName, Func<T> work)
    {
        T result = default!;
        ExceptionDispatchInfo? failure = null;
        var staThread = new Thread(() =>
        {
            try
            {
                result = work();
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
        })
        {
            IsBackground = true,
            Name = threadName
        };

        if (OperatingSystem.IsWindows())
            staThread.SetApartmentState(ApartmentState.STA);

        staThread.Start();
        staThread.Join();
        failure?.Throw();
        return result;
    }
}
