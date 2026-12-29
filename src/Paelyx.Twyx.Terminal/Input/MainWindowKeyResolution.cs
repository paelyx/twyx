using Paelyx.Twyx.Application.Navigation;

namespace Paelyx.Twyx.Terminal.Input;

internal readonly record struct MainWindowKeyResolution(
    MainWindowResolutionKind Kind,
    NavigationCommand? Navigation = null,
    FileCommand? FileCommand = null,
    PaneSide? DriveSide = null,
    int DriveDelta = 0,
    char? DriveLetter = null,
    string? FilterText = null,
    int DrivePosition = 0)
{
    public bool IsHandled => Kind != MainWindowResolutionKind.Unhandled;
}
