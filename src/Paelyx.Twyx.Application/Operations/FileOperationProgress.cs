namespace Paelyx.Twyx.Application.Operations;

public sealed record FileOperationProgress(
    FileOperationKind Kind,
    FileOperationPhase Phase,
    string? CurrentItemName = null,
    long BytesProcessed = 0,
    long TotalBytes = 0,
    int ItemsProcessed = 0,
    int TotalItems = 0,
    bool IsIndeterminate = false,
    bool CanCancel = true,
    double? BytesPerSecond = null,
    int BatchCurrentTarget = 0,
    int BatchTotalTargets = 0);
