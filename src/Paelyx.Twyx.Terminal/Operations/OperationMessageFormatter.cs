using System.Globalization;
using System.Text;
using Paelyx.Twyx.Application.Operations;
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
