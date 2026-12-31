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

    // The pane can defer refreshes across several requests. Only deletions during this read invalidate its result.
    public bool RequiredFileDeleted { get; private set; }

    public void ObserveDeletion(RefreshScope scope)
    {
        if (SelectionTarget is { Kind: RootSelectionKind.RequiredFile } file)
            RequiredFileDeleted |= scope.FindDeletedAncestor(System.IO.Path.Combine(Path, file.EntryName)) is not null;
    }

    public bool Complete(DirectoryListing listing, PaneSort sortedWith, int? selectedIndex = null) =>
        _lifetime.TakeCompletion()?.Invoke(this, listing, sortedWith, selectedIndex) ?? false;

    public void Cancel() => _lifetime.Cancel();

    public bool AttachCancel(Action cancel) => _lifetime.AttachCancel(cancel);

    public void DetachCancel() => _lifetime.DetachCancel();
}
