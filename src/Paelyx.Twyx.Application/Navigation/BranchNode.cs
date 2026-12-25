namespace Paelyx.Twyx.Application.Navigation;

internal sealed class BranchNode(BranchNode? parent, int indexInParent, string path, int childDepth)
{
    public BranchNode? Parent { get; } = parent;
    public int IndexInParent { get; } = indexInParent;
    public string Path { get; } = path;
    public int ChildDepth { get; } = childDepth;
    public int RowIndex { get; set; }
    public BranchState State { get; set; }
    public DirectoryReadError? Error { get; set; }
    public DirectoryListing? Listing { get; set; }
    public DirectoryReadRequest? PendingRead { get; set; }
    public bool IsAttached { get; private set; } = true;
    public bool IsExpanded => State != BranchState.Collapsed;
    public List<BranchNode> Children { get; } = [];

    public bool IsCurrentRequest(DirectoryReadRequest request) =>
        IsAttached && PendingRead == request;

    public BranchNode? FindChild(int entryIndex)
    {
        var low = 0;
        var high = Children.Count - 1;
        while (low <= high)
        {
            var mid = low + ((high - low) >> 1);
            var current = Children[mid].IndexInParent;
            if (entryIndex < current)
                high = mid - 1;
            else if (entryIndex > current)
                low = mid + 1;
            else
                return Children[mid];
        }

        return null;
    }

    public void InsertChild(BranchNode child)
    {
        var low = 0;
        var high = Children.Count;
        while (low < high)
        {
            var mid = low + ((high - low) >> 1);
            if (Children[mid].IndexInParent < child.IndexInParent)
                low = mid + 1;
            else
                high = mid;
        }

        Children.Insert(low, child);
    }

    public void RemoveChild(BranchNode child) => Children.Remove(child);

    public void CancelAndDetach()
    {
        IsAttached = false;
        var pending = PendingRead;
        PendingRead = null;
        pending?.Cancel();

        foreach (var child in Children)
            child.CancelAndDetach();
        Children.Clear();
    }
}
