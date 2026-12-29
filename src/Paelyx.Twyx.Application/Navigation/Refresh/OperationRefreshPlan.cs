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
    IReadOnlyCollection<string>? DeletedPaths = null,
    IReadOnlyList<PathRename>? RenamedPaths = null,
    IReadOnlyCollection<string>? InvalidatedMarkPaths = null)
{
    public IEnumerable<PathRename> GetAllRenames()
    {
        if (RenamedPath is { } single)
            yield return single;

        if (RenamedPaths is { Count: > 0 } multi)
        {
            foreach (var rename in multi)
                yield return rename;
        }
    }
}
