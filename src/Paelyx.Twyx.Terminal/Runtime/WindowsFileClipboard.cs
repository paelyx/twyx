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

    internal IClipboardWriter TextWriter => new WindowsClipboardWriter(_access);
    public uint Version => _effect == 0 ? 0 : Native.GetClipboardSequenceNumber();

    public FileClipboardResult Read(uint? expectedVersion = null)
    {
        RawDrop? raw = null;
        var result = Open(() =>
        {
            // Check before reading formats so delayed rendering cannot trigger a false change.
            if (expectedVersion is > 0 && Version != expectedVersion.Value)
                return new(FileClipboardStatus.Changed, ObservedVersion: Version);
            raw = ReadOpen();
            return new(FileClipboardStatus.Success);
        });
        return raw is null ? result : raw.Decode();
    }

    public FileClipboardResult Publish(IReadOnlyList<string> paths, FileOperationKind kind, uint expectedVersion) =>
        Write(paths, kind, expectedVersion, null);

    public FileClipboardResult UpdateCut(FileClipboardSnapshot expected, IReadOnlyList<string> remaining) =>
        expected.Kind != FileOperationKind.Move
            ? new(FileClipboardStatus.Unavailable)
            : Write(remaining, FileOperationKind.Move, expected.Version, expected);

    public FileClipboardResult RestoreCut(uint emptyVersion, IReadOnlyList<string> remaining) =>
        Write(remaining, FileOperationKind.Move, emptyVersion, null, requireEmpty: true);

    private FileClipboardResult Write(IReadOnlyList<string> paths, FileOperationKind kind, uint expectedVersion,
        FileClipboardSnapshot? expected, bool requireEmpty = false)
    {
        if (_effect == 0 || expectedVersion == 0)
            return new(FileClipboardStatus.Unavailable);

        nint drop = 0, effect = 0;
        FileClipboardSnapshot? publication = null;
        try
        {
            if (paths.Count > 0 || expected is null)
            {
                publication = new(paths, kind, 0);
                if (!publication.IsValid || FileDropFormat.Encode(publication.Paths) is not { } bytes)
                    return new(FileClipboardStatus.InvalidData);

                drop = _access.PrepareHandle(bytes.Length, ptr => Marshal.Copy(bytes, 0, ptr, bytes.Length));
                effect = _access.PrepareHandle(sizeof(int), ptr => Marshal.WriteInt32(ptr, kind == FileOperationKind.Move ? 2 : 1));
                if (drop == 0 || effect == 0)
                    return new(FileClipboardStatus.Unavailable);
            }

            return Open(() =>
            {
                var version = Version;
                if (version == 0)
                    return new(FileClipboardStatus.Unavailable);
                if (requireEmpty)
                {
                    if (version != expectedVersion || !Native.IsClipboardEmpty())
                        return new(FileClipboardStatus.Changed);
                }
                else if (expected is null)
                {
                    if (!_access.CanPublish(expectedVersion, version))
                        return new(FileClipboardStatus.Changed);
                }
                else
                {
                    if (version != expected.Version)
                        return new(FileClipboardStatus.Changed);
                    var current = ReadOpen();
                    if (current.Version != 0 && current.Version != expected.Version)
                        return new(FileClipboardStatus.Changed);
                    if (current.Decode().Snapshot is not { } snapshot || !expected.Matches(snapshot))
                        return new(FileClipboardStatus.Unavailable);
                }

                if (!Native.EmptyClipboard())
                    return new(FileClipboardStatus.Unavailable);
                if (publication is null)
                {
                    _access.RecordWrite(version);
                    return new(FileClipboardStatus.Success);
                }

                if (Native.SetClipboardData(FileDrop, drop) == 0)
                    return AfterClearFailure();
                drop = 0; // Windows owns each handle as soon as its SetClipboardData succeeds.
                if (Native.SetClipboardData(_effect, effect) == 0)
                {
                    return Native.EmptyClipboard() ? AfterClearFailure() : new(FileClipboardStatus.Unavailable);
                }
                effect = 0;
                return new(FileClipboardStatus.Success, publication with { Version = _access.RecordWrite(version) });

                FileClipboardResult AfterClearFailure() => expected is null
                    ? new(FileClipboardStatus.Unavailable)
                    : new(FileClipboardStatus.Cleared, ObservedVersion: Version);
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

    private RawDrop ReadOpen()
    {
        if (!Native.IsClipboardFormatAvailable(FileDrop))
            return new(false, null, null, Version);

        var bytes = ReadBlock(FileDrop, FileDropFormat.MaximumSize);
        var effect = ReadBlock(_effect, sizeof(int));
        // Delayed rendering may advance the sequence while reading a format.
        return new(true, bytes, effect, Version);
    }

    private sealed record RawDrop(bool Available, byte[]? Bytes, byte[]? Effect, uint Version)
    {
        public FileClipboardResult Decode()
        {
            if (!Available)
                return new(FileClipboardStatus.NoFiles, ObservedVersion: Version);
            if (Bytes is null || FileDropFormat.Decode(Bytes) is not { } paths)
                return new(FileClipboardStatus.InvalidData, ObservedVersion: Version);

            var kind = Effect is [2, 0, 0, 0] ? FileOperationKind.Move : FileOperationKind.Copy;
            var snapshot = new FileClipboardSnapshot(paths, kind, Version);
            return snapshot.IsValid ? new(FileClipboardStatus.Success, snapshot) :
                new(FileClipboardStatus.InvalidData, ObservedVersion: Version);
        }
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
