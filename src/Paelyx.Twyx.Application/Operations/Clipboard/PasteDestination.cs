using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Navigation.Refresh;

namespace Paelyx.Twyx.Application.Operations.Clipboard;

public sealed record PasteDestination(PaneSelectionAnchor Anchor, string Path, long TabVersion, long SideVersion, long RootVersion)
{
    public static PasteDestination? Capture(NavigationSession session) =>
        Ready(session)
            ? new(session.CaptureOperationAnchor(), session.Active.Path, CurrentVersion(session),
                session.SideVersion, session.Active.RootVersion)
            : null;

    public bool IsCurrent(NavigationSession session) =>
        ReferenceEquals(Anchor.Pane, session.Active) && Ready(session) &&
        session.Active.Path == Path && CurrentVersion(session) == TabVersion &&
        session.SideVersion == SideVersion && session.Active.RootVersion == RootVersion;

    private static bool Ready(NavigationSession session) =>
        session.Active.IsReadyForDirectoryOperation && session.Active.RefreshError is null;

    private static long CurrentVersion(NavigationSession session) =>
        session.ActiveSide == PaneSide.Left ? session.LeftTabs.Version : session.RightTabs.Version;
}
