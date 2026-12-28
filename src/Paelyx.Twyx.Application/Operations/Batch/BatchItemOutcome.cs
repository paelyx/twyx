namespace Paelyx.Twyx.Application.Operations.Batch;

public sealed record BatchItemOutcome(
    BatchEffectiveTarget Target,
    string? DestinationPath,
    BatchItemStatus Status,
    FileOperationResult? Result = null,
    string? SkipReason = null)
{
    public string SourcePath => Target.SourcePath;
}
