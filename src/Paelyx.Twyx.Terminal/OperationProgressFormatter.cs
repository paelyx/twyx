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
                ? string.Create(CultureInfo.InvariantCulture, $"Scanning… {spinner}  {progress.TotalItems} items")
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
            var body = string.Create(CultureInfo.InvariantCulture, $"Verifying…  {pct}%");
            if (!string.IsNullOrEmpty(progress.CurrentItemName))
            {
                var withName = string.Create(CultureInfo.InvariantCulture, $"Verifying…  {progress.CurrentItemName}  {pct}%");
                var full = AppendCancel(withName, cancelHint, maxColumns);
                if (TerminalText.MeasureColumns(full) <= maxColumns)
                    return full;
            }

            return AppendCancel(body, cancelHint, maxColumns);
        }

        if (progress.Phase == FileOperationPhase.RemovingOriginals)
        {
            var text = progress.TotalItems > 0
                ? string.Create(CultureInfo.InvariantCulture, $"Removing originals…  {progress.ItemsProcessed} / {progress.TotalItems}")
                : "Removing originals…";
            return AppendCancel(text, cancelHint, maxColumns);
        }

        if (progress.Phase == FileOperationPhase.Deleting)
        {
            var pct = progress.TotalItems > 0
                ? (int)Math.Clamp(progress.ItemsProcessed * 100 / progress.TotalItems, 0, 100)
                : 0;
            var bar = FormatBar(pct);
            var text = string.Create(CultureInfo.InvariantCulture, $"Deleting  {bar} {pct}%  {progress.ItemsProcessed} / {progress.TotalItems} items");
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

    public static string FormatSuccessStatus(FileOperationResult result)
    {
        if (result.Cancelled)
            return $"{FormatKindName(result.Kind)} cancelled";

        return result.Kind switch
        {
            FileOperationKind.Rename => $"Renamed to {Path.GetFileName(result.TargetPath ?? "")}",
            FileOperationKind.CreateFile => $"Created {Path.GetFileName(result.TargetPath ?? "")}",
            FileOperationKind.CreateDirectory => $"Created folder: {Path.GetFileName(result.TargetPath ?? "")}",
            FileOperationKind.Copy => $"Copied {Path.GetFileName(result.TargetPath ?? "")}",
            FileOperationKind.Move => $"Moved {Path.GetFileName(result.TargetPath ?? "")}",
            FileOperationKind.Recycle => $"Moved to Recycle Bin: {Path.GetFileName(result.SourcePath ?? "")}",
            FileOperationKind.DeletePermanently => result.DeletedCount > 1
                ? string.Create(CultureInfo.InvariantCulture, $"Deleted {result.DeletedCount} items permanently")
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
        // Always format user-facing messages in English from structured codes (never echo OS-localized diagnostics).
        sb.AppendLine(FormatEnglishErrorSummary(result));

        if (result.FailedPhase is { } phase)
            sb.AppendLine(CultureInfo.InvariantCulture, $"Phase: {FormatPhaseName(phase)}");

        if (result.Win32Error is int code && code != 0)
        {
            var formattedCode = code < 0
                ? string.Create(CultureInfo.InvariantCulture, $"0x{code:X8}")
                : code.ToString(CultureInfo.InvariantCulture);
            sb.AppendLine(CultureInfo.InvariantCulture, $"System error code: {formattedCode}");
        }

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
            sb.Append("Temporary item remaining: ").AppendLine(result.CleanupFailedPath);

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
            ? string.Create(CultureInfo.InvariantCulture, $"{(long)value} B")
            : $"{value.ToString(value >= 10 ? "0" : "0.0", CultureInfo.InvariantCulture)} {units[unitIndex]}";
    }

    private static string FormatEnglishErrorSummary(FileOperationResult result)
    {
        if (result.ErrorCode == FileOperationErrorCode.PartialCompletion)
        {
            return result.Kind switch
            {
                FileOperationKind.Rename when !string.IsNullOrEmpty(result.CleanupFailedPath) =>
                    "Case rename failed and could not roll back. The item remains at the temporary path below.",
                FileOperationKind.Move when result.Cancelled =>
                    "Move cancelled after copying. Check the destination before removing any originals.",
                FileOperationKind.Move => result.MoveStopReason switch
                {
                    MoveStopReason.DestinationMissing => "Move stopped because a destination item is missing.",
                    MoveStopReason.DestinationChanged => "Move stopped because the destination no longer matches the copy.",
                    MoveStopReason.SourceChanged => "Move stopped because the source changed or could not be verified.",
                    MoveStopReason.VerifiedFileRemovalFailed => "The file matched its copy, but the original could not be removed.",
                    MoveStopReason.RemovalFailed => "Move stopped because an original item could not be removed.",
                    _ => "Move stopped because the source and destination could not be verified."
                },
                FileOperationKind.DeletePermanently when result.Cancelled =>
                    "Permanent deletion was cancelled. Items already deleted cannot be recovered.",
                FileOperationKind.DeletePermanently =>
                    "Permanent deletion stopped after an error. Items already deleted cannot be recovered.",
                _ => "Operation stopped before completing all steps."
            };
        }

        return result.ErrorCode switch
        {
            FileOperationErrorCode.NameAlreadyExists => "Name already exists.",
            FileOperationErrorCode.NotFound => "The item could not be found.",
            FileOperationErrorCode.ParentNotFound => "The target folder does not exist.",
            FileOperationErrorCode.AccessDenied => "Access denied or item is in use by another process.",
            FileOperationErrorCode.ReadOnlyProtected => "Cannot modify or remove a read-only file.",
            FileOperationErrorCode.DestinationInsideSource => "Cannot place a folder inside itself.",
            FileOperationErrorCode.SameObject => "Source and destination refer to the same item.",
            FileOperationErrorCode.UnsupportedReparsePoint => "Symbolic links, junctions, and unsupported reparse points are not supported.",
            FileOperationErrorCode.UnsupportedDirectoryStreams => "Folders with alternate data streams cannot be moved across volumes.",
            FileOperationErrorCode.RecycleBinUnavailable => "Recycle Bin unavailable. The original item was left in place.",
            FileOperationErrorCode.VerificationMismatch => "The item changed or could not be verified. No items were deleted.",
            FileOperationErrorCode.Cancelled => "Operation cancelled.",
            FileOperationErrorCode.OperationInProgress => "Operation in progress.",
            FileOperationErrorCode.InvalidPath => "Invalid path or item name.",
            FileOperationErrorCode.IoError => "A file system I/O error occurred.",
            _ => "Operation failed."
        };
    }

    private static string FormatPhaseName(FileOperationPhase phase) => phase switch
    {
        FileOperationPhase.Scanning => "Scanning",
        FileOperationPhase.Copying => "Copying",
        FileOperationPhase.Moving => "Moving",
        FileOperationPhase.Verifying => "Verifying",
        FileOperationPhase.RemovingOriginals => "Removing originals",
        FileOperationPhase.Recycling => "Recycling",
        FileOperationPhase.Deleting => "Deleting",
        FileOperationPhase.Cancelling => "Cancelling",
        _ => "Operation"
    };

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
        FileOperationKind.CreateDirectory => "Create folder",
        FileOperationKind.Copy => "Copy",
        FileOperationKind.Move => "Move",
        FileOperationKind.Recycle => "Recycle",
        FileOperationKind.DeletePermanently => "Delete permanently",
        _ => "Operation"
    };
}
