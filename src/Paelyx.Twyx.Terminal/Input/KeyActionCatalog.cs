using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using Paelyx.Twyx.Application.Navigation;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Terminal.Gui.Views;

namespace Paelyx.Twyx.Terminal.Input;

public static class KeyActionCatalog
{
    public static IReadOnlyList<InputContext> LeafContexts { get; } =
    [
        InputContext.Pane,
        InputContext.Filter,
        InputContext.DriveSelector,
        InputContext.DialogButton,
        InputContext.DialogTextField,
        InputContext.DialogList,
        InputContext.GoToPath,
        InputContext.FavoritesList
    ];

    public static IReadOnlyList<KeyHelpGroup> HelpGroups { get; } =
    [
        KeyHelpGroup.General,
        KeyHelpGroup.Navigation,
        KeyHelpGroup.FileOperations,
        KeyHelpGroup.DriveSelector,
        KeyHelpGroup.Dialogs,
        KeyHelpGroup.GoToPath,
        KeyHelpGroup.Favorites,
        KeyHelpGroup.ScrollableLists
    ];

    public static IReadOnlyList<KeyActionDescriptor> All { get; } = BuildCatalog();

    private static readonly FrozenDictionary<string, KeyActionDescriptor> ById =
        All.ToFrozenDictionary(static d => d.Id, StringComparer.Ordinal);

    private static readonly FrozenDictionary<KeyAction, KeyActionDescriptor> ByAction =
        All.ToFrozenDictionary(static d => d.Action);

    private static readonly FrozenSet<KeyGesture> NativeTextFieldEditingGestures = BuildNativeTextFieldEditingGestures();

    public static bool TryGetById(string id, [NotNullWhen(true)] out KeyActionDescriptor? descriptor) =>
        ById.TryGetValue(id, out descriptor);

    public static KeyActionDescriptor GetDescriptor(KeyAction action) => ByAction[action];

    public static string GetContextDisplayName(InputContext context) => context switch
    {
        InputContext.Pane => "Pane",
        InputContext.Filter => "Filter",
        InputContext.DriveSelector => "Drive selector",
        InputContext.DialogButton => "Dialog buttons",
        InputContext.DialogTextField => "Dialog text field",
        InputContext.DialogList => "Scrollable list",
        InputContext.GoToPath => "Go to path",
        InputContext.FavoritesList => "Favorites list",
        _ => context.ToString()
    };

    public static string GetHelpGroupDisplayName(KeyHelpGroup group) => group switch
    {
        KeyHelpGroup.General => "General",
        KeyHelpGroup.Navigation => "Pane Navigation",
        KeyHelpGroup.FileOperations => "File Operations",
        KeyHelpGroup.DriveSelector => "Drive Selector",
        KeyHelpGroup.Dialogs => "Dialogs",
        KeyHelpGroup.GoToPath => "Go to Path",
        KeyHelpGroup.Favorites => "Favorites",
        KeyHelpGroup.ScrollableLists => "Scrollable Lists & Help",
        _ => group.ToString()
    };

    public static bool IsReservedForTextEditing(KeyGesture gesture)
    {
        // Printable ASCII letters, digits, brackets, and space (unmodified or Shift-only) are text input.
        if (!gesture.Ctrl && !gesture.Alt)
        {
            var code = (uint)gesture.Key;
            if (code is >= 'A' and <= 'Z' or >= '0' and <= '9' ||
                gesture.Key is (KeyCode)'[' or (KeyCode)']' or KeyCode.Space)
                return true;
        }

        return NativeTextFieldEditingGestures.Contains(gesture);
    }

    private static FrozenSet<KeyGesture> BuildNativeTextFieldEditingGestures()
    {
        var reserved = new HashSet<KeyGesture>();
        using var field = new TextField();
        foreach (var (key, binding) in field.KeyBindings.GetBindings())
        {
            // TwyxDialog.ConfigureTextField removes Enter -> Command.Accept so dialogSubmit/goToPathSubmit owns it.
            if (binding.Commands.Length == 1 && binding.Commands[0] == Command.Accept)
                continue;

            var physical = KeyGesture.NormalizePhysicalKey(key);
            if (physical == KeyCode.Null)
                continue;

            reserved.Add(new KeyGesture(physical, key.IsCtrl, key.IsAlt, key.IsShift));
        }

        return reserved.ToFrozenSet();
    }

