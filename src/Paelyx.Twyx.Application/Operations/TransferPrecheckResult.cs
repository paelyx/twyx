namespace Paelyx.Twyx.Application.Operations;

public sealed record TransferPrecheckResult(
    bool IsValid,
    FileOperationErrorCode ErrorCode = FileOperationErrorCode.None,
    FileIdentityToken? SourceIdentity = null,
    int? Win32Error = null,
    bool SourceInvalidated = false)
{
    public static TransferPrecheckResult Valid(FileIdentityToken? sourceIdentity) =>
        new(true, SourceIdentity: sourceIdentity);

    public static TransferPrecheckResult Invalid(
        FileOperationErrorCode errorCode, int? win32Error = null, bool sourceInvalidated = false) =>
        new(false, errorCode, Win32Error: win32Error,
            SourceInvalidated: sourceInvalidated || errorCode == FileOperationErrorCode.NotFound);
}
