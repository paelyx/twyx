using System.Globalization;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Terminal.Input;
using Paelyx.Twyx.Terminal.Rendering;

namespace Paelyx.Twyx.Terminal.Operations;

internal static class OperationProgressFormatter
{
    private static readonly char[] SpinnerFrames = ['|', '/', '-', '\\'];

    public static string FormatProgress(
        FileOperationProgress progress,
        CommandKeyBindings bindings,
        int maxColumns,
        int spinnerTick,
        bool showKeyHints = true,
        bool isFilterActive = false)
    {
        string? cancelHint = null;
        if (showKeyHints &&
            progress.CanCancel &&
            bindings.GetPrimaryGesture(InputContext.Pane, KeyAction.CancelOperation) is { } cancelGesture)
        {
            var clearFilterGesture = isFilterActive
                ? bindings.GetPrimaryGesture(InputContext.Filter, KeyAction.FilterClear)
                : null;
            cancelHint = clearFilterGesture == cancelGesture
                ? $"{cancelGesture.Format()} Clear filter"
                : $"{cancelGesture.Format()} Cancel";
        }

        if (progress.Phase == FileOperationPhase.Cancelling)
            return "Cancelling…";

        var spinner = SpinnerFrames[Math.Abs(spinnerTick) % SpinnerFrames.Length];
        var batchPrefix = progress.BatchTotalTargets > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{progress.BatchCurrentTarget}/{progress.BatchTotalTargets} · ")
            : "";

        return progress.Phase switch
        {
            FileOperationPhase.Scanning => FormatScanning(progress, batchPrefix, spinner, cancelHint, maxColumns),
            FileOperationPhase.Moving or FileOperationPhase.Recycling when progress.IsIndeterminate =>
                AppendCancel(FormatIndeterminateAction(progress, batchPrefix, spinner), cancelHint, maxColumns),
            FileOperationPhase.Verifying when progress.IsIndeterminate =>
                AppendCancel($"{batchPrefix}Verifying… {spinner}", cancelHint, maxColumns),
            FileOperationPhase.Verifying => FormatVerifying(progress, batchPrefix, cancelHint, maxColumns),
            FileOperationPhase.RemovingOriginals => FormatRemovingOriginals(progress, batchPrefix, cancelHint, maxColumns),
            FileOperationPhase.Deleting => FormatDeleting(progress, batchPrefix, cancelHint, maxColumns),
            _ => FormatTransfer(progress, batchPrefix, cancelHint, maxColumns)
        };
    }

    public static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = Math.Max(0, bytes);
        var unitIndex = 0;
        while (value >= 1024 && unitIndex < units.Length - 1)
        {
            value /= 1024;
            unitIndex++;
        }

