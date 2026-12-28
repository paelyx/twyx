namespace Paelyx.Twyx.Application.Operations.Batch;

public sealed record BatchDeletionPlan(
    BatchOperationSnapshot Snapshot,
    IReadOnlyList<BatchPreparedDeletionTarget> Targets);
