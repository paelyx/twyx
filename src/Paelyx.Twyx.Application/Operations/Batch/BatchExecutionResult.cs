namespace Paelyx.Twyx.Application.Operations.Batch;

public sealed record BatchExecutionResult(
    FileOperationKind Kind,
    BatchOperationSnapshot Snapshot,
    IReadOnlyList<BatchItemOutcome> Items,
    bool Cancelled,
    BatchStopReason? StopReason = null)
{
    public int SucceededCount => Items.Count(static i => i.Status == BatchItemStatus.Succeeded);
    public int FailedCount => Items.Count(static i => i.Status == BatchItemStatus.Failed);
    public int PartialCount => Items.Count(static i => i.Status == BatchItemStatus.Partial);
    public int CancelledCount => Items.Count(static i => i.Status == BatchItemStatus.Cancelled);
    public int NotStartedCount => Items.Count(static i => i.Status == BatchItemStatus.NotStarted);

    public bool AllSucceeded => SucceededCount == Items.Count && Items.Count > 0;
    public bool IsCleanCancellation => Cancelled && SucceededCount == 0 && PartialCount == 0 && FailedCount == 0 &&
        Items.All(static item => item.Result is null || FileOperationWorkflow.IsCleanSuccessOrCancellation(item.Result));
}