    private static KeyActionDescriptor[] BuildCatalog()
    {
        const InputContext PaneOrFilter = InputContext.Pane | InputContext.Filter;

        var list = new List<KeyActionDescriptor>(101)
        {
            // General
            new(KeyAction.ShowKeybindings, "showKeybindings", "Show keyboard shortcuts", InputContext.All, KeyHelpGroup.General, HintLabel: "Help", HintCompactLabel: "Help", HintShortLabel: "Help"),
            new(KeyAction.Quit, "quit", "Quit Twyx", PaneOrFilter | InputContext.DriveSelector, KeyHelpGroup.General),

            // Pane navigation
            new(KeyAction.MoveUp, "moveUp", "Move cursor up", PaneOrFilter, KeyHelpGroup.Navigation, NavigationCommand: NavigationCommand.Up),
            new(KeyAction.MoveDown, "moveDown", "Move cursor down", PaneOrFilter, KeyHelpGroup.Navigation, NavigationCommand: NavigationCommand.Down),
            new(KeyAction.MoveHome, "moveHome", "Jump to first item", PaneOrFilter, KeyHelpGroup.Navigation, NavigationCommand: NavigationCommand.Home),
            new(KeyAction.MoveEnd, "moveEnd", "Jump to last item", PaneOrFilter, KeyHelpGroup.Navigation, NavigationCommand: NavigationCommand.End),
            new(KeyAction.PageUp, "pageUp", "Move one page up", PaneOrFilter, KeyHelpGroup.Navigation, NavigationCommand: NavigationCommand.PageUp),
            new(KeyAction.PageDown, "pageDown", "Move one page down", PaneOrFilter, KeyHelpGroup.Navigation, NavigationCommand: NavigationCommand.PageDown),
            new(KeyAction.SwitchPane, "switchPane", "Switch active pane", PaneOrFilter, KeyHelpGroup.Navigation, NavigationCommand: NavigationCommand.SwitchPane),
            new(KeyAction.Open, "open", "Open file or folder", PaneOrFilter, KeyHelpGroup.Navigation, NavigationCommand: NavigationCommand.Open),
            new(KeyAction.OpenInRightPane, "openInRightPane", "Open folder or reveal file in right pane", PaneOrFilter, KeyHelpGroup.Navigation, NavigationCommand: NavigationCommand.OpenInRightPane, HintLabel: "Open right", HintCompactLabel: "→Pane", HintShortLabel: "→P"),
            new(KeyAction.OpenInLeftPane, "openInLeftPane", "Open folder or reveal file in left pane", PaneOrFilter, KeyHelpGroup.Navigation, NavigationCommand: NavigationCommand.OpenInLeftPane, HintLabel: "Open left", HintCompactLabel: "←Pane", HintShortLabel: "←P"),
            new(KeyAction.HistoryBack, "historyBack", "Go back in folder history", PaneOrFilter, KeyHelpGroup.Navigation, NavigationCommand: NavigationCommand.HistoryBack, HintLabel: "Back", HintCompactLabel: "Back", HintShortLabel: "Bk"),
            new(KeyAction.HistoryForward, "historyForward", "Go forward in folder history", PaneOrFilter, KeyHelpGroup.Navigation, NavigationCommand: NavigationCommand.HistoryForward, HintLabel: "Forward", HintCompactLabel: "Fwd", HintShortLabel: "Fw"),
            new(KeyAction.Parent, "parent", "Go to parent folder", InputContext.Pane, KeyHelpGroup.Navigation, NavigationCommand: NavigationCommand.Parent),
            new(KeyAction.Expand, "expand", "Expand folder branch", PaneOrFilter, KeyHelpGroup.Navigation, NavigationCommand: NavigationCommand.Expand),
            new(KeyAction.Collapse, "collapse", "Collapse folder branch", PaneOrFilter, KeyHelpGroup.Navigation, NavigationCommand: NavigationCommand.Collapse),
            new(KeyAction.CollapseAll, "collapseAll", "Collapse all branches", PaneOrFilter, KeyHelpGroup.Navigation, NavigationCommand: NavigationCommand.CollapseAll),
            new(KeyAction.BranchUp, "branchUp", "Jump to previous branch", PaneOrFilter, KeyHelpGroup.Navigation, NavigationCommand: NavigationCommand.BranchUp),
            new(KeyAction.BranchDown, "branchDown", "Jump to next branch", PaneOrFilter, KeyHelpGroup.Navigation, NavigationCommand: NavigationCommand.BranchDown),
            new(KeyAction.Refresh, "refresh", "Refresh pane or retry", PaneOrFilter, KeyHelpGroup.Navigation, NavigationCommand: NavigationCommand.Refresh),
            new(KeyAction.SortByName, "sortByName", "Sort by name", PaneOrFilter, KeyHelpGroup.Navigation, NavigationCommand: NavigationCommand.SortByName, HintLabel: "Sort name", HintCompactLabel: "Name", HintShortLabel: "Name"),
            new(KeyAction.SortByType, "sortByType", "Sort by type", PaneOrFilter, KeyHelpGroup.Navigation, NavigationCommand: NavigationCommand.SortByType, HintLabel: "Sort type", HintCompactLabel: "Type", HintShortLabel: "Type"),
            new(KeyAction.SortByDate, "sortByDate", "Sort by date", PaneOrFilter, KeyHelpGroup.Navigation, NavigationCommand: NavigationCommand.SortByDate, HintLabel: "Sort date", HintCompactLabel: "Date", HintShortLabel: "Date"),
            new(KeyAction.SortBySize, "sortBySize", "Sort by size", PaneOrFilter, KeyHelpGroup.Navigation, NavigationCommand: NavigationCommand.SortBySize, HintLabel: "Sort size", HintCompactLabel: "Size", HintShortLabel: "Size"),
            new(KeyAction.ToggleMark, "toggleMark", "Toggle mark on focused item", InputContext.Pane, KeyHelpGroup.Navigation, NavigationCommand: NavigationCommand.ToggleMark, HintLabel: "Mark", HintCompactLabel: "Mark", HintShortLabel: "Mk"),
            new(KeyAction.ToggleMarkAndAdvance, "toggleMarkAndAdvance", "Toggle mark and move to next item", PaneOrFilter, KeyHelpGroup.Navigation, NavigationCommand: NavigationCommand.ToggleMarkAndAdvance, HintLabel: "Mark down", HintCompactLabel: "Mark↓", HintShortLabel: "Mk↓"),
            new(KeyAction.ToggleMarkAndRetreat, "toggleMarkAndRetreat", "Toggle mark and move to previous item", PaneOrFilter, KeyHelpGroup.Navigation, NavigationCommand: NavigationCommand.ToggleMarkAndRetreat, HintLabel: "Mark up", HintCompactLabel: "Mark↑", HintShortLabel: "Mk↑"),
            new(KeyAction.MarkAll, "markAll", "Mark all visible items", PaneOrFilter, KeyHelpGroup.Navigation, NavigationCommand: NavigationCommand.MarkAll),
            new(KeyAction.ClearMarks, "clearMarks", "Clear all marks", PaneOrFilter, KeyHelpGroup.Navigation, NavigationCommand: NavigationCommand.ClearMarks),
            new(KeyAction.PinTab, "pinTab", "Pin current folder tab", PaneOrFilter, KeyHelpGroup.Navigation, NavigationCommand: NavigationCommand.PinTab, HintLabel: "Pin tab", HintCompactLabel: "Pin", HintShortLabel: "Pin"),
            new(KeyAction.PreviousTab, "previousTab", "Switch to previous tab", PaneOrFilter, KeyHelpGroup.Navigation, NavigationCommand: NavigationCommand.PreviousTab, HintLabel: "Prev tab", HintCompactLabel: "Tab←", HintShortLabel: "T←"),
            new(KeyAction.NextTab, "nextTab", "Switch to next tab", PaneOrFilter, KeyHelpGroup.Navigation, NavigationCommand: NavigationCommand.NextTab, HintLabel: "Next tab", HintCompactLabel: "Tab→", HintShortLabel: "T→"),
            new(KeyAction.GoToTabHome, "goToTabHome", "Go to tab home folder", PaneOrFilter, KeyHelpGroup.Navigation, NavigationCommand: NavigationCommand.GoToTabHome, HintLabel: "Tab home", HintCompactLabel: "Home", HintShortLabel: "Hm"),
            new(KeyAction.CloseTab, "closeTab", "Close active tab", PaneOrFilter, KeyHelpGroup.Navigation, NavigationCommand: NavigationCommand.CloseTab, HintLabel: "Close tab", HintCompactLabel: "Close", HintShortLabel: "Cls"),
            new(KeyAction.FilterBackspace, "filterBackspace", "Delete last filter character", InputContext.Filter, KeyHelpGroup.Navigation, HintLabel: "Delete char", HintCompactLabel: "Del", HintShortLabel: "Del"),
            new(KeyAction.FilterClear, "filterClear", "Clear active filter", InputContext.Filter, KeyHelpGroup.Navigation, HintLabel: "Clear filter", HintCompactLabel: "Clear", HintShortLabel: "Clr"),

            // File operations (preserve all 9 existing action IDs)
            new(KeyAction.GoToPath, "goToPath", "Go to path", PaneOrFilter, KeyHelpGroup.FileOperations, FileCommand: FileCommand.GoToPath, HintLabel: "Go to path", HintCompactLabel: "Path", HintShortLabel: "Path"),
            new(KeyAction.ShowFavorites, "showFavorites", "Open favorite folders", PaneOrFilter, KeyHelpGroup.Favorites, FileCommand: FileCommand.ShowFavorites, HintLabel: "Favorites", HintCompactLabel: "Fav", HintShortLabel: "Fav"),
            new(KeyAction.AddFavorite, "addFavorite", "Add folder to favorites", PaneOrFilter, KeyHelpGroup.Favorites, FileCommand: FileCommand.AddFavorite, HintLabel: "Add fav", HintCompactLabel: "Fav+", HintShortLabel: "Fv+"),
            new(KeyAction.Rename, "rename", "Rename selected item", PaneOrFilter, KeyHelpGroup.FileOperations, FileCommand: FileCommand.Rename, HintLabel: "Rename", HintCompactLabel: "Rename", HintShortLabel: "Ren"),
            new(KeyAction.Copy, "copy", "Copy marked items or selected item", PaneOrFilter, KeyHelpGroup.FileOperations, FileCommand: FileCommand.Copy, HintLabel: "Copy", HintCompactLabel: "Copy", HintShortLabel: "Cp"),
            new(KeyAction.Move, "move", "Move marked items or selected item", PaneOrFilter, KeyHelpGroup.FileOperations, FileCommand: FileCommand.Move, HintLabel: "Move", HintCompactLabel: "Move", HintShortLabel: "Mv"),
            new(KeyAction.NewFolder, "newFolder", "Create new folder", PaneOrFilter, KeyHelpGroup.FileOperations, FileCommand: FileCommand.NewFolder, HintLabel: "New folder", HintCompactLabel: "Folder", HintShortLabel: "Folder"),
            new(KeyAction.Recycle, "recycle", "Move marked items or selected item to Recycle Bin", PaneOrFilter, KeyHelpGroup.FileOperations, FileCommand: FileCommand.Recycle, HintLabel: "Recycle", HintCompactLabel: "Recycle", HintShortLabel: "Rec"),
            new(KeyAction.DeletePermanently, "deletePermanently", "Delete marked items or selected item permanently", PaneOrFilter, KeyHelpGroup.FileOperations, FileCommand: FileCommand.DeletePermanently, HintLabel: "Delete", HintCompactLabel: "Delete", HintShortLabel: "Del"),
            new(KeyAction.NewFile, "newFile", "Create new file", PaneOrFilter, KeyHelpGroup.FileOperations, FileCommand: FileCommand.NewFile, HintLabel: "New file", HintCompactLabel: "File", HintShortLabel: "File"),
            new(KeyAction.CopyFiles, "copyFiles", "Copy files to clipboard", PaneOrFilter, KeyHelpGroup.FileOperations, FileCommand: FileCommand.CopyFiles, HintLabel: "Copy files", HintCompactLabel: "Copy", HintShortLabel: "Cp"),
            new(KeyAction.CutFiles, "cutFiles", "Cut files to clipboard", PaneOrFilter, KeyHelpGroup.FileOperations, FileCommand: FileCommand.CutFiles, HintLabel: "Cut files", HintCompactLabel: "Cut", HintShortLabel: "Cut"),
            new(KeyAction.PasteFiles, "pasteFiles", "Paste files into current folder", PaneOrFilter, KeyHelpGroup.FileOperations, FileCommand: FileCommand.PasteFiles, HintLabel: "Paste files", HintCompactLabel: "Paste", HintShortLabel: "Paste"),
            new(KeyAction.CopyFullPath, "copyFullPath", "Copy full path", PaneOrFilter, KeyHelpGroup.FileOperations, FileCommand: FileCommand.CopyFullPath, HintLabel: "Copy path", HintCompactLabel: "CPath", HintShortLabel: "CPath"),
            new(KeyAction.CopyName, "copyName", "Copy name", PaneOrFilter, KeyHelpGroup.FileOperations, FileCommand: FileCommand.CopyName, HintLabel: "Copy name", HintCompactLabel: "CName", HintShortLabel: "CName"),
            new(KeyAction.CancelOperation, "cancelOperation", "Cancel active file operation", InputContext.Pane, KeyHelpGroup.FileOperations, FileCommand: FileCommand.CancelOperation),

            // Drive selector
            new(KeyAction.SelectLeftDrive, "selectLeftDrive", "Select left pane drive", PaneOrFilter | InputContext.DriveSelector, KeyHelpGroup.DriveSelector, DriveSide: PaneSide.Left),
            new(KeyAction.SelectRightDrive, "selectRightDrive", "Select right pane drive", PaneOrFilter | InputContext.DriveSelector, KeyHelpGroup.DriveSelector, DriveSide: PaneSide.Right),
            new(KeyAction.DrivePrevious, "drivePrevious", "Highlight previous drive", InputContext.DriveSelector, KeyHelpGroup.DriveSelector),
            new(KeyAction.DriveNext, "driveNext", "Highlight next drive", InputContext.DriveSelector, KeyHelpGroup.DriveSelector),
            new(KeyAction.DriveConfirm, "driveConfirm", "Open highlighted drive", InputContext.DriveSelector, KeyHelpGroup.DriveSelector),
            new(KeyAction.DriveCancel, "driveCancel", "Cancel drive selection", InputContext.DriveSelector, KeyHelpGroup.DriveSelector),
        };

        for (var i = 0; i < 26; i++)
        {
            var letter = (char)('A' + i);
            var action = (KeyAction)((int)KeyAction.DriveA + i);
            list.Add(new(
                action,
                $"drive{letter}",
                $"Open drive {letter}:",
                InputContext.DriveSelector,
                KeyHelpGroup.DriveSelector,
                DriveLetter: letter));
        }

        // Dialogs
        list.AddRange(
        [
            new(KeyAction.DialogNextControl, "dialogNextControl", "Next dialog control", InputContext.DialogButton | InputContext.DialogTextField | InputContext.DialogList | InputContext.FavoritesList, KeyHelpGroup.Dialogs),
            new(KeyAction.DialogPreviousControl, "dialogPreviousControl", "Previous dialog control", InputContext.DialogButton | InputContext.DialogTextField | InputContext.DialogList | InputContext.FavoritesList, KeyHelpGroup.Dialogs),
            new(KeyAction.DialogPreviousButton, "dialogPreviousButton", "Previous dialog button", InputContext.DialogButton, KeyHelpGroup.Dialogs),
            new(KeyAction.DialogNextButton, "dialogNextButton", "Next dialog button", InputContext.DialogButton, KeyHelpGroup.Dialogs),
            new(KeyAction.DialogActivate, "dialogActivate", "Activate focused button", InputContext.DialogButton, KeyHelpGroup.Dialogs),
            new(KeyAction.DialogSubmit, "dialogSubmit", "Submit dialog text field", InputContext.DialogTextField, KeyHelpGroup.Dialogs),
            new(KeyAction.ShowFullPath, "showFullPath", "Show full path preview", InputContext.DialogTextField | InputContext.DialogButton | InputContext.DialogList | InputContext.FavoritesList, KeyHelpGroup.Dialogs),
            new(KeyAction.DialogCancel, "dialogCancel", "Cancel or close dialog", InputContext.AllDialogs, KeyHelpGroup.Dialogs),

            // Go to path
            new(KeyAction.GoToPathPreviousMatch, "goToPathPreviousMatch", "Previous matching folder", InputContext.GoToPath, KeyHelpGroup.GoToPath),
            new(KeyAction.GoToPathNextMatch, "goToPathNextMatch", "Next matching folder", InputContext.GoToPath, KeyHelpGroup.GoToPath),
            new(KeyAction.GoToPathPageUp, "goToPathPageUp", "Previous page of matches", InputContext.GoToPath, KeyHelpGroup.GoToPath),
            new(KeyAction.GoToPathPageDown, "goToPathPageDown", "Next page of matches", InputContext.GoToPath, KeyHelpGroup.GoToPath),
            new(KeyAction.GoToPathComplete, "goToPathComplete", "Complete selected folder", InputContext.GoToPath, KeyHelpGroup.GoToPath),
            new(KeyAction.GoToPathSubmit, "goToPathSubmit", "Go to entered path", InputContext.GoToPath, KeyHelpGroup.GoToPath),

            // Favorites list
            new(KeyAction.OpenFavorite, "openFavorite", "Open selected favorite folder", InputContext.FavoritesList, KeyHelpGroup.Favorites),
            new(KeyAction.RenameFavorite, "renameFavorite", "Rename selected favorite", InputContext.FavoritesList, KeyHelpGroup.Favorites),
            new(KeyAction.RemoveFavorite, "removeFavorite", "Remove selected favorite", InputContext.FavoritesList, KeyHelpGroup.Favorites),

            // Scrollable lists (messages & help)
            new(KeyAction.ListUp, "listUp", "Scroll list up", InputContext.DialogList | InputContext.FavoritesList, KeyHelpGroup.ScrollableLists),
            new(KeyAction.ListDown, "listDown", "Scroll list down", InputContext.DialogList | InputContext.FavoritesList, KeyHelpGroup.ScrollableLists),
            new(KeyAction.ListPageUp, "listPageUp", "Scroll list one page up", InputContext.DialogList | InputContext.FavoritesList, KeyHelpGroup.ScrollableLists),
            new(KeyAction.ListPageDown, "listPageDown", "Scroll list one page down", InputContext.DialogList | InputContext.FavoritesList, KeyHelpGroup.ScrollableLists),
            new(KeyAction.ListHome, "listHome", "Scroll to top of list", InputContext.DialogList | InputContext.FavoritesList, KeyHelpGroup.ScrollableLists),
            new(KeyAction.ListEnd, "listEnd", "Scroll to bottom of list", InputContext.DialogList | InputContext.FavoritesList, KeyHelpGroup.ScrollableLists),
            new(KeyAction.ListClose, "listClose", "Close dialog from list", InputContext.DialogList, KeyHelpGroup.ScrollableLists)
        ]);

        return list.ToArray();
    }
}
