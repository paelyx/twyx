namespace Paelyx.Twyx.Application.Operations.Batch;

public sealed record BatchTransferPlan(
    BatchOperationSnapshot Snapshot,
    string DestinationDirectory,
    IReadOnlyList<BatchTransferTarget> Targets);
