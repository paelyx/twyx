using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Navigation.Refresh;
using Paelyx.Twyx.Application.Paths;

namespace Paelyx.Twyx.Application.Operations.Batch;

// Capture pane state on the UI thread. Preparation only reads the captured values.
public sealed class BatchSelection
{
    private readonly IReadOnlyList<PaneMark> _marks;
    private readonly IReadOnlySet<long>? _visibleIds;
    private readonly string _sourceRoot;

    internal BatchSelection(FileOperationKind kind, PaneSelectionAnchor anchor, string? destination)
    {
        Kind = kind;
        Anchor = anchor;
        BaseDestinationDirectory = destination is null ? null : PathComparison.Normalize(destination);
        _sourceRoot = PathComparison.Normalize(anchor.Pane.Path);
        _marks = anchor.Pane.GetMarksSnapshot();
        _visibleIds = anchor.Pane.CaptureVisibleMarkIds();
        HasDirectoryTargets = _marks.Any(static mark => mark.IsDirectory);
    }

    public FileOperationKind Kind { get; }
    public PaneSelectionAnchor Anchor { get; }
    public string? BaseDestinationDirectory { get; }
    public int TotalMarkCount => _marks.Count;
    public int HiddenMarkCount => _visibleIds is null ? 0 : _marks.Count - _visibleIds.Count;
    public bool HasHiddenMarks => HiddenMarkCount > 0;
    public bool HasDirectoryTargets { get; }

    public BatchOperationSnapshot Prepare(CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var items = new BatchMarkedItem[_marks.Count];
        for (var i = 0; i < items.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var mark = _marks[i];
            items[i] = new BatchMarkedItem(mark, _visibleIds is not null && !_visibleIds.Contains(mark.Id));
        }

        try
        {
            Array.Sort(items, (left, right) =>
            {
                token.ThrowIfCancellationRequested();
                var order = StringComparer.OrdinalIgnoreCase.Compare(left.NormalizedPath, right.NormalizedPath);
                return order != 0 ? order : StringComparer.Ordinal.Compare(left.NormalizedPath, right.NormalizedPath);
            });
        }
        catch (InvalidOperationException ex) when (ex.InnerException is OperationCanceledException && token.IsCancellationRequested)
        {
            // Array.Sort wraps exceptions from its comparer.
            throw new OperationCanceledException(token);
        }

        var targets = BatchOperationPlanner.DeduplicateTargets(items, token);
        return new BatchOperationSnapshot(Kind, Anchor.Pane, _sourceRoot, Anchor, items, targets, BaseDestinationDirectory);
    }
}
