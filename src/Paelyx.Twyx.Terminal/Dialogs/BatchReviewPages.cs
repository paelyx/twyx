using Paelyx.Twyx.Application.Operations.Batch;
using Paelyx.Twyx.Terminal.Input;
using Paelyx.Twyx.Terminal.Operations;
using Paelyx.Twyx.Terminal.Rendering;

namespace Paelyx.Twyx.Terminal.Dialogs;

internal sealed class BatchReviewPages
{
    private const int PageSize = 64;
    private readonly bool _canPreview;
    private readonly bool _paste;
    private readonly IReadOnlyList<BatchEffectiveTarget> _targets;
    private readonly List<(int Target, int Mark)> _starts = [];

    public BatchReviewPages(BatchOperationSnapshot snapshot, CommandKeyBindings bindings)
    {
        _canPreview = bindings.GetGestures(InputContext.DialogList, KeyAction.ShowFullPath).Count > 0;
        _targets = snapshot.EffectiveTargets;
        _paste = snapshot.SourcePane is null;
        // Each group starts with its root mark. Index page boundaries without formatting off-page paths.
        var offset = 0;
        for (var i = 0; i < _targets.Count; i++)
        {
            var count = Math.Max(1, _targets[i].CoveredMarks.Count);
            while (offset < count)
            {
                _starts.Add((i, offset));
                offset += PageSize;
            }
            offset -= count;
        }
    }

    public int Count(BatchTransferValidationResult? validation = null) =>
        validation is { IsValid: false }
            ? Math.Max(1, (validation.Issues.Count + PageSize - 1) / PageSize)
            : Math.Max(1, _starts.Count);

    public (List<string> Lines, List<string> FullPaths) Render(
        int page, int width, BatchTransferValidationResult? validation = null)
    {
        var lines = new List<string>();
        var paths = new List<string>();
        void Add(string text, string full)
        {
            if (_canPreview)
            {
                lines.Add(TerminalText.Clip(text, width));
                paths.Add(full);
                return;
            }

            foreach (var line in TerminalText.Wrap(text, width))
            {
                lines.Add(line);
                paths.Add(full);
            }
        }

        if (validation is { IsValid: false })
        {
            var start = page * PageSize;
            var end = Math.Min(start + PageSize, validation.Issues.Count);
            for (var i = start; i < end; i++)
            {
                var message = OperationMessageFormatter.FormatBatchValidationIssue(validation.Issues[i], _paste);
                Add(message, message);
            }
        }
        else if (page < _starts.Count)
        {
            var (targetIndex, markIndex) = _starts[page];
            for (var item = 0; item < PageSize && targetIndex < _targets.Count; item++)
            {
                var target = _targets[targetIndex];
                var mark = target.CoveredMarks.Count == 0 ? null : target.CoveredMarks[markIndex];
                var source = mark?.NormalizedPath ?? target.SourcePath;
                var hidden = mark?.IsHidden == true ? " [hidden]" : "";
                if (markIndex > 0)
                    Add($"  covered: {source}{hidden}", source);
                else
                {
                    var tag = target.IsDirectory ? "[Folder]" : "[File]";
                    var label = $"{tag}{hidden} {source}";
                    if (validation is null)
                        Add(label, source);
                    else
                    {
                        var destination = validation.Targets[targetIndex].DestinationPath;
                        Add($"{label} -> {destination}", $"{source}\n-> {destination}");
                    }
                }

                if (++markIndex >= target.CoveredMarks.Count)
                {
                    targetIndex++;
                    markIndex = 0;
                }
            }
        }

        return (lines, paths);
    }
}
