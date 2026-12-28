using Paelyx.Twyx.Application.Navigation;

namespace Paelyx.Twyx.Application.Operations.Batch;

public sealed record BatchEffectiveTarget(
    PaneMark RootMark,
    bool IsHidden,
    IReadOnlyList<BatchMarkedItem> CoveredMarks)
{
    public string SourcePath => RootMark.NormalizedPath;
    public bool IsDirectory => RootMark.IsDirectory;
    public bool HasHiddenMarks => IsHidden || CoveredMarks.Any(static m => m.IsHidden);
    public int CoveredDescendantCount => Math.Max(0, CoveredMarks.Count - 1);

    public IEnumerable<BatchMarkedItem> CoveredDescendants =>
        CoveredMarks.Where(m => m.MarkId != RootMark.Id);
}
