namespace Paelyx.Twyx.Application.Navigation;

public readonly record struct ClipboardCopyRequest(ClipboardCopyKind Kind, string Text);
