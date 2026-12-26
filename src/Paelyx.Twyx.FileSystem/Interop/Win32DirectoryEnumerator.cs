using System.Runtime.InteropServices;

namespace Paelyx.Twyx.FileSystem.Interop;

internal static class Win32DirectoryEnumerator
{
    /// <summary>
    /// Enumerates direct entries of a directory without following links and strictly checks
    /// ERROR_NO_MORE_FILES after FindNextFileW returns false so mid-enumeration I/O errors are never hidden.
    /// Returns 0 on success, or the Win32 error code on failure.
    /// </summary>
    public static int Enumerate(
        string directoryPath,
        Func<Win32FindDataW, bool> onEntry,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var extendedDir = Win32PathHelper.ToExtendedPath(directoryPath);
        var searchPattern = extendedDir.EndsWith('\\') ? extendedDir + "*" : extendedDir + "\\*";

        var handle = Kernel32.FindFirstFileExW(
            searchPattern,
            Win32Constants.FindExInfoBasic,
            out var data,
            Win32Constants.FindExSearchNameMatch,
            0,
            0);

        if (handle == Win32Constants.InvalidHandleValue)
        {
            var err = Marshal.GetLastPInvokeError();
            return err == Win32Constants.ErrorFileNotFound ? 0 : err;
        }

        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var name = data.GetFileName();
                if (name is not ("." or "..") && !onEntry(data))
                    return 0;

                if (!Kernel32.FindNextFileW(handle, out data))
                {
                    var nextErr = Marshal.GetLastPInvokeError();
                    return nextErr == Win32Constants.ErrorNoMoreFiles ? 0 : nextErr;
                }
            }
        }
        finally
        {
            Kernel32.FindClose(handle);
        }
    }
}
