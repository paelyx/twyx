using System.Globalization;
using System.Text;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Application.Operations.Batch;
using Paelyx.Twyx.Application.Operations.Validation;

namespace Paelyx.Twyx.Terminal.Operations;

internal static class OperationMessageFormatter
{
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
        }

        return (title, sb.ToString().TrimEnd());
    }

    public static string FormatBatchSuccessStatus(BatchExecutionResult batch)
    {
        if (batch.IsCleanCancellation)
            return $"{FormatKindName(batch.Kind)} cancelled";

        var count = batch.SucceededCount;
        var noun = count == 1 ? "item" : "items";
        return batch.Kind switch
        {
            FileOperationKind.Copy => string.Create(CultureInfo.InvariantCulture, $"Copied {count} {noun}"),
            FileOperationKind.Move => string.Create(CultureInfo.InvariantCulture, $"Moved {count} {noun}"),
            FileOperationKind.Recycle => string.Create(CultureInfo.InvariantCulture, $"Moved {count} {noun} to Recycle Bin"),
            FileOperationKind.DeletePermanently => string.Create(CultureInfo.InvariantCulture, $"Deleted {count} {noun} permanently"),
            _ => "Done"
        };
    }

    public static (string Title, string Body, IReadOnlyList<string> DetailLines) FormatBatchReport(BatchExecutionResult batch)
    {
        var kindName = FormatKindName(batch.Kind);
        var title = batch.SucceededCount > 0 || batch.PartialCount > 0
            ? $"{kindName} Partially Completed"
            : batch.Cancelled
                ? $"{kindName} Cancelled"
                : $"{kindName} Failed";

        var sb = new StringBuilder();
        var stopMessage = batch.StopReason switch
        {
            BatchStopReason.ValidationCancelled => "Operation cancelled during validation.",
            BatchStopReason.ValidationFailed => "Validation failed. No items were modified.",
            BatchStopReason.Cancelled => "Operation cancelled.",
            BatchStopReason.PartialCompletion => "Stopped after partial completion.",
            BatchStopReason.Failed => "Stopped after an error.",
            _ => null
        };
        if (stopMessage is not null)
            sb.AppendLine(stopMessage);

        sb.AppendLine(CultureInfo.InvariantCulture,
            $"Succeeded: {batch.SucceededCount}  Failed: {batch.FailedCount}  Partial: {batch.PartialCount}  Cancelled: {batch.CancelledCount}  Not started: {batch.NotStartedCount}");

        if (batch.SucceededCount > 0 || batch.PartialCount > 0)
            sb.AppendLine("Already completed changes remain on disk. No rollback was performed.");

        sb.AppendLine();
        sb.AppendLine("Item results:");

        var details = new List<string>(batch.Items.Count * 2);
        foreach (var item in batch.Items)
        {
            var statusLabel = item.Status switch
            {
                BatchItemStatus.Succeeded => "Succeeded",
                BatchItemStatus.Failed => "Failed",
                BatchItemStatus.Partial => "Partial",
                BatchItemStatus.Cancelled => "Cancelled",
                _ => "Not started"
            };

            var line = item.DestinationPath is { Length: > 0 } dst
                ? $"[{statusLabel}] {item.SourcePath} -> {dst}"
                : $"[{statusLabel}] {item.SourcePath}";
            details.Add(line);

            if (item.Status == BatchItemStatus.NotStarted && stopMessage is not null)
            {
                details.Add($"  Reason: {stopMessage}");
                continue;
            }

            if (item.Result is { } res && item.Status != BatchItemStatus.Succeeded)
            {
                details.Add($"  Reason: {FormatEnglishErrorSummary(res)}");

                if (res.FailedPhase is { } phase)
                    details.Add($"  Phase: {FormatPhaseName(phase)}");

                if (res.SourcePath is { Length: > 0 } source && source != item.SourcePath && source != res.StoppedPath)
                    details.Add($"  Source: {source}");

                if (res.Win32Error is int code && code != 0)
                {
                    var formattedCode = code < 0
                        ? string.Create(CultureInfo.InvariantCulture, $"0x{code:X8}")
                        : code.ToString(CultureInfo.InvariantCulture);
                    details.Add($"  System error code: {formattedCode}");
                }

                if (res.DeletedCount > 0)
                    details.Add(string.Create(CultureInfo.InvariantCulture, $"  Deleted items: {res.DeletedCount}"));

                if (!string.IsNullOrEmpty(res.StoppedPath))
                    details.Add($"  Stopped at: {res.StoppedPath}");

                if (!string.IsNullOrEmpty(res.CleanupFailedPath))
                    details.Add($"  Temporary item remaining: {res.CleanupFailedPath}");

                if (res.RemainingPaths is { Count: > 0 } remaining)
                {
                    details.Add(string.Create(CultureInfo.InvariantCulture, $"  Remaining original items ({remaining.Count}):"));
                    foreach (var rem in remaining)
                        details.Add($"    {rem}");
                }
            }
        }

        return (title, sb.ToString().TrimEnd(), details);
    }

    public static string FormatBatchValidationIssue(BatchValidationIssue issue)
    {
        return issue.Kind switch
        {
            BatchConflictKind.InvalidDestination => issue.ErrorCode switch
            {
                FileOperationErrorCode.AccessDenied => $"Destination folder is inaccessible: {issue.SourcePath}. Choose another folder.",
                FileOperationErrorCode.UnsupportedReparsePoint => $"Destination folder is an unsupported link/reparse point: {issue.SourcePath}. Choose a regular folder.",
                FileOperationErrorCode.ParentNotFound => $"Destination folder does not exist: {issue.SourcePath}. Enter an existing folder path.",
                _ => "Invalid destination folder path. Enter an existing folder path."
            },
            BatchConflictKind.DuplicateDestination =>
                $"Duplicate destination '{issue.DestinationPath}' for '{issue.ConflictingSourcePath}' and '{issue.SourcePath}'. Rename one item or unmark duplicates.",
            _ => issue.ErrorCode switch
            {
                FileOperationErrorCode.DestinationInspectionFailed =>
                    $"Cannot check destination '{issue.DestinationPath}'. Check permissions or choose another folder.",
                FileOperationErrorCode.NameAlreadyExists =>
                    $"Destination already exists: '{issue.DestinationPath}' (from '{issue.SourcePath}'). Choose another folder or remove the existing item.",
                FileOperationErrorCode.SameObject =>
                    $"Source and destination are the same object: '{issue.SourcePath}'. Choose a different destination folder.",
                FileOperationErrorCode.DestinationInsideSource =>
                    $"Cannot place folder '{issue.SourcePath}' inside itself ('{issue.DestinationPath}'). Choose a folder outside marked directories.",
                FileOperationErrorCode.NotFound =>
                    $"Source item no longer exists: '{issue.SourcePath}'. Close and review remaining marks.",
                FileOperationErrorCode.AccessDenied =>
                    $"Access denied for '{issue.SourcePath}'. Check permissions or close open handles.",
                FileOperationErrorCode.UnsupportedReparsePoint =>
                    $"Unsupported link/reparse point: '{issue.SourcePath}'. Unmark this item to continue.",
                FileOperationErrorCode.VerificationMismatch =>
                    $"Cannot verify source or destination: '{issue.SourcePath}'. Review the paths and try again.",
                _ => $"Cannot process '{issue.SourcePath}': {FormatEnglishErrorSummary(FileOperationResult.Failure(FileOperationKind.Copy, issue.ErrorCode))}."
            }
        };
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
            FileOperationErrorCode.UnsupportedDirectoryStreams when result.Kind == FileOperationKind.Copy =>
                "Folders with alternate data streams cannot be copied.",
            FileOperationErrorCode.UnsupportedDirectoryStreams => "Folders with alternate data streams cannot be moved across volumes.",
            FileOperationErrorCode.RecycleBinUnavailable => "Recycle Bin unavailable. The original item was left in place.",
            FileOperationErrorCode.VerificationMismatch => "The item changed or could not be verified. No items were deleted.",
            FileOperationErrorCode.Cancelled => "Operation cancelled.",
            FileOperationErrorCode.OperationInProgress => "Operation in progress.",
            FileOperationErrorCode.InvalidPath => "Invalid path or item name.",
            FileOperationErrorCode.DestinationInspectionFailed => "Could not check the destination. Check permissions or choose another folder.",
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
