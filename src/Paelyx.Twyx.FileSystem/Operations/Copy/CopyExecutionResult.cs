using Paelyx.Twyx.Application.Operations;

namespace Paelyx.Twyx.FileSystem.Operations.Copy;

internal sealed record CopyExecutionResult(
    FileOperationResult Result,
    CopySnapshot? Snapshot);
