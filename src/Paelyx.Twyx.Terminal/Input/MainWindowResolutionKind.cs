namespace Paelyx.Twyx.Terminal.Input;

internal enum MainWindowResolutionKind
{
    Unhandled,
    Swallowed,
    Quit,
    ShowKeybindings,
    BeginDriveSelection,
    MoveDriveSelection,
    SelectDriveByPosition,
    ConfirmDriveSelection,
    ConfirmDriveLetter,
    CancelDriveSelection,
    Navigation,
    FileCommand,
    FilterText,
    FilterBackspace,
    FilterClear
}
