namespace Paelyx.Twyx.Application.Operations.Batch;

public sealed record BatchExecutionResult(
    FileOperationKind Kind,
    BatchOperationSnapshot Snapshot,
    IReadOnlyList<BatchItemOutcome> Items,
    bool Cancelled,
    BatchStopReason? StopReason = null)
{
    // Summarize the completed outcomes once on the worker, before delivery to the UI.
    private readonly Summary _summary = new(Items);
    public IReadOnlyList<BatchItemOutcome> Items { get; } = Items;
    public int SucceededCount => _summary.Succeeded;
    public int FailedCount => _summary.Failed;
    public int PartialCount => _summary.Partial;
    public int CancelledCount => _summary.Cancelled;
    public int NotStartedCount => _summary.NotStarted;
    public bool HasRemainingPaths => _summary.HasRemainingPaths;

    public bool AllSucceeded => SucceededCount == Items.Count && Items.Count > 0;
    public bool IsCleanCancellation => Cancelled && SucceededCount == 0 && PartialCount == 0 && FailedCount == 0 && _summary.Clean;

    private readonly record struct Summary
    {
        public int Succeeded { get; }
        public int Failed { get; }
        public int Partial { get; }
        public int Cancelled { get; }
        public int NotStarted { get; }
        public bool HasRemainingPaths { get; }
        public bool Clean { get; }

        public Summary(IReadOnlyList<BatchItemOutcome> items)
        {
            Clean = true;
            foreach (var item in items)
            {
                switch (item.Status)
                {
                    case BatchItemStatus.Succeeded: Succeeded++; break;
                    case BatchItemStatus.Failed: Failed++; break;
                    case BatchItemStatus.Partial: Partial++; break;
                    case BatchItemStatus.Cancelled: Cancelled++; break;
                    case BatchItemStatus.NotStarted: NotStarted++; break;
                }

                if (item.Result is not { } result)
                    continue;
                HasRemainingPaths |= result.RemainingPaths is { Count: > 0 };
                Clean &= FileOperationWorkflow.IsCleanSuccessOrCancellation(result);
            }
        }
    }
}
