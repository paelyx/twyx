using System.Runtime.InteropServices;

namespace Paelyx.Twyx.FileSystem;

internal static partial class Win32DirectoryEnumerator
{
    private const int FindExInfoBasic = 1;
    private const int FindExSearchNameMatch = 0;
    private const int ErrorFileNotFound = 2;
    private const int ErrorNoMoreFiles = 18;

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

        var handle = FindFirstFileExW(searchPattern, FindExInfoBasic, out var data, FindExSearchNameMatch, 0, 0);
        if (handle == new nint(-1))
        {
            var err = Marshal.GetLastPInvokeError();
            return err == ErrorFileNotFound ? 0 : err;
        }

        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var name = data.GetFileName();
                if (name is not ("." or ".."))
                {
                    if (!onEntry(data))
                        return 0;
                }

                if (!FindNextFileW(handle, out data))
                {
                    var nextErr = Marshal.GetLastPInvokeError();
                    return nextErr == ErrorNoMoreFiles ? 0 : nextErr;
                }
            }
        }
        finally
        {
            FindClose(handle);
        }
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial nint FindFirstFileExW(
        string lpFileName,
        int fInfoLevelId,
        out Win32FindDataW lpFindFileData,
        int fSearchOp,
        nint lpSearchFilter,
        uint dwAdditionalFlags);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FindNextFileW(nint hFindFile, out Win32FindDataW lpFindFileData);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FindClose(nint hFindFile);
}
