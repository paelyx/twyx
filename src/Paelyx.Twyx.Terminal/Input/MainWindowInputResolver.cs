using Terminal.Gui.Input;

namespace Paelyx.Twyx.Terminal.Input;

internal static class MainWindowInputResolver
{
    public static MainWindowKeyResolution Resolve(
        Key key,
        CommandKeyBindings bindings,
        IReadOnlySet<FileCommand> availableCommands,
        bool hasCoordinator,
        bool isSelectingDrive,
        bool canSelectDrive)
    {
        var context = isSelectingDrive && canSelectDrive
            ? InputContext.DriveSelector
            : InputContext.Pane;

        if (!bindings.TryGetAction(context, key, out var action))
            return context == InputContext.DriveSelector
                ? new(MainWindowResolutionKind.Swallowed)
                : new(MainWindowResolutionKind.Unhandled);

        var descriptor = KeyActionCatalog.GetDescriptor(action);
        if (action == KeyAction.Quit)
            return new(MainWindowResolutionKind.Quit);

        if (action == KeyAction.ShowKeybindings)
            return new(MainWindowResolutionKind.ShowKeybindings);

        if (descriptor.DriveSide is { } side)
            return canSelectDrive
                ? new(MainWindowResolutionKind.BeginDriveSelection, DriveSide: side)
                : new(MainWindowResolutionKind.Swallowed);

        if (context == InputContext.DriveSelector)
        {
            if (action == KeyAction.DriveCancel)
                return new(MainWindowResolutionKind.CancelDriveSelection);
            if (action == KeyAction.DrivePrevious)
                return new(MainWindowResolutionKind.MoveDriveSelection, DriveDelta: -1);
            if (action == KeyAction.DriveNext)
                return new(MainWindowResolutionKind.MoveDriveSelection, DriveDelta: 1);
            if (action == KeyAction.DriveConfirm)
                return new(MainWindowResolutionKind.ConfirmDriveSelection);
            if (descriptor.DriveLetter is { } letter)
                return new(MainWindowResolutionKind.ConfirmDriveLetter, DriveLetter: letter);

            return new(MainWindowResolutionKind.Swallowed);
        }

        if (descriptor.NavigationCommand is { } command)
            return new(MainWindowResolutionKind.Navigation, Navigation: command);

        if (descriptor.FileCommand is { } fileCommand &&
            (fileCommand == FileCommand.GoToPath || hasCoordinator) &&
            (fileCommand == FileCommand.CancelOperation || availableCommands.Contains(fileCommand)))
            return new(MainWindowResolutionKind.FileCommand, FileCommand: fileCommand);

        return new(MainWindowResolutionKind.Unhandled);
    }
}
