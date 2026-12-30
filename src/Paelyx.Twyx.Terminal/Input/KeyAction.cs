namespace Paelyx.Twyx.Terminal.Input;

public enum KeyAction
{
    // General
    ShowKeybindings,
    Quit,

    // Pane navigation
    MoveUp,
    MoveDown,
    MoveHome,
    MoveEnd,
    PageUp,
    PageDown,
    SwitchPane,
    Open,
    Parent,
    Expand,
    Collapse,
    CollapseAll,
    BranchUp,
    BranchDown,
    Refresh,
    SortByName,
    SortByType,
    SortByDate,
    SortBySize,
    ToggleMark,
    ToggleMarkAndAdvance,
    ToggleMarkAndRetreat,
    MarkAll,
    ClearMarks,

    // Quick filter
    FilterBackspace,
    FilterClear,

    // File operations
    GoToPath,
    ShowFavorites,
    AddFavorite,
    Rename,
    Copy,
    Move,
    NewFolder,
    Recycle,
    DeletePermanently,
    NewFile,
    CopyFullPath,
    CopyName,
    CancelOperation,

    // Drive selector
    SelectLeftDrive,
    SelectRightDrive,
    DrivePrevious,
    DriveNext,
    DriveConfirm,
    DriveCancel,
    DriveA,
    DriveB,
    DriveC,
    DriveD,
    DriveE,
    DriveF,
    DriveG,
    DriveH,
    DriveI,
    DriveJ,
    DriveK,
    DriveL,
    DriveM,
    DriveN,
    DriveO,
    DriveP,
    DriveQ,
    DriveR,
    DriveS,
    DriveT,
    DriveU,
    DriveV,
    DriveW,
    DriveX,
    DriveY,
    DriveZ,

    // Dialogs
    DialogNextControl,
    DialogPreviousControl,
    DialogPreviousButton,
    DialogNextButton,
    DialogActivate,
    DialogSubmit,
    ShowFullPath,
    DialogCancel,

    // Go to path
    GoToPathPreviousMatch,
    GoToPathNextMatch,
    GoToPathPageUp,
    GoToPathPageDown,
    GoToPathComplete,
    GoToPathSubmit,

    // Favorites list
    OpenFavorite,
    RenameFavorite,
    RemoveFavorite,

    // Scrollable lists (messages & help)
    ListUp,
    ListDown,
    ListPageUp,
    ListPageDown,
    ListHome,
    ListEnd,
    ListClose
}
