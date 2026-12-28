using Paelyx.Twyx.Application.Navigation.Refresh;
using Paelyx.Twyx.Application.Operations.Batch;

namespace Paelyx.Twyx.Application.Operations;

public sealed record FileOperationResult(
    FileOperationKind Kind,
    bool Succeeded,
    bool Cancelled = false,
    FileOperationErrorCode ErrorCode = FileOperationErrorCode.None,
    string? Detail = null,
    string? SourcePath = null,
    string? TargetPath = null,
    OperationRefreshPlan? RefreshPlan = null,
    IReadOnlyList<string>? RemainingPaths = null,
    int DeletedCount = 0,
    string? StoppedPath = null,
    string? CleanupFailedPath = null,
    int? Win32Error = null,
    FileOperationPhase? FailedPhase = null,
    DeletionTarget? PreparedDeletion = null,
    MoveStopReason? MoveStopReason = null,
    BatchDeletionPlan? PreparedBatchDeletion = null,
    BatchExecutionResult? BatchResult = null,
    bool SourceInvalidated = false)
{
    public static int GetSystemErrorCode(Exception exception) =>
        (uint)exception.HResult >> 16 == 0x8007 ? exception.HResult & 0xFFFF : exception.HResult;

    public static FileOperationResult Success(
        FileOperationKind kind,
        string? sourcePath = null,
        string? targetPath = null,
        OperationRefreshPlan? refreshPlan = null,
        int deletedCount = 0) =>
        new(kind, Succeeded: true, SourcePath: sourcePath, TargetPath: targetPath,
            RefreshPlan: refreshPlan, DeletedCount: deletedCount);

    public static FileOperationResult Failure(
        FileOperationKind kind,
        FileOperationErrorCode errorCode,
        string? detail = null,
        string? sourcePath = null,
        string? targetPath = null,
        OperationRefreshPlan? refreshPlan = null,
        IReadOnlyList<string>? remainingPaths = null,
        int deletedCount = 0,
        string? stoppedPath = null,
        string? cleanupFailedPath = null,
        bool cancelled = false,
        int? win32Error = null,
        FileOperationPhase? failedPhase = null,
        bool sourceInvalidated = false) =>
        new(kind, Succeeded: false, Cancelled: cancelled, ErrorCode: errorCode, Detail: detail,
            SourcePath: sourcePath, TargetPath: targetPath, RefreshPlan: refreshPlan,
            RemainingPaths: remainingPaths, DeletedCount: deletedCount,
            StoppedPath: stoppedPath, CleanupFailedPath: cleanupFailedPath,
            Win32Error: win32Error, FailedPhase: failedPhase, SourceInvalidated: sourceInvalidated);
}
