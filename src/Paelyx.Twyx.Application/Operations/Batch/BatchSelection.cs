using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Navigation.Refresh;
using Paelyx.Twyx.Application.Paths;

namespace Paelyx.Twyx.Application.Operations.Batch;

// Capture pane state on the UI thread. Preparation only reads the captured values.
public sealed class BatchSelection
{
    private readonly IReadOnlyList<PaneMark> _marks;
    private readonly IReadOnlySet<long>? _hiddenIds;
    private readonly string _sourceRoot;
    private readonly BatchEffectiveTarget? _single;

    internal BatchSelection(FileOperationKind kind, PaneSelectionAnchor anchor, string? destination,
        BatchEffectiveTarget? single = null)
    {
        _single = single;
        Kind = kind;
        Anchor = anchor;
        BaseDestinationDirectory = destination is null ? null : PathComparison.Normalize(destination);
        _sourceRoot = PathComparison.Normalize(anchor.Pane.Path);
        _marks = anchor.Pane.GetMarksSnapshot();
        _hiddenIds = anchor.Pane.CaptureHiddenMarkIds();
        HasDirectoryTargets = single?.IsDirectory ?? _marks.Any(static mark => mark.IsDirectory);
    }

    public FileOperationKind Kind { get; }
    public PaneSelectionAnchor Anchor { get; }
    public string? BaseDestinationDirectory { get; }
    public int TotalMarkCount => _marks.Count;
    public int HiddenMarkCount => _hiddenIds?.Count ?? 0;
    public bool HasHiddenMarks => HiddenMarkCount > 0;
    public bool HasDirectoryTargets { get; }

    public BatchOperationSnapshot Prepare(CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (_single is not null)
            return new BatchOperationSnapshot(Kind, Anchor.Pane, _sourceRoot, Anchor, [], [_single]);

        var items = new BatchMarkedItem[_marks.Count];
        for (var i = 0; i < items.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var mark = _marks[i];
            items[i] = new BatchMarkedItem(mark, _hiddenIds?.Contains(mark.Id) == true);
        }

        BatchOperationPlanner.Sort(items, item => item.NormalizedPath, token);
        var targets = BatchOperationPlanner.DeduplicateTargets(items, token);
        return new BatchOperationSnapshot(Kind, Anchor.Pane, _sourceRoot, Anchor, items, targets, BaseDestinationDirectory);
    }
}
