using Paelyx.Twyx.Application.Navigation;

namespace Paelyx.Twyx.Application.Operations.Batch;

public sealed record BatchEffectiveTarget(
    PaneMark RootMark,
    IReadOnlyList<BatchMarkedItem> CoveredMarks)
{
    public string SourcePath => RootMark.NormalizedPath;
    public bool IsDirectory => RootMark.IsDirectory;
}
