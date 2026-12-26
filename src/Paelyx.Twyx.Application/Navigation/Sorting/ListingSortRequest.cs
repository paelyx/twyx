namespace Paelyx.Twyx.Application.Navigation.Sorting;

internal sealed class ListingSortRequest(
    DirectoryListing listing,
    PaneSort sort,
    Func<DirectoryListing, PaneSort, bool> complete)
{
    private readonly RequestLifetime<Func<DirectoryListing, PaneSort, bool>> _lifetime = new(complete);

    public DirectoryListing Listing { get; } = listing;
    public PaneSort Sort { get; } = sort;
    public bool IsCancelled => _lifetime.IsCancelled;

    public bool Complete(DirectoryListing sortedListing) =>
        _lifetime.TakeCompletion()?.Invoke(sortedListing, Sort) ?? false;

    public void Cancel() => _lifetime.Cancel();

    public bool AttachCancel(Action cancel) => _lifetime.AttachCancel(cancel);

    public void DetachCancel() => _lifetime.DetachCancel();
}
