using Paelyx.Twyx.Application.Navigation;

namespace Paelyx.Twyx.Terminal.Operations;

internal static class ClipboardMessageFormatter
{
    public static string FormatOutcome(ClipboardCopyOutcome outcome) => outcome.Result switch
    {
        ClipboardWriteResult.Success => outcome.Kind == ClipboardCopyKind.FullPath ? "Path copied" : "Name copied",
        ClipboardWriteResult.Busy => "Clipboard is busy. Try again.",
        ClipboardWriteResult.Changed => "Clipboard changed. Try again.",
        _ => "Clipboard is unavailable."
    };
}
