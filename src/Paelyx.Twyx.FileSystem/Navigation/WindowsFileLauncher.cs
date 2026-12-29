using System.ComponentModel;
using System.Diagnostics;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.FileSystem.Interop;

namespace Paelyx.Twyx.FileSystem.Navigation;

public sealed class WindowsFileLauncher : IFileLauncher
{
    private readonly Func<ProcessStartInfo, Process?> _startProcess;

    public WindowsFileLauncher()
        : this(Process.Start)
    {
    }

    internal WindowsFileLauncher(Func<ProcessStartInfo, Process?> startProcess)
    {
        ArgumentNullException.ThrowIfNull(startProcess);
        _startProcess = startProcess;
    }

    public FileLaunchResult Open(string fullPath)
    {
        var startInfo = CreateStartInfo(fullPath);
        try
        {
            using var process = _startProcess(startInfo);
            return FileLaunchResult.Success;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return FileLaunchResult.Failure(MapError(ex));
        }
    }

    internal static ProcessStartInfo CreateStartInfo(string fullPath) => new()
    {
        FileName = fullPath,
        UseShellExecute = true
    };

    internal static FileLaunchError MapError(Exception exception) => exception switch
    {
        Win32Exception win32 => MapWin32Error(win32.NativeErrorCode),
        FileNotFoundException or DirectoryNotFoundException => FileLaunchError.NotFound,
        UnauthorizedAccessException => FileLaunchError.AccessDenied,
        _ => FileLaunchError.Failed
    };

    internal static FileLaunchError MapWin32Error(int nativeErrorCode) => nativeErrorCode switch
    {
        Win32Constants.ErrorNoAssociation => FileLaunchError.NoAssociation,
        Win32Constants.ErrorFileNotFound or Win32Constants.ErrorPathNotFound => FileLaunchError.NotFound,
        Win32Constants.ErrorAccessDenied => FileLaunchError.AccessDenied,
        _ => FileLaunchError.Failed
    };
}
