using System.Collections.Concurrent;
using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Navigation.Refresh;
using Paelyx.Twyx.Application.Paths;
using Xunit;
using static Paelyx.Twyx.Application.Navigation.NavigationCommand;

namespace Paelyx.Twyx.Host.Tests.Application.Navigation;

public sealed class DriveSelectionTests
{
    private static readonly DriveListing ThreeDrives = new([
        new('C', @"C:\"),
        new('D', @"D:\"),
        new('E', @"E:\")
    ]);

    [Fact]
    public async Task BeginMoveConfirmAndCancel_RespectsTargetPaneBoundariesAndFocus()
    {
        var readCalls = new List<string>();
        using var posted = new BlockingCollection<Action>();
        var redraws = 0;
        using var session = new NavigationSession(
            @"C:\Work",
            (path, _) =>
            {
                readCalls.Add(path);
                return new DirectoryListing([new("item.txt", false)]);
            },
            _ => ThreeDrives);
        session.Resize(10);

        await StartAndWaitForDrivesAsync(session, posted, () => redraws++);
        readCalls.Clear();

        // Enter selection for Right pane while Left is active
        await session.BeginDriveSelectionAsync(PaneSide.Right);
        Drain(posted);
        session.Active.Should().BeSameAs(session.Left);
        session.DriveBar.ActiveSide.Should().Be(PaneSide.Right);
        session.DriveBar.SelectedLetter.Should().Be('C');

        // Move right -> D -> E -> stops at E
        session.MoveDriveSelection(1);
        session.DriveBar.SelectedLetter.Should().Be('D');
        session.MoveDriveSelection(1);
        session.DriveBar.SelectedLetter.Should().Be('E');
        session.MoveDriveSelection(1);
        session.DriveBar.SelectedLetter.Should().Be('E');

        // Arrows never read directories
        readCalls.Should().BeEmpty();

        // Esc cancels without changing Active, directory, or reading disk
        var redrawsBeforeCancel = redraws;
        session.CancelDriveSelection();
        session.DriveBar.IsSelecting.Should().BeFalse();
        session.Active.Should().BeSameAs(session.Left);
        session.Right.Path.Should().Be(@"C:\Work");
        readCalls.Should().BeEmpty();
        redraws.Should().BeGreaterThan(redrawsBeforeCancel);

        // Restart for Right, move to E, confirm with Enter -> reads E:\ once and focuses Right
        await session.BeginDriveSelectionAsync(PaneSide.Right);
        Drain(posted);
        session.MoveDriveSelection(1);
        session.MoveDriveSelection(1);
        await session.ConfirmDriveSelectionAsync();
        Drain(posted);

        session.DriveBar.IsSelecting.Should().BeFalse();
        session.Active.Should().BeSameAs(session.Right);
        session.Right.Path.Should().Be(@"E:\");
        session.Left.Path.Should().Be(@"C:\Work");
        readCalls.Should().Equal(@"E:\");
    }

    [Fact]
    public async Task ConfirmDriveLetter_OpensImmediatelyIgnoresUnknownAndReselectsCurrentDriveRoot()
    {
        var readCalls = new List<string>();
        using var posted = new BlockingCollection<Action>();
        using var session = new NavigationSession(
            @"c:\Work",
            (path, _) =>
            {
                readCalls.Add(path);
                return new DirectoryListing([new("sub", true)]);
            },
            _ => new DriveListing([new('e', @"E:\"), new('c', @"C:\"), new('D', @"D:\")]));
        session.Resize(10);

        await StartAndWaitForDrivesAsync(session, posted, () => { });
        readCalls.Clear();

        // Drives are sorted A-Z and case-normalized
        session.DriveBar.Drives.Drives.Select(d => (d.Letter, d.RootPath))
            .Should().Equal(('C', @"C:\"), ('D', @"D:\"), ('E', @"E:\"));

        await session.BeginDriveSelectionAsync(PaneSide.Left);
        Drain(posted);
        session.DriveBar.SelectedLetter.Should().Be('C');

        // Unknown letter is ignored and selection stays active
        await session.ConfirmDriveLetterAsync('Z');
        session.DriveBar.IsSelecting.Should().BeTrue();
        readCalls.Should().BeEmpty();

        // Reselecting current drive C from c:\Work opens C:\
        await session.ConfirmDriveLetterAsync('c');
        Drain(posted);
        session.DriveBar.IsSelecting.Should().BeFalse();
        session.Left.Path.Should().Be(@"C:\");
        readCalls.Should().Equal(@"C:\");

        // Reselecting C while already at C:\ still re-reads C:\
        await session.BeginDriveSelectionAsync(PaneSide.Left);
        Drain(posted);
        await session.ConfirmDriveSelectionAsync();
        Drain(posted);
        session.Left.Path.Should().Be(@"C:\");
        readCalls.Should().Equal(@"C:\", @"C:\");
    }

    [Fact]
    public async Task UncPathAndMissingDrive_SelectFirstAvailableDrive()
    {
        using var posted = new BlockingCollection<Action>();
        using var session = new NavigationSession(
            @"\\server\share\dir",
            (_, _) => new DirectoryListing([new("a.txt", false)]),
            _ => new DriveListing([new('D', @"D:\"), new('F', @"F:\")]));
        session.Resize(10);

        await StartAndWaitForDrivesAsync(session, posted, () => { });

        DriveBarState.GetDriveLetter(session.Left.Path).Should().BeNull();

        await session.BeginDriveSelectionAsync(PaneSide.Left);
        Drain(posted);
        session.DriveBar.SelectedLetter.Should().Be('D');
    }

    [Fact]
    public async Task DriveRefresh_PreservesSelectionFallsBackWhenRemovedAndCoalescesConcurrentRequests()
    {
        var callCount = 0;
        var current = ThreeDrives;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var posted = new BlockingCollection<Action>();
        using var session = new NavigationSession(
            @"C:\Work",
            (_, _) => new DirectoryListing([new("file", false)]),
            _ =>
            {
                Interlocked.Increment(ref callCount);
                gate.Task.Wait(TimeSpan.FromSeconds(5));
                return current;
            });
        session.Resize(10);

        // StartAsync fires independent drive read while initial dir read completes immediately
        await session.StartAsync(posted.Add, () => { });
        Drain(posted);
        session.DriveBar.HasLoaded.Should().BeFalse();

        // Concurrent begin merges with in-flight drive load
        var begin1 = session.BeginDriveSelectionAsync(PaneSide.Left);
        var begin2 = session.BeginDriveSelectionAsync(PaneSide.Right);
        gate.SetResult();
        await Task.WhenAll(begin1, begin2);
        DrainUntil(posted, () => session.DriveBar.HasLoaded);
        callCount.Should().Be(1);
        session.DriveBar.HasLoaded.Should().BeTrue();
        session.DriveBar.ActiveSide.Should().Be(PaneSide.Right);
        session.DriveBar.SelectedLetter.Should().Be('C');

        // Start a refresh, move to E while it's in flight, finish with E still present -> keeps E
        var keepRefresh = session.BeginDriveSelectionAsync(PaneSide.Right);
        session.MoveDriveSelection(1);
        session.MoveDriveSelection(1);
        session.DriveBar.SelectedLetter.Should().Be('E');
        await keepRefresh;
        Drain(posted);
        session.DriveBar.SelectedLetter.Should().Be('E');

        // Start a refresh where E disappeared, move to E while in flight -> falls back to current pane drive C
        current = new DriveListing([new('C', @"C:\"), new('D', @"D:\")]);
        var removedRefresh = session.BeginDriveSelectionAsync(PaneSide.Right);
        session.MoveDriveSelection(1);
        session.MoveDriveSelection(1);
        await removedRefresh;
        Drain(posted);
        session.DriveBar.SelectedLetter.Should().Be('C');

        // Late refresh after Esc only updates the list without re-entering selection
        current = new DriveListing([new('Z', @"Z:\")]);
        var refreshTask = session.BeginDriveSelectionAsync(PaneSide.Right);
        session.CancelDriveSelection();
        await refreshTask;
        Drain(posted);
        session.DriveBar.IsSelecting.Should().BeFalse();
        session.DriveBar.Drives.Drives.Select(d => d.Letter).Should().Equal('Z');
    }

    [Fact]
    public async Task SelectDriveByPosition_AcceptanceScenario_UpdatesHighlightOnlyUntilConfirmed()
    {
        var drives = new DriveListing([new('C', @"C:\"), new('D', @"D:\"), new('F', @"F:\")]);
        var readCalls = new List<string>();
        var redraws = 0;
        using var posted = new BlockingCollection<Action>();
        using var session = new NavigationSession(
            @"C:\Work",
            (path, _) =>
            {
                readCalls.Add(path);
                return new DirectoryListing([new("entry.txt", false)]);
            },
            _ => drives);
        session.Resize(10);

        await StartAndWaitForDrivesAsync(session, posted, () => redraws++);

        // Open F:\ on Right pane, then return focus to Left (C:\Work)
        await session.BeginDriveSelectionAsync(PaneSide.Right);
        Drain(posted);
        await session.ConfirmDriveLetterAsync('F');
        Drain(posted);
        await session.ExecuteAsync(SwitchPane);
        session.Active.Should().BeSameAs(session.Left);
        session.Left.Path.Should().Be(@"C:\Work");
        session.Right.Path.Should().Be(@"F:\");
        readCalls.Clear();

        // Alt+2 opens selector on Right while Left remains active
        await session.BeginDriveSelectionAsync(PaneSide.Right);
        Drain(posted);
        session.DriveBar.ActiveSide.Should().Be(PaneSide.Right);
        session.Active.Should().BeSameAs(session.Left);
        session.DriveBar.SelectedLetter.Should().Be('F');
        var redrawsAfterOpen = redraws;

        // 1 -> C
        session.SelectDriveByPosition(1);
        session.DriveBar.SelectedLetter.Should().Be('C');
        session.DriveBar.ActiveSide.Should().Be(PaneSide.Right);
        session.Active.Should().BeSameAs(session.Left);
        session.Left.Path.Should().Be(@"C:\Work");
        session.Right.Path.Should().Be(@"F:\");
        redraws.Should().Be(redrawsAfterOpen + 1);

        // 2 -> D immediately (no accumulation as 12)
        session.SelectDriveByPosition(2);
        session.DriveBar.SelectedLetter.Should().Be('D');
        redraws.Should().Be(redrawsAfterOpen + 2);

        // Repeat 2 -> no change, no extra notification
        session.SelectDriveByPosition(2);
        session.DriveBar.SelectedLetter.Should().Be('D');
        redraws.Should().Be(redrawsAfterOpen + 2);

        // Out-of-range 9 and 0 -> no change, no extra notification
        session.SelectDriveByPosition(9);
        session.SelectDriveByPosition(0);
        session.SelectDriveByPosition(-1);
        session.DriveBar.SelectedLetter.Should().Be('D');
        redraws.Should().Be(redrawsAfterOpen + 2);

        // Right arrow -> F, then 2 -> D (shared selection state)
        session.MoveDriveSelection(1);
        session.DriveBar.SelectedLetter.Should().Be('F');
        session.SelectDriveByPosition(2);
        session.DriveBar.SelectedLetter.Should().Be('D');
        redraws.Should().Be(redrawsAfterOpen + 4);

        // No directory reads occurred while moving highlight
        readCalls.Should().BeEmpty();

        // Enter confirms D:\ on Right, leaving Left at C:\Work
        await session.ConfirmDriveSelectionAsync();
        Drain(posted);
        session.DriveBar.IsSelecting.Should().BeFalse();
        session.Active.Should().BeSameAs(session.Right);
        session.Right.Path.Should().Be(@"D:\");
        session.Left.Path.Should().Be(@"C:\Work");
        readCalls.Should().Equal(@"D:\");
    }

    [Fact]
    public async Task SelectDriveByPosition_AfterPositionSelection_DriveLetterOpensImmediately()
    {
        var drives = new DriveListing([new('C', @"C:\"), new('D', @"D:\"), new('F', @"F:\")]);
        var readCalls = new List<string>();
        using var posted = new BlockingCollection<Action>();
        using var session = new NavigationSession(
            @"C:\Work",
            (path, _) =>
            {
                readCalls.Add(path);
                return new DirectoryListing([new("entry.txt", false)]);
            },
            _ => drives);
        session.Resize(10);

        await StartAndWaitForDrivesAsync(session, posted, () => { });
        readCalls.Clear();

        await session.BeginDriveSelectionAsync(PaneSide.Right);
        Drain(posted);
        session.SelectDriveByPosition(2);
        session.DriveBar.SelectedLetter.Should().Be('D');
        readCalls.Should().BeEmpty();

        await session.ConfirmDriveLetterAsync('F');
        Drain(posted);
        session.DriveBar.IsSelecting.Should().BeFalse();
        session.Active.Should().BeSameAs(session.Right);
        session.Right.Path.Should().Be(@"F:\");
        session.Left.Path.Should().Be(@"C:\Work");
        readCalls.Should().Equal(@"F:\");
    }

    [Theory]
    [InlineData(PaneSide.Left)]
    [InlineData(PaneSide.Right)]
    public async Task SelectDriveByPosition_CancelWithEsc_RestoresFocusCursorScrollMarksAndFilterWithoutReads(PaneSide side)
    {
        var drives = new DriveListing([new('C', @"C:\"), new('D', @"D:\"), new('F', @"F:\")]);
        var entries = Enumerable.Range(0, 20).Select(i => new DirectoryEntry($"item-{i:00}.txt", false)).ToArray();
        var readCalls = new List<string>();
        using var posted = new BlockingCollection<Action>();
        using var session = new NavigationSession(
            @"C:\Work",
            (path, _) =>
            {
                readCalls.Add(path);
                return new DirectoryListing([.. entries]);
            },
            _ => drives);
        session.Resize(5);

        await StartAndWaitForDrivesAsync(session, posted, () => { });
        await session.ExecuteAsync(SwitchPane);
        session.Active.Should().BeSameAs(session.Right);
        session.AppendFilterText("item-");
        for (var i = 0; i < 8; i++)
            await session.ExecuteAsync(Down);
        await session.ExecuteAsync(ToggleMark);

        var expectedCursor = session.Right.Cursor;
        var expectedTop = session.Right.Top;
        var expectedMarks = session.Right.MarkCount;
        var expectedFilter = session.Right.FilterQuery;
        expectedTop.Should().BePositive();
        expectedMarks.Should().Be(1);
        readCalls.Clear();

        await session.BeginDriveSelectionAsync(side);
        Drain(posted);
        session.SelectDriveByPosition(2);
        session.DriveBar.SelectedLetter.Should().Be('D');
        session.SelectDriveByPosition(3);
        session.DriveBar.SelectedLetter.Should().Be('F');

        session.CancelDriveSelection();
        session.DriveBar.IsSelecting.Should().BeFalse();
        session.Active.Should().BeSameAs(session.Right);
        session.Left.Path.Should().Be(@"C:\Work");
        session.Right.Path.Should().Be(@"C:\Work");
        session.Right.Cursor.Should().Be(expectedCursor);
        session.Right.Top.Should().Be(expectedTop);
        session.Right.MarkCount.Should().Be(expectedMarks);
        session.Right.FilterQuery.Should().Be(expectedFilter);
        readCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task SelectDriveByPosition_MoreThanNineDrives_SelectsExactPositionsAndRejectsOutOfRange()
    {
        // Skip letters to ensure lookup uses list index rather than offset from 'A'
        char[] letters = ['C', 'E', 'F', 'G', 'H', 'J', 'K', 'L', 'M', 'P', 'Z'];
        var drives = new DriveListing([.. letters.Select(c => new DriveEntry(c, $@"{c}:\"))]);
        var redraws = 0;
        using var posted = new BlockingCollection<Action>();
        using var session = new NavigationSession(
            @"C:\Work",
            (_, _) => new DirectoryListing([]),
            _ => drives);
        session.Resize(10);

        await StartAndWaitForDrivesAsync(session, posted, () => redraws++);

        // Closed selector ignores position selection
        var redrawsBefore = redraws;
        session.SelectDriveByPosition(2);
        session.DriveBar.IsSelecting.Should().BeFalse();
        redraws.Should().Be(redrawsBefore);

        await session.BeginDriveSelectionAsync(PaneSide.Left);
        Drain(posted);
        session.DriveBar.SelectedLetter.Should().Be('C');

        // Verify all 9 positions in reverse/forward order
        for (var pos = 9; pos >= 1; pos--)
        {
            session.SelectDriveByPosition(pos);
            session.DriveBar.SelectedLetter.Should().Be(letters[pos - 1]);
        }

        // Position 10 (even though 11 drives exist) and 0 do not change selection
        var redrawsAtFirst = redraws;
        session.SelectDriveByPosition(10);
        session.SelectDriveByPosition(0);
        session.DriveBar.SelectedLetter.Should().Be('C');
        redraws.Should().Be(redrawsAtFirst);
    }

    [Fact]
    public async Task SelectDriveByPosition_EmptyFailedUnloadedAndDisposedStates_LeaveSelectionUnchanged()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var current = DriveListing.Empty;
        var redraws = 0;
        using var posted = new BlockingCollection<Action>();
        var session = new NavigationSession(
            @"C:\Work",
            (_, _) => new DirectoryListing([]),
            _ =>
            {
                if (!gate.Task.Wait(TimeSpan.FromSeconds(5)))
                    throw new TimeoutException("Timed out waiting for test drive read gate.");
                return current;
            });
        session.Resize(10);

        try
        {
            // Before StartAsync
            session.SelectDriveByPosition(1);
            redraws.Should().Be(0);

            await session.StartAsync(posted.Add, () => redraws++);
            Drain(posted);

            // While initial drive list is still unloaded
            var initialDriveRefresh = session.BeginDriveSelectionAsync(PaneSide.Left);
            session.DriveBar.HasLoaded.Should().BeFalse();
            var redrawsWhileUnloaded = redraws;
            session.SelectDriveByPosition(1);
            session.DriveBar.SelectedLetter.Should().BeNull();
            redraws.Should().Be(redrawsWhileUnloaded);

            // Empty list loaded
            gate.SetResult();
            await initialDriveRefresh;
            DrainUntil(posted, () => session.DriveBar.HasLoaded);
            var redrawsEmpty = redraws;
            session.SelectDriveByPosition(1);
            session.DriveBar.SelectedLetter.Should().BeNull();
            redraws.Should().Be(redrawsEmpty);

            // Failed list loaded
            current = DriveListing.Failure;
            await session.BeginDriveSelectionAsync(PaneSide.Left);
            Drain(posted);
            var redrawsFailed = redraws;
            session.SelectDriveByPosition(1);
            session.DriveBar.Drives.Failed.Should().BeTrue();
            session.DriveBar.SelectedLetter.Should().BeNull();
            redraws.Should().Be(redrawsFailed);

            // Disposed session ignores call without throwing or notifying
            session.Dispose();
            var redrawsDisposed = redraws;
            session.Invoking(s => s.SelectDriveByPosition(1)).Should().NotThrow();
            redraws.Should().Be(redrawsDisposed);
        }
        finally
        {
            gate.TrySetResult();
            session.Dispose();
        }
    }

    [Fact]
    public async Task SelectDriveByPosition_DuringBackgroundRefresh_UsesCurrentListThenNewOrderWithoutQueueing()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blockNext = false;
        var current = new DriveListing([new('C', @"C:\"), new('D', @"D:\"), new('F', @"F:\")]);
        using var posted = new BlockingCollection<Action>();
        using var session = new NavigationSession(
            @"C:\Work",
            (_, _) => new DirectoryListing([]),
            _ =>
            {
                if (blockNext && !Volatile.Read(ref gate).Task.Wait(TimeSpan.FromSeconds(5)))
                    throw new TimeoutException("Timed out waiting for test drive refresh gate.");
                return current;
            });
        session.Resize(10);

        await StartAndWaitForDrivesAsync(session, posted, () => { });

        try
        {
            // Start refresh that adds E and G (normalized order: C, D, E, F, G)
            blockNext = true;
            current = new DriveListing([new('C', @"C:\"), new('D', @"D:\"), new('E', @"E:\"), new('F', @"F:\"), new('G', @"G:\")]);
            var refresh1 = session.BeginDriveSelectionAsync(PaneSide.Left);

            // Position 3 selects F from the currently available list; 5 is unavailable and NOT queued (would pick G if queued)
            session.SelectDriveByPosition(3);
            session.DriveBar.SelectedLetter.Should().Be('F');
            session.SelectDriveByPosition(5);
            session.DriveBar.SelectedLetter.Should().Be('F');

            gate.SetResult();
            await refresh1;
            Drain(posted);

            // Selection stays on F (shifted to index 3), NOT jumped to G
            session.DriveBar.SelectedLetter.Should().Be('F');

            // Next press uses the refreshed order: 3 -> E, 5 -> G, 4 -> F
            session.SelectDriveByPosition(3);
            session.DriveBar.SelectedLetter.Should().Be('E');
            session.SelectDriveByPosition(5);
            session.DriveBar.SelectedLetter.Should().Be('G');
            session.SelectDriveByPosition(4);
            session.DriveBar.SelectedLetter.Should().Be('F');

            // Start refresh removing E, F, G; re-select F from the still-current old list while refresh is in flight
            var gate2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref gate, gate2);
            current = new DriveListing([new('C', @"C:\"), new('D', @"D:\")]);
            var refresh2 = session.BeginDriveSelectionAsync(PaneSide.Left);
            session.SelectDriveByPosition(4);
            session.DriveBar.SelectedLetter.Should().Be('F');

            gate2.SetResult();
            await refresh2;
            Drain(posted);
            // ApplyDriveListing falls back to current pane drive C once F disappears
            session.DriveBar.SelectedLetter.Should().Be('C');
        }
        finally
        {
            Volatile.Read(ref gate).TrySetResult();
        }
    }

    [Fact]
    public async Task EmptyAndFailedDriveReads_ExposeStateAndAllowEsc()
    {
        using var posted = new BlockingCollection<Action>();
        var listing = DriveListing.Empty;
        using var session = new NavigationSession(
            @"C:\Work",
            (_, _) => new DirectoryListing([]),
            _ => listing);
        session.Resize(10);

        await StartAndWaitForDrivesAsync(session, posted, () => { });

        session.DriveBar.HasLoaded.Should().BeTrue();
        session.DriveBar.Drives.Failed.Should().BeFalse();
        session.DriveBar.Drives.Drives.Should().BeEmpty();

        await session.BeginDriveSelectionAsync(PaneSide.Left);
        Drain(posted);
        session.DriveBar.SelectedLetter.Should().BeNull();
        await session.ConfirmDriveSelectionAsync();
        session.DriveBar.IsSelecting.Should().BeTrue();
        session.CancelDriveSelection();
        session.DriveBar.IsSelecting.Should().BeFalse();

        listing = DriveListing.Failure;
        await session.BeginDriveSelectionAsync(PaneSide.Left);
        Drain(posted);
        session.DriveBar.Drives.Failed.Should().BeTrue();
        session.DriveBar.SelectedLetter.Should().BeNull();
    }

    [Fact]
    public async Task DriveOpenFailure_RestoresPreviousTreeAndPositionWithOpenError()
    {
        using var posted = new BlockingCollection<Action>();
        using var session = new NavigationSession(
            @"C:\Work",
            (path, _) => path == @"E:\"
                ? DirectoryListing.Failure(DirectoryReadError.AccessDenied)
                : new DirectoryListing([new("sub", true), new("file.txt", false)]),
            _ => ThreeDrives);
        session.Resize(10);

        await StartAndWaitForDrivesAsync(session, posted, () => { });
        await session.ExecuteAsync(SortBySize);
        Drain(posted);
        await session.ExecuteAsync(Home); // select [..]
        session.Left.IsParentSelected.Should().BeTrue();
        var sort = session.Left.Sort;

        await session.BeginDriveSelectionAsync(PaneSide.Left);
        Drain(posted);
        await session.ConfirmDriveLetterAsync('E');
        Drain(posted);

        session.Left.Path.Should().Be(@"C:\Work");
        session.Left.OpenError.Should().Be(DirectoryReadError.AccessDenied);
        session.Left.Sort.Should().Be(sort);
        session.Left.IsParentSelected.Should().BeTrue();
    }

    [Fact]
    public async Task DriveOpenDuringInitialRead_DetachesOnlyTargetPaneAndKeepsOtherPaneResult()
    {
        var initialStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseInitial = new ManualResetEventSlim();
        using var posted = new BlockingCollection<Action>();
        using var session = new NavigationSession(
            @"C:\Work",
            (path, _) =>
            {
                if (path == @"C:\Work")
                {
                    initialStarted.TrySetResult();
                    releaseInitial.Wait(TimeSpan.FromSeconds(5));
                    return new DirectoryListing([new("work.txt", false)]);
                }

                return new DirectoryListing([new("drive-e.txt", false)]);
            },
            _ => ThreeDrives);
        session.Resize(10);

        var startTask = session.StartAsync(posted.Add, () => { });
        await initialStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Open E:\ on Left before C:\Work initial read completes (drive list loads independently)
        await session.BeginDriveSelectionAsync(PaneSide.Left);
        DrainUntil(posted, () => session.DriveBar.HasLoaded);
        await session.ConfirmDriveLetterAsync('E');
        releaseInitial.Set();
        await startTask;
        Drain(posted);

        session.Left.Path.Should().Be(@"E:\");
        session.Left.EntryAt(0).Entry.Name.Should().Be("drive-e.txt");
        session.Right.Path.Should().Be(@"C:\Work");
        session.Right.EntryAt(0).Entry.Name.Should().Be("work.txt");
    }

    [Fact]
    public async Task SlowDriveRead_AllowsTabWithoutStealingFocusOnCompletion()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        using var posted = new BlockingCollection<Action>();
        using var session = new NavigationSession(
            @"C:\Work",
            (path, _) =>
            {
                if (path == @"E:\")
                {
                    started.TrySetResult();
                    release.Wait(TimeSpan.FromSeconds(5));
                    return new DirectoryListing([new("slow.txt", false)]);
                }

                return new DirectoryListing([new("work.txt", false)]);
            },
            _ => ThreeDrives);
        session.Resize(10);

        await StartAndWaitForDrivesAsync(session, posted, () => { });

        await session.BeginDriveSelectionAsync(PaneSide.Left);
        Drain(posted);
        var openTask = session.ConfirmDriveLetterAsync('E');
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        session.Active.Should().BeSameAs(session.Left);
        await session.ExecuteAsync(SwitchPane);
        session.Active.Should().BeSameAs(session.Right);

        release.Set();
        await openTask;
        Drain(posted);

        session.Active.Should().BeSameAs(session.Right);
        session.Left.Path.Should().Be(@"E:\");
        session.Left.EntryAt(0).Entry.Name.Should().Be("slow.txt");
    }

    [Fact]
    public async Task DeferredRefreshDuringFailedAndSuccessfulDriveTransition_AppliesCorrectly()
    {
        var failE = true;
        var rootListing = new DirectoryListing([new("old.txt", false)]);
        using var posted = new BlockingCollection<Action>();
        using var session = new NavigationSession(
            @"C:\Work",
            (path, _) => path switch
            {
                @"E:\" when failE => DirectoryListing.Failure(DirectoryReadError.ReadFailed),
                @"E:\" => new DirectoryListing([new("e-item.txt", false)]),
                _ => rootListing
            },
            _ => ThreeDrives);
        session.Resize(10);

        await StartAndWaitForDrivesAsync(session, posted, () => { });

        // Failed transition restores tree and flushes deferred refresh (rename)
        await session.BeginDriveSelectionAsync(PaneSide.Left);
        Drain(posted);
        var failTask = session.ConfirmDriveLetterAsync('E');
        rootListing = new DirectoryListing([new("new.txt", false)]);
        await session.RefreshAfterOperationAsync(new OperationRefreshPlan(
            [@"C:\Work"],
            RenamedPath: new PathRename(@"C:\Work\old.txt", @"C:\Work\new.txt")));
        await failTask;
        // Applying the failed transition starts a second, asynchronous read of the restored tree.
        DrainUntil(posted, () => session.Left.VisibleListing == rootListing);
        session.Left.Path.Should().Be(@"C:\Work");
        session.Left.OpenError.Should().Be(DirectoryReadError.ReadFailed);
        session.Left.EntryAt(0).Entry.Name.Should().Be("new.txt");

        // Successful transition lands on E:\
        failE = false;
        await session.BeginDriveSelectionAsync(PaneSide.Left);
        Drain(posted);
        await session.ConfirmDriveLetterAsync('E');
        Drain(posted);
        session.Left.Path.Should().Be(@"E:\");
        session.Left.EntryAt(0).Entry.Name.Should().Be("e-item.txt");
    }

    [Fact]
    public async Task Dispose_CancelsDriveReadAndIgnoresLateCallback()
    {
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        using var posted = new BlockingCollection<Action>();
        var redraws = 0;
        var session = new NavigationSession(
            @"C:\Work",
            (_, _) => new DirectoryListing([]),
            token =>
            {
                started.TrySetResult(token);
                release.Wait(TimeSpan.FromSeconds(5));
                return ThreeDrives;
            });

        await session.StartAsync(posted.Add, () => redraws++);
        var token = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        session.Dispose();
        token.IsCancellationRequested.Should().BeTrue();
        release.Set();

        Drain(posted);
        session.DriveBar.HasLoaded.Should().BeFalse();
    }

    [Fact]
    public async Task BackgroundDriveRefresh_NotifiesOnlyWhenListingOrSelectionChanges()
    {
        var listing = ThreeDrives;
        using var posted = new BlockingCollection<Action>();
        var redraws = 0;
        using var session = new NavigationSession(
            @"C:\Work",
            (_, _) => new DirectoryListing([new("file.txt", false)]),
            _ => listing);
        session.Resize(10);

        await StartAndWaitForDrivesAsync(session, posted, () => redraws++);

        // Unchanged drive listing during selection refresh does not emit an extra redraw notification
        var refreshUnchanged = session.BeginDriveSelectionAsync(PaneSide.Left);
        var redrawsAfterBegin = redraws;
        await refreshUnchanged;
        Drain(posted);
        redraws.Should().Be(redrawsAfterBegin);

        // Changed drive listing emits a redraw notification
        listing = new DriveListing([new('C', @"C:\"), new('D', @"D:\"), new('E', @"E:\"), new('F', @"F:\")]);
        var refreshChanged = session.BeginDriveSelectionAsync(PaneSide.Left);
        var redrawsBeforeChange = redraws;
        await refreshChanged;
        Drain(posted);
        redraws.Should().Be(redrawsBeforeChange + 1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FallbackAncestorReadInFlight_AppliesAfterFailedDriveOpenRegardlessOfCompletionOrder(
        bool fallbackCompletesFirst)
    {
        var fallbackStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var driveStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fallbackCalls = 0;
        using var releaseFallback = new ManualResetEventSlim();
        using var releaseDrive = new ManualResetEventSlim();
        using var posted = new BlockingCollection<Action>();

        using var session = new NavigationSession(
            @"C:\Work\Gone",
            (path, token) => path switch
            {
                @"C:\Work\Gone" => new DirectoryListing([new("stale.txt", false)]),
                @"D:\" => new DirectoryListing([new("drive-d.txt", false)]),
                @"C:\Work" => WaitAndReturn(
                    () =>
                    {
                        Interlocked.Increment(ref fallbackCalls);
                        fallbackStarted.TrySetResult();
                    },
                    releaseFallback,
                    token,
                    new DirectoryListing([new("work.txt", false)])),
                @"E:\" => WaitAndReturn(() => driveStarted.TrySetResult(), releaseDrive, token, DirectoryListing.Failure(DirectoryReadError.AccessDenied)),
                _ => DirectoryListing.Failure(DirectoryReadError.ReadFailed)
            },
            _ => ThreeDrives);
        session.Resize(10);

        await StartAndWaitForDrivesAsync(session, posted, () => { });

        // Move Right pane onto D:\ so only Left requests fallback read for C:\Work
        await session.BeginDriveSelectionAsync(PaneSide.Right);
        Drain(posted);
        await session.ConfirmDriveLetterAsync('D');
        Drain(posted);
        session.Right.Path.Should().Be(@"D:\");

        try
        {
            // Start fallback read to surviving ancestor C:\Work while deleting C:\Work\Gone
            var fallbackTask = session.RefreshAfterOperationAsync(new OperationRefreshPlan(
                [@"C:\Work"],
                DeletedPath: @"C:\Work\Gone"));
            await fallbackStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // While fallback is in flight, try opening inaccessible drive E:\ on Left
            await session.BeginDriveSelectionAsync(PaneSide.Left);
            Drain(posted);
            var driveTask = session.ConfirmDriveLetterAsync('E');
            await driveStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            if (fallbackCompletesFirst)
            {
                releaseFallback.Set();
                await fallbackTask;
                Drain(posted);
                // Still loading E:\; fallback completion was deferred rather than cancelled
                session.Left.LoadingPath.Should().Be(@"E:\");

                releaseDrive.Set();
                await driveTask;
                Drain(posted);
            }
            else
            {
                releaseDrive.Set();
                await driveTask;
                Drain(posted);

                releaseFallback.Set();
                await fallbackTask;
                Drain(posted);
            }

            fallbackCalls.Should().Be(1);
            session.Left.Path.Should().Be(@"C:\Work");
            session.Left.OpenError.Should().BeNull();
            session.Left.EntryAt(0).Entry.Name.Should().Be("work.txt");
            session.Right.Path.Should().Be(@"D:\");
            session.Right.EntryAt(0).Entry.Name.Should().Be("drive-d.txt");
        }
        finally
        {
            releaseFallback.Set();
            releaseDrive.Set();
        }
    }

    [Fact]
    public async Task FallbackAncestorReadInFlight_CancelledWhenDriveOpenSucceeds()
    {
        var fallbackStarted = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var fallbackCalls = 0;
        using var releaseFallback = new ManualResetEventSlim();
        using var posted = new BlockingCollection<Action>();

        using var session = new NavigationSession(
            @"C:\Work\Gone",
            (path, token) => path switch
            {
                @"C:\Work\Gone" => new DirectoryListing([new("stale.txt", false)]),
                @"D:\" => new DirectoryListing([new("drive-d.txt", false)]),
                @"C:\Work" => WaitWithToken(
                    t =>
                    {
                        Interlocked.Increment(ref fallbackCalls);
                        fallbackStarted.TrySetResult(t);
                    },
                    releaseFallback,
                    token,
                    new DirectoryListing([new("work.txt", false)])),
                @"E:\" => new DirectoryListing([new("drive-e.txt", false)]),
                _ => DirectoryListing.Failure(DirectoryReadError.ReadFailed)
            },
            _ => ThreeDrives);
        session.Resize(10);

        await StartAndWaitForDrivesAsync(session, posted, () => { });

        // Move Right pane onto D:\ so only Left requests fallback read for C:\Work
        await session.BeginDriveSelectionAsync(PaneSide.Right);
        Drain(posted);
        await session.ConfirmDriveLetterAsync('D');
        Drain(posted);
        session.Right.Path.Should().Be(@"D:\");

        try
        {
            var fallbackTask = session.RefreshAfterOperationAsync(new OperationRefreshPlan(
                [@"C:\Work"],
                DeletedPath: @"C:\Work\Gone"));
            var fallbackToken = await fallbackStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            await session.BeginDriveSelectionAsync(PaneSide.Left);
            Drain(posted);
            await session.ConfirmDriveLetterAsync('E');
            Drain(posted);

            fallbackCalls.Should().Be(1);
            fallbackToken.IsCancellationRequested.Should().BeTrue();
            releaseFallback.Set();
            await fallbackTask;
            Drain(posted);

            session.Left.Path.Should().Be(@"E:\");
            session.Left.EntryAt(0).Entry.Name.Should().Be("drive-e.txt");
            session.Right.Path.Should().Be(@"D:\");
            session.Right.EntryAt(0).Entry.Name.Should().Be("drive-d.txt");
        }
        finally
        {
            releaseFallback.Set();
        }
    }

    private static DirectoryListing WaitAndReturn(
        Action onStarted,
        ManualResetEventSlim release,
        CancellationToken token,
        DirectoryListing result)
    {
        onStarted();
        release.Wait(TimeSpan.FromSeconds(5));
        token.ThrowIfCancellationRequested();
        return result;
    }

    private static DirectoryListing WaitWithToken(
        Action<CancellationToken> onStarted,
        ManualResetEventSlim release,
        CancellationToken token,
        DirectoryListing result)
    {
        onStarted(token);
        release.Wait(TimeSpan.FromSeconds(5));
        token.ThrowIfCancellationRequested();
        return result;
    }

    private static async Task StartAndWaitForDrivesAsync(
        NavigationSession session,
        BlockingCollection<Action> posted,
        Action onChanged)
    {
        await session.StartAsync(posted.Add, onChanged);
        DrainUntil(posted, () => session.DriveBar.HasLoaded && session.Left.LoadingPath is null);
    }

    private static void Drain(BlockingCollection<Action> posted)
    {
        while (posted.TryTake(out var action))
            action();
    }

    private static void DrainUntil(BlockingCollection<Action> posted, Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            var remaining = deadline - DateTime.UtcNow;
            remaining.Should().BeGreaterThan(TimeSpan.Zero, "expected background load callback to complete in time");
            if (posted.TryTake(out var action, remaining))
                action();
        }

        Drain(posted);
    }
}
