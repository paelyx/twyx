using Paelyx.Twyx.Application.Navigation.Loading;
using Paelyx.Twyx.Application.Paths;

namespace Paelyx.Twyx.Application.Navigation.Tree;

internal sealed class BranchNode(BranchNode? parent, int indexInParent, string path, int childDepth, Action<BranchNode> restartRead)
{
    public BranchNode? Parent { get; } = parent;
    public int IndexInParent { get; internal set; } = indexInParent;
    public string Path { get; internal set; } = path;
    public int ChildDepth { get; } = childDepth;
    public int RowIndex { get; set; }
    public BranchState State { get; set; }
    public DirectoryReadError? Error { get; set; }
    public DirectoryListing? Listing { get; set; }
    public DirectoryReadRequest? PendingRead { get; set; }
    public DirectoryReadRequest? PendingRefresh { get; set; }
    public bool NeedsRefreshAfterLoad { get; set; }
    public bool IsAttached { get; private set; } = true;
    public bool IsExpanded => State != BranchState.Collapsed;
    public List<BranchNode> Children { get; } = [];

    public bool IsCurrentRequest(DirectoryReadRequest request) =>
        IsAttached && PendingRead == request && request.Path == Path;

    public bool IsCurrentRefresh(DirectoryReadRequest request) =>
        IsAttached && PendingRefresh == request && request.Path == Path;

    public BranchNode? FindChild(int entryIndex)
    {
        var index = FindInsertionIndex(entryIndex);
        return index < Children.Count && Children[index].IndexInParent == entryIndex
            ? Children[index]
            : null;
    }

    public void InsertChild(BranchNode child) =>
        Children.Insert(FindInsertionIndex(child.IndexInParent), child);

    public void RemoveChild(BranchNode child) => Children.Remove(child);

    public void MarkLoaded(DirectoryListing listing)
    {
        Error = null;
        Listing = listing;
        State = listing.Entries.IsEmpty ? BranchState.Empty : BranchState.Expanded;
    }

    public void MarkFailed(DirectoryReadError error, bool cancelChildren)
    {
        Error = error;
        State = BranchState.Collapsed;
        Listing = null;
        NeedsRefreshAfterLoad = false;
        if (cancelChildren)
            CancelChildren();
    }

    public void CancelRefresh()
    {
        var pending = PendingRefresh;
        PendingRefresh = null;
        pending?.Cancel();
    }

    public void CancelAllRefreshes()
    {
        CancelRefresh();
        foreach (var child in Children)
            child.CancelAllRefreshes();
    }

    public void CancelChildren()
    {
        foreach (var child in Children)
            child.CancelAndDetach();
        Children.Clear();
    }

    public void CancelAndDetach()
    {
        IsAttached = false;
        NeedsRefreshAfterLoad = false;
        var pending = PendingRead;
        PendingRead = null;
        pending?.Cancel();

        CancelRefresh();
        CancelChildren();
    }

    public bool RewritePaths(string oldPrefix, string newPrefix)
    {
        var changed = false;
        if (PathComparison.TryRewritePrefix(Path, oldPrefix, newPrefix, out var updated))
        {
            Path = updated;
            if (PendingRead is not null || PendingRefresh is not null)
                restartRead(this);
            changed = true;
        }

        foreach (var child in Children)
        {
            if (child.RewritePaths(oldPrefix, newPrefix))
                changed = true;
        }

        return changed;
    }

    private int FindInsertionIndex(int entryIndex)
    {
        var low = 0;
        var high = Children.Count;
        while (low < high)
        {
            var mid = low + ((high - low) >> 1);
            if (Children[mid].IndexInParent < entryIndex)
                low = mid + 1;
            else
                high = mid;
        }

        return low;
    }
}
