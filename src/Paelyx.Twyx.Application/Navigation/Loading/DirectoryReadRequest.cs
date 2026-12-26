using Paelyx.Twyx.Application.Navigation.Sorting;

namespace Paelyx.Twyx.Application.Navigation.Loading;

internal sealed class DirectoryReadRequest(
    string path,
    PaneSort sort,
    Func<DirectoryReadRequest, DirectoryListing, PaneSort, bool> complete)
{
    private readonly RequestLifetime<Func<DirectoryReadRequest, DirectoryListing, PaneSort, bool>> _lifetime = new(complete);

    public string Path { get; } = path;
    public PaneSort Sort { get; } = sort;
    public bool IsCancelled => _lifetime.IsCancelled;

    public bool Complete(DirectoryListing listing)
    {
        var sorted = listing.Error is null
            ? DirectoryEntrySorter.Sort(listing, Sort)
            : listing;
        return Complete(sorted, Sort);
    }

    public bool Complete(DirectoryListing listing, PaneSort sortedWith) =>
        _lifetime.TakeCompletion()?.Invoke(this, listing, sortedWith) ?? false;

    public void Cancel() => _lifetime.Cancel();

    public bool AttachCancel(Action cancel) => _lifetime.AttachCancel(cancel);

    public void DetachCancel() => _lifetime.DetachCancel();
}
