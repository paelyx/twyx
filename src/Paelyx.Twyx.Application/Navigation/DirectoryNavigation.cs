using Paelyx.Twyx.Application.Navigation.Loading;

namespace Paelyx.Twyx.Application.Navigation;

internal sealed class DirectoryNavigation
{
    private readonly DirectoryPane _initialLeft;
    private readonly DirectoryPane _initialRight;
    private readonly PaneTabs _leftTabs;
    private readonly PaneTabs _rightTabs;
    private DriveListing _drives = DriveListing.Empty;
    private bool _drivesLoaded;
    private PaneSide _activeSide = PaneSide.Left;
    private PaneSide? _driveSelectionSide;
    private char? _selectedDriveLetter;

    public DirectoryPane Left => _leftTabs.Active;
    public DirectoryPane Right => _rightTabs.Active;
    public PaneTabStrip LeftTabs => _leftTabs.Strip;
    public PaneTabStrip RightTabs => _rightTabs.Strip;
    public PaneSide ActiveSide => _activeSide;
    public DirectoryPane Active => PaneFor(_activeSide);
    public DirectoryPane Inactive => PaneFor(_activeSide == PaneSide.Left ? PaneSide.Right : PaneSide.Left);
    public DirectoryReadRequest InitialRead { get; }
    public DriveBarState DriveBar => new(_drives, _drivesLoaded, _driveSelectionSide, _selectedDriveLetter);

    public DirectoryNavigation(string path)
    {
        InitialRead = new DirectoryReadRequest(path, PaneSort.Default, CompleteInitialRead);
        _initialLeft = new DirectoryPane(InitialRead);
        _initialRight = new DirectoryPane(InitialRead);
        _leftTabs = new PaneTabs(_initialLeft);
        _rightTabs = new PaneTabs(_initialRight);
    }

    public DirectoryPane PaneFor(PaneSide side) => TabsGroupFor(side).Active;

    public PaneTabStrip TabsFor(PaneSide side) => TabsGroupFor(side).Strip;

    private PaneTabs TabsGroupFor(PaneSide side) => side == PaneSide.Left ? _leftTabs : _rightTabs;

    public IEnumerable<DirectoryPane> EnumerateOpenPanes()
    {
        foreach (var pane in _leftTabs.EnumeratePanes())
            yield return pane;

        foreach (var pane in _rightTabs.EnumeratePanes())
            yield return pane;
    }

    private bool CompleteInitialRead(DirectoryReadRequest request, DirectoryListing listing, PaneSort sortedWith)
    {
        var leftChanged = _initialLeft.Complete(request, listing, sortedWith);
        var rightChanged = _initialRight.Complete(request, listing, sortedWith);
        return leftChanged || rightChanged;
    }

    public DirectoryReadRequest? Execute(NavigationCommand command, int rows) =>
        ExecuteCore(command, rows).ReadRequest;

    public TabCommandResult ExecuteCore(NavigationCommand command, int rows)
    {
        if (command == NavigationCommand.SwitchPane)
        {
            _activeSide = _activeSide == PaneSide.Left ? PaneSide.Right : PaneSide.Left;
            return new(Changed: true);
        }

        switch (command)
        {
            case NavigationCommand.PinTab:
                return TabsGroupFor(_activeSide).PinCurrent(rows);
            case NavigationCommand.PreviousTab:
                return TabsGroupFor(_activeSide).Switch(-1, rows);
            case NavigationCommand.NextTab:
                return TabsGroupFor(_activeSide).Switch(1, rows);
            case NavigationCommand.GoToTabHome:
                return TabsGroupFor(_activeSide).GoToHome(rows);
            case NavigationCommand.CloseTab:
                return TabsGroupFor(_activeSide).CloseActive(rows);
        }

        if (command == NavigationCommand.Open)
        {
            var read = ExecuteOpen(rows).DirectoryRead;
            return new(Changed: read is not null, ReadRequest: read);
        }

        var navRead = Active.Navigate(command, rows);
        return new(Changed: navRead is not null, ReadRequest: navRead);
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
        _activeSide = side;
        return PaneFor(side).OpenPath(drive.RootPath);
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

    public void Resize(int rows) => Resize(rows, rows);

    public void Resize(int leftRows, int rightRows)
    {
        _leftTabs.Resize(leftRows);
        _rightTabs.Resize(rightRows);
    }
}
