using Paelyx.Twyx.Application.Paths;

namespace Paelyx.Twyx.Application.Navigation.Refresh;

public sealed record OperationRefreshPlan(
    IReadOnlyCollection<string> AffectedDirectories,
    PaneSelectionAnchor? OriginAnchor = null,
    RefreshSelectionKind SelectionKind = RefreshSelectionKind.PreserveCurrent,
    string? TargetParentPath = null,
    string? TargetEntryName = null,
    PathRename? RenamedPath = null,
    string? DeletedPath = null,
    IReadOnlyCollection<string>? DeletedPaths = null);