        return unitIndex == 0
            ? string.Create(CultureInfo.InvariantCulture, $"{(long)value} B")
            : $"{value.ToString(value >= 10 ? "0" : "0.0", CultureInfo.InvariantCulture)} {units[unitIndex]}";
    }

    private static string FormatIndeterminateAction(FileOperationProgress progress, string batchPrefix, char spinner)
    {
        var verb = progress.Phase == FileOperationPhase.Recycling ? "Recycling…" : "Moving…";
        return !string.IsNullOrEmpty(progress.CurrentItemName) && batchPrefix.Length > 0
            ? $"{batchPrefix}{verb} {progress.CurrentItemName} {spinner}"
            : $"{batchPrefix}{verb} {spinner}";
    }

    private static string FormatScanning(FileOperationProgress progress, string batchPrefix, char spinner, string? cancelHint, int maxColumns)
    {
        var text = progress.TotalItems > 0 && batchPrefix.Length == 0
            ? string.Create(CultureInfo.InvariantCulture, $"Scanning… {spinner}  {progress.TotalItems} items")
            : !string.IsNullOrEmpty(progress.CurrentItemName) && batchPrefix.Length > 0
                ? $"{batchPrefix}Scanning… {progress.CurrentItemName} {spinner}"
                : $"{batchPrefix}Scanning… {spinner}";
        return AppendCancel(text, cancelHint, maxColumns);
    }

    private static string FormatVerifying(FileOperationProgress progress, string batchPrefix, string? cancelHint, int maxColumns)
    {
        var pct = progress.TotalBytes > 0
            ? (int)Math.Clamp(progress.BytesProcessed * 100 / progress.TotalBytes, 0, 100)
            : progress.TotalItems > 0
                ? (int)Math.Clamp(progress.ItemsProcessed * 100 / progress.TotalItems, 0, 100)
                : 0;
        var body = string.Create(CultureInfo.InvariantCulture, $"{batchPrefix}Verifying…  {pct}%");
        if (!string.IsNullOrEmpty(progress.CurrentItemName))
        {
            var withName = string.Create(CultureInfo.InvariantCulture, $"{batchPrefix}Verifying…  {progress.CurrentItemName}  {pct}%");
            var full = AppendCancel(withName, cancelHint, maxColumns);
            if (TerminalText.MeasureColumns(full) <= maxColumns)
                return full;
        }

        return AppendCancel(body, cancelHint, maxColumns);
    }

    private static string FormatRemovingOriginals(FileOperationProgress progress, string batchPrefix, string? cancelHint, int maxColumns)
    {
        var text = progress.TotalItems > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{batchPrefix}Removing originals…  {progress.ItemsProcessed} / {progress.TotalItems}")
            : $"{batchPrefix}Removing originals…";
        return AppendCancel(text, cancelHint, maxColumns);
    }

    private static string FormatDeleting(FileOperationProgress progress, string batchPrefix, string? cancelHint, int maxColumns)
    {
        var pct = progress.TotalItems > 0
            ? (int)Math.Clamp(progress.ItemsProcessed * 100 / progress.TotalItems, 0, 100)
            : 0;
        var bar = FormatBar(pct);
        var text = string.Create(CultureInfo.InvariantCulture, $"{batchPrefix}Deleting  {bar} {pct}%  {progress.ItemsProcessed} / {progress.TotalItems} items");
        return AppendCancel(text, cancelHint, maxColumns);
    }

    private static string FormatTransfer(FileOperationProgress progress, string batchPrefix, string? cancelHint, int maxColumns)
    {
        var action = batchPrefix + (progress.Kind == FileOperationKind.Move ? "Move" : "Copy");
        int percent;
        string statsPart;
        if (progress.TotalBytes > 0)
        {
            percent = (int)Math.Clamp(progress.BytesProcessed * 100 / progress.TotalBytes, 0, 100);
            statsPart = $"{FormatBytes(progress.BytesProcessed)} / {FormatBytes(progress.TotalBytes)}";
        }
        else if (progress.TotalItems > 0)
        {
            percent = (int)Math.Clamp(progress.ItemsProcessed * 100 / progress.TotalItems, 0, 100);
            statsPart = string.Create(CultureInfo.InvariantCulture, $"{progress.ItemsProcessed} / {progress.TotalItems} items");
        }
        else
        {
            percent = 0;
            statsPart = "";
        }

        var progressBar = FormatBar(percent);
        var speedPart = progress.BytesPerSecond is > 0 and double bps ? $"{FormatBytes((long)bps)}/s" : null;

        var candidates = new List<string>(5);
        if (!string.IsNullOrEmpty(progress.CurrentItemName) && speedPart is not null)
            candidates.Add(JoinNonEmpty(action, progress.CurrentItemName, $"{progressBar} {percent}%", statsPart, speedPart, cancelHint));
        if (!string.IsNullOrEmpty(progress.CurrentItemName))
            candidates.Add(JoinNonEmpty(action, progress.CurrentItemName, $"{progressBar} {percent}%", statsPart, cancelHint));
        candidates.Add(JoinNonEmpty(action, $"{progressBar} {percent}%", statsPart, cancelHint));
        candidates.Add(JoinNonEmpty(action, $"{progressBar} {percent}%", cancelHint));
        candidates.Add(JoinNonEmpty(action, $"{percent}%", cancelHint));

        foreach (var candidate in candidates)
        {
            if (TerminalText.MeasureColumns(candidate) <= maxColumns)
                return candidate;
        }

        return TerminalText.Clip(candidates[^1], maxColumns);
    }

    private static string FormatBar(int percent)
    {
        const int width = 10;
        var filled = Math.Clamp(percent * width / 100, 0, width);
        return "[" + new string('#', filled) + new string('-', width - filled) + "]";
    }

    private static string AppendCancel(string text, string? cancelHint, int maxColumns)
    {
        if (cancelHint is null)
            return text;

        var combined = $"{text}  {cancelHint}";
        return TerminalText.MeasureColumns(combined) <= maxColumns ? combined : text;
    }

    private static string JoinNonEmpty(params string?[] parts) =>
        string.Join("  ", parts.Where(static p => !string.IsNullOrEmpty(p)));
}
