namespace Paelyx.Twyx.Application.Navigation;

public readonly record struct DriveBarState(
    DriveListing Drives,
    bool HasLoaded,
    PaneSide? ActiveSide,
    char? SelectedLetter)
{
    public bool IsSelecting => ActiveSide is not null;

    public static char? GetDriveLetter(string? path)
    {
        if (string.IsNullOrEmpty(path) || path.Length < 2 || path[1] != ':')
            return null;

        return char.IsAsciiLetter(path[0]) ? char.ToUpperInvariant(path[0]) : null;
    }
}
