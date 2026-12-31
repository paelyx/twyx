using Paelyx.Twyx.Application.Paths;

namespace Paelyx.Twyx.Application.Operations.Batch;

public sealed record BatchEffectiveTarget(
    string SourcePath,
    bool IsDirectory,
    IReadOnlyList<BatchMarkedItem> CoveredMarks)
{
    public string Name => PathComparison.GetEntryName(SourcePath);
}
