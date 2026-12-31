using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Navigation.Refresh;

namespace Paelyx.Twyx.Application.Operations.Batch;

public sealed record BatchOperationSnapshot(
    FileOperationKind Kind,
    DirectoryPane? SourcePane,
    string? SourceRootPath,
    PaneSelectionAnchor Anchor,
    IReadOnlyList<BatchMarkedItem> AllMarks,
    IReadOnlyList<BatchEffectiveTarget> EffectiveTargets,
    string? BaseDestinationDirectory = null)
{
    public int TotalMarkCount => AllMarks.Count;
    public int HiddenMarkCount { get; } = AllMarks.Count(static m => m.IsHidden);
    public int EffectiveTargetCount => EffectiveTargets.Count;
    public int CoveredDescendantCount => Math.Max(0, TotalMarkCount - EffectiveTargetCount);
    public bool HasHiddenMarks => HiddenMarkCount > 0;
    public bool HasDirectoryTargets { get; } = EffectiveTargets.Any(static t => t.IsDirectory);
}
