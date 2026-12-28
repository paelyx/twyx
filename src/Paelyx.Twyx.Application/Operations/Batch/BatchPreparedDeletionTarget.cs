namespace Paelyx.Twyx.Application.Operations.Batch;

public sealed record BatchPreparedDeletionTarget(
    BatchEffectiveTarget Target,
    DeletionTarget DeletionTarget);
