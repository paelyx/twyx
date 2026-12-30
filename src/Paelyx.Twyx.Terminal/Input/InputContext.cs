namespace Paelyx.Twyx.Terminal.Input;

[Flags]
public enum InputContext
{
    None = 0,
    Pane = 1 << 0,
    DriveSelector = 1 << 1,
    DialogButton = 1 << 2,
    DialogTextField = 1 << 3,
    DialogList = 1 << 4,
    GoToPath = 1 << 5,
    Filter = 1 << 6,
    FavoritesList = 1 << 7,
    AllDialogs = DialogButton | DialogTextField | DialogList | GoToPath | FavoritesList,
    All = Pane | Filter | DriveSelector | AllDialogs
}
