namespace Paelyx.Twyx.Application.Operations.Clipboard;

public enum FileClipboardStatus
{
    Success,
    NoFiles,
    InvalidData,
    SourceUnavailable,
    Busy,
    Unavailable,
    Changed,
    Cleared
}
