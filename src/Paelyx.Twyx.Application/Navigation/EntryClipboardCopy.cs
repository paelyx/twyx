namespace Paelyx.Twyx.Application.Navigation;

public static class EntryClipboardCopy
{
    public static ClipboardCopyRequest? CaptureTarget(NavigationSession session, ClipboardCopyKind kind)
    {
        ArgumentNullException.ThrowIfNull(session);

        var pane = session.Active;
        if (pane.IsParentSelected || !pane.IsReadyForEntryOperation || pane.SelectedEntry is not { } selected)
            return null;

        var text = kind == ClipboardCopyKind.FullPath ? selected.FullPath : selected.Entry.Name;
        return new ClipboardCopyRequest(kind, text);
    }
}
