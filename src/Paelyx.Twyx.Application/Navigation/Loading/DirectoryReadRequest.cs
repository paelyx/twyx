using Paelyx.Twyx.Application.Navigation.Sorting;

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

    public bool Complete(DirectoryListing listing)
    {
        var sorted = listing.Error is null
            ? DirectoryEntrySorter.Sort(listing, Sort)
            : listing;
        int? selectedIndex = null;
        if (sorted.Error is null && SelectionTarget is { } target && !target.TryResolve(sorted, out selectedIndex))
            sorted = DirectoryListing.Failure(DirectoryReadError.ReadFailed);
        return Complete(sorted, Sort, selectedIndex);
    }

    public bool Complete(DirectoryListing listing, PaneSort sortedWith, int? selectedIndex = null) =>
        _lifetime.TakeCompletion()?.Invoke(this, listing, sortedWith, selectedIndex) ?? false;

    public void Cancel() => _lifetime.Cancel();

    public bool AttachCancel(Action cancel) => _lifetime.AttachCancel(cancel);

    public void DetachCancel() => _lifetime.DetachCancel();
}
