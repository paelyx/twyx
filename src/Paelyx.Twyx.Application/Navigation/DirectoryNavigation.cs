using Paelyx.Twyx.Application.Navigation.Loading;

namespace Paelyx.Twyx.Application.Navigation;

internal sealed class DirectoryNavigation
{
    private DriveListing _drives = DriveListing.Empty;
    private bool _drivesLoaded;
    private PaneSide? _driveSelectionSide;
    private char? _selectedDriveLetter;

    public DirectoryPane Left { get; }
    public DirectoryPane Right { get; }
    public DirectoryPane Active { get; private set; }
    public DirectoryPane Inactive => Active == Left ? Right : Left;
    public DirectoryReadRequest InitialRead { get; }
    public DriveBarState DriveBar => new(_drives, _drivesLoaded, _driveSelectionSide, _selectedDriveLetter);

    public DirectoryNavigation(string path)
    {
        InitialRead = new DirectoryReadRequest(path, PaneSort.Default, CompleteInitialRead);
        Left = new DirectoryPane(InitialRead);
        Right = new DirectoryPane(InitialRead);
        Active = Left;
    }

    public DirectoryPane PaneFor(PaneSide side) => side == PaneSide.Left ? Left : Right;

    private bool CompleteInitialRead(DirectoryReadRequest request, DirectoryListing listing, PaneSort sortedWith)
    {
        var leftChanged = Left.Complete(request, listing, sortedWith);
        var rightChanged = Right.Complete(request, listing, sortedWith);
        return leftChanged || rightChanged;
    }

    public DirectoryReadRequest? Execute(NavigationCommand command, int rows)
    {
        if (command == NavigationCommand.SwitchPane)
        {
            Active = Active == Left ? Right : Left;
            return null;
        }

        if (command == NavigationCommand.Open)
            return ExecuteOpen(rows).DirectoryRead;

        return Active.Navigate(command, rows);
    }

    public OpenTarget ExecuteOpen(int rows) => Active.ResolveOpenTarget(rows);

    public void BeginDriveSelection(PaneSide side)
    {
        _driveSelectionSide = side;
        _selectedDriveLetter = ResolveInitialSelection(side);
    }

    public bool MoveDriveSelection(int delta)
    {
        if (_driveSelectionSide is null || _drives.Drives.IsEmpty || _selectedDriveLetter is not char current)
            return false;

        var index = _drives.IndexOf(current);
        if (index < 0)
        {
            _selectedDriveLetter = _drives.Drives[0].Letter;
            return true;
        }

        var next = Math.Clamp(index + delta, 0, _drives.Drives.Length - 1);
        if (next == index)
            return false;

        _selectedDriveLetter = _drives.Drives[next].Letter;
        return true;
    }

    public bool SelectDriveByPosition(int position)
    {
        if (_driveSelectionSide is null || _drives.Failed || position is < 1 or > 9 || position > _drives.Drives.Length)
            return false;

        var targetLetter = _drives.Drives[position - 1].Letter;
        if (_selectedDriveLetter == targetLetter)
            return false;

        _selectedDriveLetter = targetLetter;
        return true;
    }

    public bool CancelDriveSelection()
    {
        if (_driveSelectionSide is null)
            return false;

        _driveSelectionSide = null;
        _selectedDriveLetter = null;
        return true;
    }

    public DirectoryReadRequest? ConfirmDriveSelection(char? letterOverride = null)
    {
        if (_driveSelectionSide is not { } side)
            return null;

        var letter = letterOverride ?? _selectedDriveLetter;
        if (letter is not char targetLetter || !_drives.TryGetDrive(targetLetter, out var drive))
            return null;

        _driveSelectionSide = null;
        _selectedDriveLetter = null;
        var pane = PaneFor(side);
        Active = pane;
        return pane.OpenPath(drive.RootPath);
    }

    public bool ApplyDriveListing(DriveListing listing)
    {
        var prevLoaded = _drivesLoaded;
        var prevDrives = _drives;
        var prevSelected = _selectedDriveLetter;

        _drivesLoaded = true;
        _drives = listing;
        if (_driveSelectionSide is { } side)
        {
            if (listing.Failed || listing.Drives.IsEmpty)
                _selectedDriveLetter = null;
            else if (_selectedDriveLetter is not char current || !listing.Contains(current))
                _selectedDriveLetter = ResolveInitialSelection(side);
        }

        return !prevLoaded || !listing.SequenceEqual(prevDrives) || prevSelected != _selectedDriveLetter;
    }

    private char? ResolveInitialSelection(PaneSide side)
    {
        if (_drives.Failed || _drives.Drives.IsEmpty)
            return null;

        var currentDrive = DriveBarState.GetDriveLetter(PaneFor(side).Path);
        if (currentDrive is char letter && _drives.Contains(letter))
            return letter;

        return _drives.Drives[0].Letter;
    }

    public void Resize(int rows)
    {
        Left.EnsureVisible(rows);
        Right.EnsureVisible(rows);
    }
}
