using Paelyx.Twyx.Application.Navigation.Tree;

namespace Paelyx.Twyx.Application.Navigation.Sorting;

internal sealed class TreeSortRequest
{
    private readonly Lock _sync = new();
    private Func<TreeSortRequest, IReadOnlyList<NodeSortResult>, bool>? _complete;
    private Action? _cancel;
    private bool _cancelled;

    public TreeSortRequest(
        DirectoryTree tree,
        long contentVersion,
        PaneSort sort,
        IReadOnlyList<NodeSortInput> inputs,
        Func<TreeSortRequest, IReadOnlyList<NodeSortResult>, bool> complete)
    {
        Tree = tree;
        ContentVersion = contentVersion;
        Sort = sort;
        Inputs = inputs;
        _complete = complete;
    }

    public DirectoryTree Tree { get; }
    public long ContentVersion { get; }
    public PaneSort Sort { get; }
    public IReadOnlyList<NodeSortInput> Inputs { get; }

    public bool IsCancelled
    {
        get { lock (_sync) return _cancelled; }
    }

    public bool Complete(IReadOnlyList<NodeSortResult> results)
    {
        Func<TreeSortRequest, IReadOnlyList<NodeSortResult>, bool>? handler;
        lock (_sync)
        {
            if (_cancelled)
                return false;

            handler = _complete;
            _complete = null;
            _cancel = null;
        }

        return handler?.Invoke(this, results) ?? false;
    }

    public void Cancel()
    {
        Action? cancel;
        lock (_sync)
        {
            if (_cancelled)
                return;

            _cancelled = true;
            cancel = _cancel;
            _cancel = null;
            _complete = null;
        }

        cancel?.Invoke();
    }

    public bool AttachCancel(Action cancel)
    {
        lock (_sync)
        {
            if (_cancelled)
                return false;

            _cancel = cancel;
            return true;
        }
    }

    public void DetachCancel()
    {
        lock (_sync)
            _cancel = null;
    }
}
