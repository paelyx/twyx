using Paelyx.Twyx.Application.Operations;

namespace Paelyx.Twyx.FileSystem;

internal sealed record CopyExecutionResult(
    FileOperationResult Result,
    CopySnapshot? Snapshot);
