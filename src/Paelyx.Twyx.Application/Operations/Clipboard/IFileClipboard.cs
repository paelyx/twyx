namespace Paelyx.Twyx.Application.Operations.Clipboard;

public interface IFileClipboard
{
    uint Version { get; }
    FileClipboardResult Read(uint? expectedVersion = null);
    FileClipboardResult Publish(IReadOnlyList<string> paths, FileOperationKind kind, uint expectedVersion);
    FileClipboardResult UpdateCut(FileClipboardSnapshot expected, IReadOnlyList<string> remaining);
    FileClipboardResult RestoreCut(uint emptyVersion, IReadOnlyList<string> remaining);
}
