namespace Paelyx.Twyx.Application.Operations;

public sealed record TransferPrecheckResult(
    bool IsValid,
    FileOperationErrorCode ErrorCode = FileOperationErrorCode.None,
    string? SourcePath = null,
    string? DestinationPath = null,
    bool IsDirectory = false,
    FileIdentityToken? SourceIdentity = null,
    int? Win32Error = null)
{
    public static TransferPrecheckResult Valid(
        string sourcePath,
        string destinationPath,
        bool isDirectory,
        FileIdentityToken? sourceIdentity = null) =>
        new(true, FileOperationErrorCode.None, sourcePath, destinationPath, isDirectory, sourceIdentity);

    public static TransferPrecheckResult Invalid(
        FileOperationErrorCode errorCode,
        string? sourcePath = null,
        string? destinationPath = null,
        int? win32Error = null) =>
        new(false, errorCode, sourcePath, destinationPath, Win32Error: win32Error);
}
