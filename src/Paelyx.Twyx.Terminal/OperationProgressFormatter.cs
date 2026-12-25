using System.Globalization;
using System.Text;
using Paelyx.Twyx.Application.Operations;

namespace Paelyx.Twyx.Terminal;

internal static class OperationProgressFormatter
{
    private static readonly char[] SpinnerFrames = ['|', '/', '-', '\\'];

    public static string FormatValidationError(NameValidationError error) => error switch
    {
        NameValidationError.Empty => "Name must not be empty.",
        NameValidationError.DotName => "'.' and '..' are not valid names.",
        NameValidationError.ContainsSeparator => "Name must not contain path separators.",
        NameValidationError.InvalidCharacters => "Name contains invalid or control characters.",
        NameValidationError.TrailingDotOrSpace => "Name must not end with a space or dot.",
        NameValidationError.ReservedDeviceName => "Reserved Windows device names are not allowed.",
        _ => "Invalid name."
    };

    public static string FormatProgress(
        FileOperationProgress progress,
        CommandKeyBindings bindings,
        int maxColumns,
        int spinnerTick)
    {
        var cancelHint = progress.CanCancel && bindings.GetGesture(FileCommand.CancelOperation) is { } cancelGesture
            ? $"{cancelGesture.Format()} Cancel"
            : null;

        if (progress.Phase == FileOperationPhase.Cancelling)
            return "Cancelling…";

        var spinner = SpinnerFrames[Math.Abs(spinnerTick) % SpinnerFrames.Length];

        if (progress.Phase == FileOperationPhase.Scanning)
        {
            var text = progress.TotalItems > 0
                ? $"Scanning… {spinner}  {progress.TotalItems} items"
                : $"Scanning… {spinner}";
            return AppendCancel(text, cancelHint, maxColumns);
        }

        if (progress.Phase is FileOperationPhase.Moving or FileOperationPhase.Recycling && progress.IsIndeterminate)
        {
            var verb = progress.Phase == FileOperationPhase.Recycling ? "Recycling…" : "Moving…";
            return AppendCancel($"{verb} {spinner}", cancelHint, maxColumns);
        }

        if (progress.Phase == FileOperationPhase.Verifying)
        {
            var pct = progress.TotalBytes > 0
                ? (int)Math.Clamp(progress.BytesProcessed * 100 / progress.TotalBytes, 0, 100)
                : progress.TotalItems > 0
                    ? (int)Math.Clamp(progress.ItemsProcessed * 100 / progress.TotalItems, 0, 100)
                    : 0;
            var body = $"Verifying…  {pct}%";
            if (!string.IsNullOrEmpty(progress.CurrentItemName))
            {
                var withName = $"Verifying…  {progress.CurrentItemName}  {pct}%";
                var full = AppendCancel(withName, cancelHint, maxColumns);
                if (TerminalText.MeasureColumns(full) <= maxColumns)
                    return full;
            }

            return AppendCancel(body, cancelHint, maxColumns);
        }

        if (progress.Phase == FileOperationPhase.RemovingOriginals)
        {
            var text = progress.TotalItems > 0
                ? $"Removing originals…  {progress.ItemsProcessed} / {progress.TotalItems}"
                : "Removing originals…";
            return AppendCancel(text, cancelHint, maxColumns);
        }

        if (progress.Phase == FileOperationPhase.Deleting)
        {
            var pct = progress.TotalItems > 0
                ? (int)Math.Clamp(progress.ItemsProcessed * 100 / progress.TotalItems, 0, 100)
                : 0;
            var bar = FormatBar(pct);
            var text = $"Deleting  {bar} {pct}%  {progress.ItemsProcessed} / {progress.TotalItems} items";
            return AppendCancel(text, cancelHint, maxColumns);
        }

        // Copying (or cross-volume move copy phase)
        var action = progress.Kind == FileOperationKind.Move ? "Move" : "Copy";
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
            statsPart = $"{progress.ItemsProcessed} / {progress.TotalItems} items";
        }
        else
        {
            percent = 0;
            statsPart = "";
        }

        var progressBar = FormatBar(percent);
        var speedPart = progress.BytesPerSecond is > 0 and double bps ? $"{FormatBytes((long)bps)}/s" : null;

        // Progressive degradation on narrow borders: drop speed first, then item name, then stats, keep bar + cancel.
        var candidates = new List<string>(4);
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

