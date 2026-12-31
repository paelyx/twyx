namespace Paelyx.Twyx.Application.Navigation.Sorting;

internal sealed class ListingSortRequest
{
    private readonly RequestLifetime<Func<DirectoryListing, PaneSort, int?, bool>> _lifetime;

    public ListingSortRequest(
        DirectoryListing listing,
        PaneSort sort,
        Func<DirectoryListing, PaneSort, bool> complete)
        : this(listing, sort, (sorted, usedSort, _) => complete(sorted, usedSort), selectionTarget: null)
    {
    }

    public ListingSortRequest(
        DirectoryListing listing,
        PaneSort sort,
        Func<DirectoryListing, PaneSort, int?, bool> complete,
        RootSelectionTarget? selectionTarget)
    {
        Listing = listing;
        Sort = sort;
        SelectionTarget = selectionTarget;
        _lifetime = new(complete);
    }

    public DirectoryListing Listing { get; }
    public PaneSort Sort { get; }
    public RootSelectionTarget? SelectionTarget { get; }
    public bool IsCancelled => _lifetime.IsCancelled;

    public bool Complete(DirectoryListing sortedListing, int? selectedIndex = null) =>
        _lifetime.TakeCompletion()?.Invoke(sortedListing, Sort, selectedIndex) ?? false;

    public void Cancel() => _lifetime.Cancel();

    public bool AttachCancel(Action cancel) => _lifetime.AttachCancel(cancel);

    public void DetachCancel() => _lifetime.DetachCancel();
}
