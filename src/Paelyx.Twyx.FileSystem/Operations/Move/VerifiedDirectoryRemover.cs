using System.Runtime.InteropServices;
using Paelyx.Twyx.FileSystem.Inspection;
using Paelyx.Twyx.FileSystem.Interop;
using Paelyx.Twyx.FileSystem.Operations.Copy;

namespace Paelyx.Twyx.FileSystem.Operations.Move;

internal static class VerifiedDirectoryRemover
{
    public static bool VerifyAndDelete(CopiedDirectoryRecord dir, out int? win32Error)
    {
        win32Error = null;

        // Pin source ancestors (excluding dir itself so DeleteAccess succeeds) and destination chain including dir.
        using var parents = new DirectoryGuard();
        if ((dir.Parent is not null && dir.Parent.VerifyAndHold(parents, destination: false) is not null) ||
            dir.VerifyAndHold(parents, destination: true) is not null)
        {
            if (parents.OpenError != 0)
                win32Error = parents.OpenError;
            return false;
        }

        // Verify original directory has no alternate data streams before removing.
        var dirStreams = StreamInspector.EnumerateAlternateDataStreams(dir.SourcePath);
        if (dirStreams.Status == StreamEnumerationStatus.Error ||
            (dirStreams.Status == StreamEnumerationStatus.Ok && dirStreams.AlternateStreams.Count > 0))
        {
            win32Error = dirStreams.Win32Error == 0 ? null : dirStreams.Win32Error;
            return false;
        }

        var extendedSrc = Win32PathHelper.ToExtendedPath(dir.SourcePath);
        using var srcHandle = Kernel32.CreateFileW(
            extendedSrc,
            Win32Constants.DeleteAccess | Win32Constants.FileReadAttributes,
            Win32Constants.FileShareRead,
            0,
            Win32Constants.OpenExisting,
            Win32Constants.FileFlagBackupSemantics | Win32Constants.FileFlagOpenReparsePoint,
            0);

        if (srcHandle.IsInvalid)
        {
            win32Error = Marshal.GetLastPInvokeError();
            return false;
        }

        if (!FileIdentity.TryGetFromHandle(srcHandle, out var currentSrcId) ||
            !FileIdentity.SameId(currentSrcId, dir.SourceId) ||
            (currentSrcId.Attributes & Win32Constants.FileAttributeDirectory) == 0 ||
            (currentSrcId.Attributes & Win32Constants.FileAttributeReparsePoint) != 0)
        {
            return false;
        }

        // FileDispositionInfo on a directory only succeeds if it is empty and deletes the verified inode.
        if (!FileHandleOperations.TryMarkForDeletion(srcHandle, out var delErr))
        {
            win32Error = delErr;
            return false;
        }

        return true;
    }
}
