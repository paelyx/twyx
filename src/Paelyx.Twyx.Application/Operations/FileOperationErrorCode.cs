namespace Paelyx.Twyx.Application.Operations;

public enum FileOperationErrorCode
{
    None,
    NameAlreadyExists,
    NotFound,
    ParentNotFound,
    AccessDenied,
    ReadOnlyProtected,
    DestinationInsideSource,
    SameObject,
    UnsupportedReparsePoint,
    RecycleBinUnavailable,
    VerificationMismatch,
    Cancelled,
    PartialCompletion,
    OperationInProgress,
    InvalidPath,
    IoError
}
