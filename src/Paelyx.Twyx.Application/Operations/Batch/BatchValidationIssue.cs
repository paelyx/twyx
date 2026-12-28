namespace Paelyx.Twyx.Application.Operations.Batch;

public sealed record BatchValidationIssue(
    BatchConflictKind Kind,
    FileOperationErrorCode ErrorCode,
    string SourcePath,
    string? DestinationPath = null,
    string? ConflictingSourcePath = null,
    int? Win32Error = null);
