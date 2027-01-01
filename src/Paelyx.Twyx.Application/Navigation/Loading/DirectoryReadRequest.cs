using Paelyx.Twyx.Application.Navigation.Refresh;

namespace Paelyx.Twyx.Application.Navigation.Loading;

internal sealed class DirectoryReadRequest
{
    private readonly RequestLifetime<Func<DirectoryReadRequest, DirectoryListing, PaneSort, int?, bool>> _lifetime;

    public DirectoryReadRequest(
        string path,
        PaneSort sort,
        Func<DirectoryReadRequest, DirectoryListing, PaneSort, bool> complete)
        : this(path, sort, (request, listing, sortedWith, _) => complete(request, listing, sortedWith), selectionTarget: null)
    {
    }

    public DirectoryReadRequest(
        string path,
        PaneSort sort,
        Func<DirectoryReadRequest, DirectoryListing, PaneSort, int?, bool> complete,
        RootSelectionTarget? selectionTarget)
    {
        Path = path;
        Sort = sort;
        SelectionTarget = selectionTarget;
        _lifetime = new(complete);
    }

    public string Path { get; }
    public PaneSort Sort { get; }
    public RootSelectionTarget? SelectionTarget { get; }
    public bool IsCancelled => _lifetime.IsCancelled;

    // The pane can defer refreshes across several requests, including a retry after recreation.
    public int DeferredRefreshCountAtStart { get; init; }
    public long? HistoryVisitId { get; init; }
    public bool RequiredFileInvalidated { get; private set; }
    public bool HistoryTargetInvalidated { get; private set; }

    public void ObserveRefresh(RefreshScope scope)
    {
        if (HistoryVisitId is not null && !HistoryTargetInvalidated)
            HistoryTargetInvalidated = scope.FindDeletedAncestor(Path) is not null;

        if (RequiredFileInvalidated || SelectionTarget is not { Kind: RootSelectionKind.RequiredFile } file)
            return;

        var path = System.IO.Path.Combine(Path, file.EntryName);
        RequiredFileInvalidated = scope.FindDeletedAncestor(path) is not null ||
                                  scope.Rewrites?.TryGetDestination(path, out _) == true;
    }

    public bool Complete(DirectoryListing listing, PaneSort sortedWith, int? selectedIndex = null) =>
        _lifetime.TakeCompletion()?.Invoke(this, listing, sortedWith, selectedIndex) ?? false;

    public void Cancel() => _lifetime.Cancel();

    public bool AttachCancel(Action cancel) => _lifetime.AttachCancel(cancel);

    public void DetachCancel() => _lifetime.DetachCancel();
}
