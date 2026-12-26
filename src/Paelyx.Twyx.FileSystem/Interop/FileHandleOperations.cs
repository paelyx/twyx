using Microsoft.Win32.SafeHandles;

namespace Paelyx.Twyx.FileSystem.Interop;

internal static class FileHandleOperations
{
    public static bool TryClearReadOnly(SafeFileHandle handle, uint currentAttributes, out int win32Error)
    {
        if ((currentAttributes & Win32Constants.FileAttributeReadOnly) == 0)
        {
            win32Error = 0;
            return true;
        }

        var cleared = currentAttributes & ~Win32Constants.FileAttributeReadOnly;
        if (cleared == 0)
            cleared = Win32Constants.FileAttributeNormal;

        return Kernel32.TrySetFileAttributes(handle, cleared, out win32Error);
    }

    public static bool TryMarkForDeletion(SafeFileHandle handle, out int win32Error) =>
        Kernel32.TrySetDeleteDisposition(handle, out win32Error);

    public static bool ReadAllChunk(SafeFileHandle handle, byte[] buffer, out int totalRead)
    {
        totalRead = 0;
        while (totalRead < buffer.Length)
        {
            if (!Kernel32.ReadFile(handle, ref buffer[totalRead], (uint)(buffer.Length - totalRead), out var bytesRead, 0))
                return false;

            if (bytesRead == 0)
                break;

            totalRead += (int)bytesRead;
        }

        return true;
    }
}
