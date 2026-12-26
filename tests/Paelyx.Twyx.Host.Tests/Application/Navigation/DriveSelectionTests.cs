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
        var posted = new Queue<Action>();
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

        await session.StartAsync(posted.Enqueue, () => redraws++);
        Drain(posted);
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
        var posted = new Queue<Action>();
        using var session = new NavigationSession(
            @"c:\Work",
            (path, _) =>
            {
                readCalls.Add(path);
                return new DirectoryListing([new("sub", true)]);
            },
            _ => new DriveListing([new('e', @"E:\"), new('c', @"C:\"), new('D', @"D:\")]));
        session.Resize(10);

        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);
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
        var posted = new Queue<Action>();
        using var session = new NavigationSession(
            @"\\server\share\dir",
            (_, _) => new DirectoryListing([new("a.txt", false)]),
            _ => new DriveListing([new('D', @"D:\"), new('F', @"F:\")]));
        session.Resize(10);

        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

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
        var posted = new Queue<Action>();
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
        await session.StartAsync(posted.Enqueue, () => { });
        session.DriveBar.HasLoaded.Should().BeFalse();

        // Concurrent begin merges with in-flight drive load
        var begin1 = session.BeginDriveSelectionAsync(PaneSide.Left);
        var begin2 = session.BeginDriveSelectionAsync(PaneSide.Right);
        gate.SetResult();
        await Task.WhenAll(begin1, begin2);
        Drain(posted);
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
    public async Task EmptyAndFailedDriveReads_ExposeStateAndAllowEsc()
    {
        var posted = new Queue<Action>();
        var listing = DriveListing.Empty;
        using var session = new NavigationSession(
            @"C:\Work",
            (_, _) => new DirectoryListing([]),
            _ => listing);
        session.Resize(10);

        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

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
        var posted = new Queue<Action>();
        using var session = new NavigationSession(
            @"C:\Work",
            (path, _) => path == @"E:\"
                ? DirectoryListing.Failure(DirectoryReadError.AccessDenied)
                : new DirectoryListing([new("sub", true), new("file.txt", false)]),
            _ => ThreeDrives);
        session.Resize(10);

        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);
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
        var releaseInitial = new ManualResetEventSlim();
        var posted = new Queue<Action>();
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

        var startTask = session.StartAsync(posted.Enqueue, () => { });
        await initialStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Open E:\ on Left before C:\Work initial read completes (drive list loads independently)
        await session.BeginDriveSelectionAsync(PaneSide.Left);
        Drain(posted);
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
        var release = new ManualResetEventSlim();
        var posted = new Queue<Action>();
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

        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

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
        var posted = new Queue<Action>();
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

        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        // Failed transition restores tree and flushes deferred refresh (rename)
        await session.BeginDriveSelectionAsync(PaneSide.Left);
        Drain(posted);
        var failTask = session.ConfirmDriveLetterAsync('E');
        rootListing = new DirectoryListing([new("new.txt", false)]);
        await session.RefreshAfterOperationAsync(new OperationRefreshPlan(
            [@"C:\Work"],
            RenamedPath: new PathRename(@"C:\Work\old.txt", @"C:\Work\new.txt")));
        await failTask;
        Drain(posted);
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
        var posted = new Queue<Action>();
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

        await session.StartAsync(posted.Enqueue, () => redraws++);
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
        var posted = new Queue<Action>();
        var redraws = 0;
        using var session = new NavigationSession(
            @"C:\Work",
            (_, _) => new DirectoryListing([new("file.txt", false)]),
            _ => listing);
        session.Resize(10);

        await session.StartAsync(posted.Enqueue, () => redraws++);
        Drain(posted);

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

    private static void Drain(Queue<Action> posted)
    {
        while (posted.Count > 0)
            posted.Dequeue()();
    }
}