    public static string FormatSuccessStatus(FileOperationResult result)
    {
        if (result.Cancelled)
            return $"{FormatKindName(result.Kind)} cancelled";

        return result.Kind switch
        {
            FileOperationKind.Rename => $"Renamed to {Path.GetFileName(result.TargetPath ?? "")}",
            FileOperationKind.CreateFile => $"Created {Path.GetFileName(result.TargetPath ?? "")}",
            FileOperationKind.Copy => $"Copied {Path.GetFileName(result.TargetPath ?? "")}",
            FileOperationKind.Move => $"Moved {Path.GetFileName(result.TargetPath ?? "")}",
            FileOperationKind.Recycle => $"Moved to Recycle Bin: {Path.GetFileName(result.SourcePath ?? "")}",
            FileOperationKind.DeletePermanently => result.DeletedCount > 1
                ? $"Deleted {result.DeletedCount} items permanently"
                : $"Deleted {Path.GetFileName(result.SourcePath ?? "")} permanently",
            _ => "Done"
        };
    }

    public static (string Title, string Body) FormatErrorDialog(FileOperationResult result)
    {
        var title = result.ErrorCode == FileOperationErrorCode.PartialCompletion
            ? $"{FormatKindName(result.Kind)} Partially Completed"
            : $"{FormatKindName(result.Kind)} Failed";

        var sb = new StringBuilder();
        sb.AppendLine(result.Detail ?? DefaultErrorMessage(result.ErrorCode));

        if (!string.IsNullOrEmpty(result.SourcePath))
        {
            sb.AppendLine();
            sb.Append("Source: ").AppendLine(result.SourcePath);
        }

        if (!string.IsNullOrEmpty(result.TargetPath))
            sb.Append("Destination: ").AppendLine(result.TargetPath);

        if (result.DeletedCount > 0)
            sb.Append("Deleted items: ").AppendLine(result.DeletedCount.ToString(CultureInfo.InvariantCulture));

        if (!string.IsNullOrEmpty(result.StoppedPath))
            sb.Append("Stopped at: ").AppendLine(result.StoppedPath);

        if (!string.IsNullOrEmpty(result.CleanupFailedPath))
            sb.Append("Temporary data remaining: ").AppendLine(result.CleanupFailedPath);

        if (result.RemainingPaths is { Count: > 0 } remaining)
        {
            sb.AppendLine();
            sb.AppendLine(CultureInfo.InvariantCulture, $"Remaining original items ({remaining.Count}):");
            foreach (var item in remaining)
                sb.Append("  ").AppendLine(item);
        }

        return (title, sb.ToString().TrimEnd());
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
            ? $"{(long)value} B"
            : $"{value.ToString(value >= 10 ? "0" : "0.0", CultureInfo.InvariantCulture)} {units[unitIndex]}";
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

    private static string FormatKindName(FileOperationKind kind) => kind switch
    {
        FileOperationKind.Rename => "Rename",
        FileOperationKind.CreateFile => "Create file",
        FileOperationKind.Copy => "Copy",
        FileOperationKind.Move => "Move",
        FileOperationKind.Recycle => "Recycle",
        FileOperationKind.DeletePermanently => "Delete permanently",
        _ => "Operation"
    };

    private static string DefaultErrorMessage(FileOperationErrorCode code) => code switch
    {
        FileOperationErrorCode.NameAlreadyExists => "Name already exists.",
        FileOperationErrorCode.NotFound => "The item could not be found.",
        FileOperationErrorCode.ParentNotFound => "The target folder does not exist.",
        FileOperationErrorCode.AccessDenied => "Access denied.",
        FileOperationErrorCode.ReadOnlyProtected => "Cannot modify or remove a read-only file.",
        FileOperationErrorCode.DestinationInsideSource => "Cannot place a folder inside itself.",
        FileOperationErrorCode.SameObject => "Source and destination refer to the same item.",
        FileOperationErrorCode.UnsupportedReparsePoint => "Symbolic links, junctions, and unsupported reparse points are not supported.",
        FileOperationErrorCode.RecycleBinUnavailable => "Recycle Bin unavailable.",
        FileOperationErrorCode.VerificationMismatch => "Source and copied file did not match during verification. Originals were preserved.",
        FileOperationErrorCode.Cancelled => "Operation cancelled.",
        FileOperationErrorCode.PartialCompletion => "Operation stopped before completing all steps.",
        FileOperationErrorCode.OperationInProgress => "Operation in progress.",
        _ => "Operation failed."
    };
}
