using Paelyx.Twyx.Application.Operations;

namespace Paelyx.Twyx.FileSystem.Interop;

internal static class Win32ErrorMapper
{
    public static FileOperationResult MapFailure(
        FileOperationKind kind,
        int win32Error,
        string? sourcePath,
        string? targetPath,
        FileOperationPhase? failedPhase = null)
    {
        var code = win32Error switch
        {
            Win32Constants.ErrorAlreadyExists or Win32Constants.ErrorFileExists => FileOperationErrorCode.NameAlreadyExists,
            Win32Constants.ErrorFileNotFound => FileOperationErrorCode.NotFound,
            Win32Constants.ErrorPathNotFound => FileOperationErrorCode.ParentNotFound,
            Win32Constants.ErrorAccessDenied or Win32Constants.ErrorSharingViolation => FileOperationErrorCode.AccessDenied,
            _ => FileOperationErrorCode.IoError
        };

        return FileOperationResult.Failure(
            kind,
            code,
            sourcePath: sourcePath,
            targetPath: targetPath,
            win32Error: win32Error,
            failedPhase: failedPhase);
    }
}
