using System.Buffers;
using System.Text;
using Terminal.Gui.Drivers;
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
        bool canSelectDrive,
        bool isFilterActive = false,
        bool typeToFilter = false)
    {
        var context = isSelectingDrive && canSelectDrive
            ? InputContext.DriveSelector
            : isFilterActive
                ? InputContext.Filter
                : InputContext.Pane;

        if (!bindings.TryGetAction(context, key, out var action))
        {
            if (context == InputContext.DriveSelector)
            {
                if (TryExtractDrivePosition(key, out var position))
                    return new(MainWindowResolutionKind.SelectDriveByPosition, DrivePosition: position);

                return new(MainWindowResolutionKind.Swallowed);
            }

            if ((typeToFilter || isFilterActive) && TryExtractFilterText(key, out var text))
                return new(MainWindowResolutionKind.FilterText, FilterText: text);

            return new(MainWindowResolutionKind.Unhandled);
        }

        var descriptor = KeyActionCatalog.GetDescriptor(action);
        if (action == KeyAction.Quit)
            return new(MainWindowResolutionKind.Quit);

        if (action == KeyAction.ShowKeybindings)
            return new(MainWindowResolutionKind.ShowKeybindings);

        if (action == KeyAction.FilterBackspace)
            return new(MainWindowResolutionKind.FilterBackspace);

        if (action == KeyAction.FilterClear)
            return new(MainWindowResolutionKind.FilterClear);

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

        if (descriptor.FileCommand is { } fileCommand)
        {
            if ((fileCommand is FileCommand.GoToPath or FileCommand.CopyFullPath or FileCommand.CopyName or FileCommand.ShowFavorites or FileCommand.AddFavorite || hasCoordinator) &&
                (fileCommand == FileCommand.CancelOperation || availableCommands.Contains(fileCommand)))
                return new(MainWindowResolutionKind.FileCommand, FileCommand: fileCommand);

            return new(MainWindowResolutionKind.Swallowed);
        }

        return new(MainWindowResolutionKind.Unhandled);
    }

    internal static bool TryExtractDrivePosition(Key key, out int position)
    {
        position = 0;
        if (key is AltGrKey || key.IsCtrl || key.IsAlt || key.IsShift)
            return false;

        var physical = KeyGesture.NormalizePhysicalKey(key);
        if (physical is >= KeyCode.D1 and <= KeyCode.D9)
        {
            position = (int)(physical - KeyCode.D0);
            return true;
        }

        return false;
    }

    internal static bool TryExtractFilterText(Key key, out string text)
    {
        text = "";
        if (key is not AltGrKey)
        {
            if (key.IsCtrl || key.IsAlt)
                return false;

            var rawKey = key.KeyCode & ~(KeyCode.CtrlMask | KeyCode.AltMask | KeyCode.ShiftMask);
            if (IsNonTextKey(rawKey))
                return false;
        }

        var candidate = !string.IsNullOrEmpty(key.AssociatedText) ? key.AssociatedText : key.AsGrapheme;
        if (string.IsNullOrEmpty(candidate) || !IsPrintableText(candidate))
            return false;

        text = candidate;
        return true;
    }

    private static bool IsNonTextKey(KeyCode key)
    {
        var code = (uint)key;
        if (key is KeyCode.Null or KeyCode.Esc or KeyCode.Tab or KeyCode.Enter or KeyCode.Backspace or
            KeyCode.Delete or KeyCode.Insert or KeyCode.Home or KeyCode.End or KeyCode.PageUp or KeyCode.PageDown or
            KeyCode.CursorUp or KeyCode.CursorDown or KeyCode.CursorLeft or KeyCode.CursorRight or
            KeyCode.Clear or KeyCode.PrintScreen or KeyCode.MaxCodePoint)
            return true;

        return code is >= (uint)KeyCode.F1 and <= (uint)KeyCode.F24;
    }

    private static bool IsPrintableText(string candidate)
    {
        var span = candidate.AsSpan();
        var seenAny = false;
        while (!span.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(span, out var rune, out var consumed) != OperationStatus.Done || consumed <= 0)
                return false;

            if (Rune.IsControl(rune))
                return false;

            seenAny = true;
            span = span[consumed..];
        }

        return seenAny;
    }
}
