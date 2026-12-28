using Paelyx.Twyx.Application.Operations.Batch;
using Paelyx.Twyx.Terminal.Operations;

namespace Paelyx.Twyx.Terminal.Dialogs;

internal sealed class BatchReportPages
{
    private const int PageSize = 64;
    private readonly IReadOnlyList<BatchItemOutcome> _items;
    private readonly List<(int Item, int Offset)>? _starts;

    public BatchReportPages(BatchExecutionResult batch)
    {
        _items = batch.Items;
        if (!batch.HasRemainingPaths)
            return;

        _starts = new(_items.Count / PageSize + 1);
        // Offset zero is the outcome, followed by one entry per remaining original.
        var offset = 0;
        for (var i = 0; i < _items.Count; i++)
        {
            var count = 1 + (_items[i].Result?.RemainingPaths?.Count ?? 0);
            while (offset < count)
            {
                _starts.Add((i, offset));
                offset += PageSize;
            }
            offset -= count;
        }
    }

    public int Count => _starts?.Count ?? Math.Max(1, (_items.Count + PageSize - 1) / PageSize);

    public List<string> Render(int page)
    {
        var lines = new List<string>(PageSize);
        if (_items.Count == 0)
            return lines;

        var (index, offset) = _starts?[page] ?? (page * PageSize, 0);
        var space = PageSize;
        while (space > 0 && index < _items.Count)
        {
            var item = _items[index++];
            OperationMessageFormatter.AppendBatchItem(lines, item);
            if (offset == 0)
                space--;
            if (item.Result?.RemainingPaths is { Count: > 0 } paths)
            {
                var start = Math.Max(0, offset - 1);
                var take = Math.Min(space, paths.Count - start);
                for (var i = start; i < start + take; i++)
                    lines.Add($"    {paths[i]}");
                space -= take;
            }
            offset = 0;
        }

        return lines;
    }
}
