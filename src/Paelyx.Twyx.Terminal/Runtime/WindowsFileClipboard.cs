using System.Runtime.InteropServices;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Navigation.Loading;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Application.Operations.Clipboard;

namespace Paelyx.Twyx.Terminal.Runtime;

public sealed class WindowsFileClipboard : IFileClipboard
{
    private const uint FileDrop = 15;
    private readonly WindowsClipboardAccess _access;
    private readonly uint _effect;
    private IWindowsClipboardNative Native => _access.Native;

    public WindowsFileClipboard() : this(null) { }

    internal WindowsFileClipboard(IWindowsClipboardNative? native, TimeProvider? clock = null)
    {
        _access = new WindowsClipboardAccess(native, clock);
        if (Native.IsSupported)
            _effect = Native.RegisterClipboardFormat("Preferred DropEffect");
    }

    public FileClipboardResult Read() => Open(ReadOpen);

    public FileClipboardResult Publish(IReadOnlyList<string> paths, FileOperationKind kind) =>
        Write(paths, kind, null);

    public FileClipboardResult UpdateCut(FileClipboardSnapshot expected, IReadOnlyList<string> remaining) =>
        expected.Kind != FileOperationKind.Move || expected.Version == 0
            ? new(FileClipboardStatus.Unavailable)
            : Write(remaining, FileOperationKind.Move, expected);

    private FileClipboardResult Write(IReadOnlyList<string> paths, FileOperationKind kind, FileClipboardSnapshot? expected)
    {
        if (_effect == 0)
            return new(FileClipboardStatus.Unavailable);

        nint drop = 0, effect = 0;
        try
        {
            if (paths.Count > 0 || expected is null)
            {
                if (kind is not (FileOperationKind.Copy or FileOperationKind.Move) ||
                    FileDropFormat.Encode(paths) is not { } bytes)
                    return new(FileClipboardStatus.InvalidData);

                drop = _access.PrepareHandle(bytes.Length, ptr => Marshal.Copy(bytes, 0, ptr, bytes.Length));
                effect = _access.PrepareHandle(sizeof(int), ptr => Marshal.WriteInt32(ptr, kind == FileOperationKind.Move ? 2 : 1));
                if (drop == 0 || effect == 0)
                    return new(FileClipboardStatus.Unavailable);
            }

            return Open(() =>
            {
                if (expected is not null)
                {
                    var version = Native.GetClipboardSequenceNumber();
                    if (version == 0)
                        return new(FileClipboardStatus.Unavailable);
                    if (version != expected.Version)
                        return new(FileClipboardStatus.Changed);
                    var current = ReadOpen();
                    if (current.Snapshot is null)
                        return new(FileClipboardStatus.Unavailable);
                    if (!expected.Matches(current.Snapshot))
                        return new(FileClipboardStatus.Changed);
                }

                if (!Native.EmptyClipboard())
                    return new(FileClipboardStatus.Unavailable);
                if (paths.Count == 0)
                    return new(FileClipboardStatus.Success);

                if (Native.SetClipboardData(FileDrop, drop) == 0)
                    return new(FileClipboardStatus.Unavailable);
                drop = 0; // Windows owns each handle as soon as its SetClipboardData succeeds.
                if (Native.SetClipboardData(_effect, effect) == 0)
                {
                    Native.EmptyClipboard();
                    return new(FileClipboardStatus.Unavailable);
                }
                effect = 0;
                return new(FileClipboardStatus.Success, new(paths, kind, Native.GetClipboardSequenceNumber()));
            });
        }
        finally
        {
            if (drop != 0)
                Native.GlobalFree(drop);
            if (effect != 0)
                Native.GlobalFree(effect);
        }
    }

    private FileClipboardResult ReadOpen()
    {
        if (!Native.IsClipboardFormatAvailable(FileDrop))
            return new(FileClipboardStatus.NoFiles);

        var bytes = ReadBlock(FileDrop, FileDropFormat.MaximumSize);
        if (bytes is null || FileDropFormat.Decode(bytes) is not { } paths)
            return new(FileClipboardStatus.InvalidData);

        var effect = ReadBlock(_effect, sizeof(int));
        var kind = effect is [2, 0, 0, 0] ? FileOperationKind.Move : FileOperationKind.Copy;
        // Delayed rendering may advance the sequence while reading a format.
        return new(FileClipboardStatus.Success, new(paths, kind, Native.GetClipboardSequenceNumber()));
    }

    private byte[]? ReadBlock(uint format, int limit)
    {
        var handle = Native.GetClipboardData(format);
        if (handle == 0)
            return null;
        var size = Native.GlobalSize(handle);
        if (size == 0 || size > (nuint)limit)
            return null;
        var ptr = Native.GlobalLock(handle);
        if (ptr == 0)
            return null;
        try
        {
            var bytes = new byte[(int)size];
            Marshal.Copy(ptr, bytes, 0, bytes.Length);
            return bytes;
        }
        finally
        {
            Native.GlobalUnlock(handle);
        }
    }

    private FileClipboardResult Open(Func<FileClipboardResult> work)
    {
        if (_effect == 0)
            return new(FileClipboardStatus.Unavailable);
        FileClipboardResult? result = null;
        var status = _access.WithClipboard(_access.Timestamp, ClipboardCopyRunner.DefaultBusyTimeout, () =>
        {
            result = work();
            return ClipboardWriteResult.Success;
        });
        return result ?? new(status == ClipboardWriteResult.Busy ? FileClipboardStatus.Busy : FileClipboardStatus.Unavailable);
    }
}
