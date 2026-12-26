using Paelyx.Twyx.Application.Navigation.Tree;

namespace Paelyx.Twyx.Application.Navigation.Sorting;

internal sealed class TreeSortRequest(
    DirectoryTree tree,
    long contentVersion,
    PaneSort sort,
    IReadOnlyList<NodeSortInput> inputs,
    Func<TreeSortRequest, IReadOnlyList<NodeSortResult>, bool> complete)
{
    private readonly RequestLifetime<Func<TreeSortRequest, IReadOnlyList<NodeSortResult>, bool>> _lifetime = new(complete);

    public DirectoryTree Tree { get; } = tree;
    public long ContentVersion { get; } = contentVersion;
    public PaneSort Sort { get; } = sort;
    public IReadOnlyList<NodeSortInput> Inputs { get; } = inputs;
    public bool IsCancelled => _lifetime.IsCancelled;

    public bool Complete(IReadOnlyList<NodeSortResult> results) =>
        _lifetime.TakeCompletion()?.Invoke(this, results) ?? false;

    public void Cancel() => _lifetime.Cancel();

    public bool AttachCancel(Action cancel) => _lifetime.AttachCancel(cancel);

    public void DetachCancel() => _lifetime.DetachCancel();
}
