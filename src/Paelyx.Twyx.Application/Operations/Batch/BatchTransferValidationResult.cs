namespace Paelyx.Twyx.Application.Operations.Batch;

public sealed record BatchTransferValidationResult(
    bool IsValid,
    string? DestinationDirectory,
    IReadOnlyList<BatchTransferTarget> Targets,
    IReadOnlyList<BatchValidationIssue> Issues,
    IReadOnlySet<long>? InvalidatedMarkIds = null,
    IReadOnlySet<string>? InvalidatedSourcePaths = null);
