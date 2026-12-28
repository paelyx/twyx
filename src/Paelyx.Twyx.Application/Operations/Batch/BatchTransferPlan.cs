namespace Paelyx.Twyx.Application.Operations.Batch;

public sealed record BatchTransferPlan(
    BatchOperationSnapshot Snapshot,
    IReadOnlyList<BatchTransferTarget> Targets);
