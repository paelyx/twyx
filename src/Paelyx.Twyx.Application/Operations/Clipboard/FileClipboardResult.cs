namespace Paelyx.Twyx.Application.Operations.Clipboard;

public sealed record FileClipboardResult(FileClipboardStatus Status, FileClipboardSnapshot? Snapshot = null,
    uint ObservedVersion = 0);
