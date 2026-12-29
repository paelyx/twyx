using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Application.Paths;
using Paelyx.Twyx.FileSystem.Interop;

namespace Paelyx.Twyx.FileSystem.Inspection;

// Pin components from the root down. A metadata-only open does not enforce Windows share modes.
internal sealed class DirectoryGuard : IDisposable
{
    private readonly List<SafeFileHandle> _handles = [];

    public int OpenError { get; private set; }

    public FileOperationErrorCode HoldChain(string path, FileObjectId? excluded = null, FileObjectId? expected = null)
    {
        var error = HoldChain(path, out var id, excluded);
        return error == FileOperationErrorCode.None && expected is { } parent && !FileIdentity.SameId(parent, id)
            ? FileOperationErrorCode.VerificationMismatch
            : error;
    }

    public FileOperationErrorCode HoldChain(string path, out FileObjectId id, FileObjectId? excluded = null)
    {
        id = default;
        var components = new Stack<string>();
        for (string? current = path; !string.IsNullOrEmpty(current); current = PathComparison.GetParentPath(current))
            components.Push(current);

        while (components.TryPop(out var component))
        {
            var error = Hold(component, out id);
            if (error != FileOperationErrorCode.None)
                return error;
            if (excluded is { } source && FileIdentity.SameId(source, id))
                return FileOperationErrorCode.DestinationInsideSource;
        }

        return FileOperationErrorCode.None;
    }

    public FileOperationErrorCode HoldExpected(string path, FileObjectId expected, out bool invalidated)
    {
        var error = Hold(path, out var actual, out var identified, allowWrite: true);
        invalidated = Win32ErrorMapper.IsMissing(OpenError) || (identified && !FileIdentity.SameId(expected, actual));
        return invalidated && error == FileOperationErrorCode.None ? FileOperationErrorCode.VerificationMismatch : error;
    }

    public FileOperationErrorCode Hold(string path, out FileObjectId id, bool allowWrite = true) =>
        Hold(path, out id, out _, allowWrite);

    private FileOperationErrorCode Hold(string path, out FileObjectId id, out bool identified, bool allowWrite)
    {
        var handle = Kernel32.CreateFileW(
            Win32PathHelper.ToExtendedPath(path),
            Win32Constants.FileTraverse | Win32Constants.FileReadAttributes,
            allowWrite ? Win32Constants.FileShareRead | Win32Constants.FileShareWrite : Win32Constants.FileShareRead,
            0, Win32Constants.OpenExisting,
            Win32Constants.FileFlagBackupSemantics | Win32Constants.FileFlagOpenReparsePoint, 0);
        OpenError = handle.IsInvalid ? Marshal.GetLastPInvokeError() : 0;
        _handles.Add(handle);
        id = default;
        identified = !handle.IsInvalid && FileIdentity.TryGetFromHandle(handle, out id);
        if (!identified || (id.Attributes & Win32Constants.FileAttributeDirectory) == 0)
            return FileOperationErrorCode.VerificationMismatch;

        return IsSupported(path, id) ? FileOperationErrorCode.None : FileOperationErrorCode.UnsupportedReparsePoint;
    }

    // A reparse handle requires a positively identified tag, even if a path lookup reports a regular entry.
    public static bool IsSupported(string path, FileObjectId id) =>
        (id.Attributes & Win32Constants.FileAttributeReparsePoint) == 0 ||
        ReparsePointInspector.Inspect(path) is { Exists: true, ReparseTag: not 0, IsUnsupportedReparsePoint: false };

    public string? GetFinalPath()
    {
        var buffer = new char[512];
        var length = Kernel32.GetFinalPathNameByHandleW(_handles[^1], buffer, (uint)buffer.Length, 0);
        if (length >= buffer.Length)
        {
            buffer = new char[length];
            length = Kernel32.GetFinalPathNameByHandleW(_handles[^1], buffer, (uint)buffer.Length, 0);
        }

        return length == 0 || length >= buffer.Length
            ? null
            : Win32PathHelper.ToDisplayPath(new string(buffer, 0, (int)length));
    }

    public void Dispose()
    {
        foreach (var handle in _handles)
            handle.Dispose();
    }
}
