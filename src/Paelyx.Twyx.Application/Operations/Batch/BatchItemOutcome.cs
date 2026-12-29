namespace Paelyx.Twyx.Application.Operations.Batch;

public sealed record BatchItemOutcome(
    BatchEffectiveTarget Target,
    string? DestinationPath,
    BatchItemStatus Status,
    FileOperationResult? Result = null)
{
    public string SourcePath => Target.SourcePath;
}
