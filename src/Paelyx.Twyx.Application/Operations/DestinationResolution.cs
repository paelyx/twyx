namespace Paelyx.Twyx.Application.Operations;

public sealed record DestinationResolution(
    bool IsValid,
    string? ResolvedPath,
    FileOperationErrorCode ErrorCode = FileOperationErrorCode.None,
    bool TargetAlreadyExists = false,
    bool AppendedSourceName = false);
