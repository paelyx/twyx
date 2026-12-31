namespace Paelyx.Twyx.Application.Operations.Clipboard;

public interface IFileClipboard
{
    FileClipboardResult Read();
    FileClipboardResult Publish(IReadOnlyList<string> paths, FileOperationKind kind);
    FileClipboardResult UpdateCut(FileClipboardSnapshot expected, IReadOnlyList<string> remaining);
}
