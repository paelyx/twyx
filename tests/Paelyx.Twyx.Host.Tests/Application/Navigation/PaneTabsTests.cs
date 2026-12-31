using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Navigation.Loading;
using Paelyx.Twyx.Application.Navigation.Refresh;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Application.Operations.Batch;
using Paelyx.Twyx.Application.Paths;
using Paelyx.Twyx.Host.Tests.Infrastructure;
using Xunit;
using static Paelyx.Twyx.Application.Navigation.NavigationCommand;

namespace Paelyx.Twyx.Host.Tests.Application.Navigation;

public sealed class PaneTabsTests
{
    [Fact]
    public async Task Restore_LoadsVisibleHomesIndependentlyAndReusesEachVisitedPane()
    {
        var tabs = new TabSnapshot(
            [new(@"C:\slow", "First"), new(@"D:\work", "Work"), new(@"D:\work", "Work")],
            [new(@"C:\other", "Other")]);
        var reads = new ConcurrentQueue<string>();
        using var posted = new BlockingCollection<Action>();
        using var slow = new ManualResetEventSlim();
        using var session = new NavigationSession(@"C:\start", (path, token) =>
        {
            reads.Enqueue(path);
            if (path == @"C:\slow")
                slow.Wait(token);
            return new DirectoryListing([new("entry", false)]);
        }, tabs: tabs);
        session.Resize(8);
        var first = session.Left;
        var snapshot = session.CaptureTabs();
        snapshot.HasSameTabs(tabs).Should().BeTrue();
        session.LeftTabs.ActiveIndex.Should().Be(0);
        session.RightTabs.ActiveIndex.Should().Be(0);
        session.Active.Should().BeSameAs(first);
        reads.Should().BeEmpty();

        var start = session.StartAsync(posted.Add, () => { });
        DrainUntil(posted, () => session.Right.IsReadyForDirectoryOperation);
        start.IsCompleted.Should().BeFalse();
        await session.ExecuteAsync(SwitchPane);
        await session.ExecuteAsync(ToggleMark);
        session.Right.MarkCount.Should().Be(1);
        await session.ExecuteAsync(SwitchPane);
        await session.ExecuteAsync(NextTab);
        Drain(posted);
        var second = session.Left;
        second.IsReadyForDirectoryOperation.Should().BeTrue();
        await session.ExecuteAsync(ToggleMark);
        await session.ExecuteAsync(SortBySize);
        Drain(posted);
        await session.ExecuteAsync(NextTab);
        Drain(posted);
        session.Left.Should().NotBeSameAs(second);
        session.Left.MarkCount.Should().Be(0);
        session.Left.Sort.Should().Be(PaneSort.Default);
        session.EnumerateOpenPanes().Should().Equal(first, second, session.Left, session.Right);
        session.CaptureTabs().HasSameTabs(snapshot).Should().BeTrue();

        slow.Set();
        await start.WaitAsync(TimeSpan.FromSeconds(5));
        Drain(posted);
        first.IsReadyForDirectoryOperation.Should().BeTrue();
        session.Left.Path.Should().Be(@"D:\work");
        await session.ExecuteAsync(PreviousTab);
        session.Left.Should().BeSameAs(second);
        second.MarkCount.Should().Be(1);
        await session.ExecuteAsync(CloseTab);
        snapshot.Left.Should().Equal(tabs.Left);
        session.CaptureTabs().HasSameTabs(snapshot).Should().BeFalse();
        reads.Should().BeEquivalentTo([@"C:\slow", @"C:\other", @"D:\work", @"D:\work"]);
    }

    [Fact]
    public async Task Restore_CloseBeforeCompletionReadsNeighborOnceAndIgnoresQueuedResults()
    {
        var tabs = new TabSnapshot([new(@"C:\first", "First"), new(@"C:\next", "Next")], []);
        var reads = new ConcurrentQueue<string>();
        using var posted = new BlockingCollection<Action>();
        using var session = new NavigationSession(@"C:\start", (path, _) =>
        {
            reads.Enqueue(path);
            return new DirectoryListing([new(Path.GetFileName(path), false)]);
        }, tabs: tabs);
        var redraws = 0;
        await session.StartAsync(posted.Add, () => redraws++);
        var closed = session.Left;
        await session.ExecuteAsync(CloseTab);
        var neighbor = session.Left;
        await session.ExecuteAsync(CloseTab);
        var before = redraws;
        Drain(posted);

        redraws.Should().Be(before + 2);
        closed.VisibleListing.Should().BeNull();
        session.Left.Should().BeSameAs(neighbor);
        session.Left.EntryAt(0).Entry.Name.Should().Be("next");
        session.Right.Path.Should().Be(@"C:\start");
        session.CaptureTabs().HasSameTabs(TabSnapshot.Empty).Should().BeTrue();
        reads.Should().BeEquivalentTo([@"C:\first", @"C:\start", @"C:\next"]);
    }

    [Theory]
    [InlineData(@"C:\", @"C:\")]
    [InlineData(@"c:\", @"c:\")]
    [InlineData(@"C:", @"C:\")]
    [InlineData(@"\\server\share\", "share")]
    [InlineData(@"\\server\share", "share")]
    [InlineData(@"\\server\share\\", "share")]
    [InlineData(@"\\server\share\sub\dir\", "dir")]
    [InlineData(@"C:\temp", "temp")]
    [InlineData(@"C:\temp\", "temp")]
    [InlineData(@"C:\temp\\", "temp")]
    [InlineData(@"C:\dir.with.dots\", "dir.with.dots")]
    [InlineData(@"C:\  spaced  \", "  spaced  ")]
    [InlineData(@"C:\MixedCase", "MixedCase")]
    [InlineData(@"C:\Проект 🚀\", "Проект 🚀")]
    public void FolderDisplayName_ExtractsExpectedLabel(string path, string expected)
    {
        FolderDisplayName.FromPath(path).Should().Be(expected);
    }

    [Fact]
    public async Task Lifecycle_ZeroToThreeToZero_PreservesStateWrapsAndAvoidsExtraReads()
    {
        var readCalls = new List<string>();
        var pending = new Queue<Action>();
        var redraws = 0;
        using var session = new NavigationSession(@"C:\alpha", (path, _) =>
        {
            readCalls.Add(path);
            return path switch
            {
                @"C:\alpha" => new DirectoryListing([new("beta", true), new("nested", true), new("a.txt", false)]),
                @"C:\alpha\beta" => new DirectoryListing([new("gamma", true), new("b1.txt", false), new("b2.txt", false)]),
                @"C:\alpha\beta\gamma" => new DirectoryListing([new("g.txt", false)]),
                @"C:\alpha\nested" => new DirectoryListing([new("n.txt", false)]),
                _ => new DirectoryListing([])
            };
        });
        session.Resize(10);
        await session.StartAsync(pending.Enqueue, () => redraws++);
        Drain(pending);
        readCalls.Should().Equal(@"C:\alpha");
        readCalls.Clear();

        // Commands other than PinTab are no-ops with 0 tabs (no reads, no notifications).
        var redrawsWithNoTabs = redraws;
        await session.ExecuteAsync(PreviousTab);
        await session.ExecuteAsync(NextTab);
        await session.ExecuteAsync(GoToTabHome);
        await session.ExecuteAsync(CloseTab);
        redraws.Should().Be(redrawsWithNoTabs);
        readCalls.Should().BeEmpty();
        session.LeftTabs.HasTabs.Should().BeFalse();

        // Expand nested branch, put cursor inside it, mark item, then first pin -> pins root C:\alpha ("alpha")!
        await session.ExecuteAsync(Down); // nested
        await session.ExecuteAsync(Expand);
        Drain(pending);
        await session.ExecuteAsync(Down); // n.txt inside nested
        await session.ExecuteAsync(ToggleMark);
        session.Left.SelectedEntry!.Value.FullPath.Should().Be(@"C:\alpha\nested\n.txt");
        readCalls.Clear();

        var firstPane = session.Left;
        var redrawsBeforeFirstPin = redraws;
        await session.ExecuteAsync(PinTab);
        redraws.Should().Be(redrawsBeforeFirstPin + 1);
        readCalls.Should().BeEmpty();
        session.Left.Should().BeSameAs(firstPane);
        session.LeftTabs.Tabs.Should().Equal(new PaneTab(@"C:\alpha", "alpha"));
        session.LeftTabs.ActiveIndex.Should().Be(0);
        session.RightTabs.HasTabs.Should().BeFalse();
        firstPane.MarkCount.Should().Be(1);
        firstPane.SelectedEntry!.Value.FullPath.Should().Be(@"C:\alpha\nested\n.txt");

        // Switching with 1 tab is a no-op (no notification, no reads).
        var redrawsWithOneTab = redraws;
        await session.ExecuteAsync(PreviousTab);
        await session.ExecuteAsync(NextTab);
        redraws.Should().Be(redrawsWithOneTab);
        readCalls.Should().BeEmpty();

        // Navigate tab 1 to C:\alpha\beta and change sort; tab 1's label and HomePath stay "alpha" / C:\alpha.
        await session.ExecuteAsync(Home); // [..]
        await session.ExecuteAsync(Down); // beta
        await session.ExecuteAsync(Open);
        Drain(pending);
        await session.ExecuteAsync(SortBySize);
        Drain(pending);
        await session.ExecuteAsync(Down); // b1.txt
        await session.ExecuteAsync(ToggleMark);
        session.Left.Path.Should().Be(@"C:\alpha\beta");
        var tab1Sort = session.Left.Sort;
        var tab1Cursor = session.Left.Cursor;
        session.LeftTabs.Tabs.Should().Equal(new PaneTab(@"C:\alpha", "alpha"));
        readCalls.Clear();

        // Second pin appends a new tab for C:\alpha\beta with tab 1's sort, no marks/filter/expansions.
        await session.ExecuteAsync(PinTab);
        Drain(pending);
        readCalls.Should().Equal(@"C:\alpha\beta");
        readCalls.Clear();

        var secondPane = session.Left;
        secondPane.Should().NotBeSameAs(firstPane);
        secondPane.Path.Should().Be(@"C:\alpha\beta");
        secondPane.Sort.Should().Be(tab1Sort);
        secondPane.MarkCount.Should().Be(0);
        firstPane.MarkCount.Should().Be(1);
        firstPane.Cursor.Should().Be(tab1Cursor);
        session.LeftTabs.Tabs.Should().Equal(
            new PaneTab(@"C:\alpha", "alpha"),
            new PaneTab(@"C:\alpha\beta", "beta"));
        session.LeftTabs.ActiveIndex.Should().Be(1);

        // Pinning the same path again appends a third tab with duplicate label.
        await session.ExecuteAsync(PinTab);
        Drain(pending);
        readCalls.Should().Equal(@"C:\alpha\beta");
        readCalls.Clear();

        var thirdPane = session.Left;
        thirdPane.Should().NotBeSameAs(secondPane);
        session.LeftTabs.Tabs.Should().Equal(
            new PaneTab(@"C:\alpha", "alpha"),
            new PaneTab(@"C:\alpha\beta", "beta"),
            new PaneTab(@"C:\alpha\beta", "beta"));
        session.LeftTabs.ActiveIndex.Should().Be(2);

        // Navigate third tab into gamma (folders sort at end under SortBySize).
        await session.ExecuteAsync(End);
        thirdPane.SelectedEntry!.Value.Entry.Name.Should().Be("gamma");
        await session.ExecuteAsync(Open); // gamma
        Drain(pending);
        thirdPane.Path.Should().Be(@"C:\alpha\beta\gamma");
        readCalls.Clear();

        // NextTab wraps 2 -> 0, PreviousTab wraps 0 -> 2 -> 1 -> 0 without disk reads.
        await session.ExecuteAsync(NextTab);
        session.LeftTabs.ActiveIndex.Should().Be(0);
        session.Left.Should().BeSameAs(firstPane);
        session.Left.Path.Should().Be(@"C:\alpha\beta");
        session.Left.Cursor.Should().Be(tab1Cursor);
        session.Left.MarkCount.Should().Be(1);

        await session.ExecuteAsync(PreviousTab);
        session.LeftTabs.ActiveIndex.Should().Be(2);
        session.Left.Should().BeSameAs(thirdPane);
        session.Left.Path.Should().Be(@"C:\alpha\beta\gamma");

        await session.ExecuteAsync(PreviousTab);
        session.LeftTabs.ActiveIndex.Should().Be(1);
        session.Left.Should().BeSameAs(secondPane);
        readCalls.Should().BeEmpty();

        // Close middle tab (index 1) -> selects right neighbor (thirdPane, now index 1).
        await session.ExecuteAsync(CloseTab);
        session.LeftTabs.ActiveIndex.Should().Be(1);
        session.Left.Should().BeSameAs(thirdPane);
        session.LeftTabs.Tabs.Should().Equal(
            new PaneTab(@"C:\alpha", "alpha"),
            new PaneTab(@"C:\alpha\beta", "beta"));

        // Close last tab (index 1) -> selects left neighbor (firstPane, index 0).
        await session.ExecuteAsync(CloseTab);
        session.LeftTabs.ActiveIndex.Should().Be(0);
        session.Left.Should().BeSameAs(firstPane);
        session.LeftTabs.Tabs.Should().Equal(new PaneTab(@"C:\alpha", "alpha"));

        // Close only remaining tab -> hides tab strip, keeps firstPane and its working directory without reading disk.
        readCalls.Clear();
        var redrawsBeforeUnpin = redraws;
        await session.ExecuteAsync(CloseTab);
        redraws.Should().Be(redrawsBeforeUnpin + 1);
        readCalls.Should().BeEmpty();
        session.LeftTabs.HasTabs.Should().BeFalse();
        session.LeftTabs.ActiveIndex.Should().Be(-1);
        session.Left.Should().BeSameAs(firstPane);
        session.Left.Path.Should().Be(@"C:\alpha\beta");
        session.Left.MarkCount.Should().Be(1);
    }

    [Fact]
    public void CloseFirstTab_SelectsNeighborToTheRight()
    {
        var nav = new DirectoryNavigation(@"C:\one");
        nav.InitialRead.Complete(new DirectoryListing([new("sub", true)]));
        nav.Execute(PinTab, 10);
        var tab2Read = nav.Execute(PinTab, 10).ReadRequest!;
        tab2Read.Complete(new DirectoryListing([new("two.txt", false)]));
        var tab2 = nav.Left;

        nav.Execute(PreviousTab, 10);
        nav.LeftTabs.ActiveIndex.Should().Be(0);

        nav.Execute(CloseTab, 10);
        nav.LeftTabs.ActiveIndex.Should().Be(0);
        nav.Left.Should().BeSameAs(tab2);
    }

    [Fact]
    public async Task PinTab_BlocksWhileLoadingOrRootError_AllowsEmptyParentZeroFilterMatchesAndBranchLoading()
    {
        var slowStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var failRoot = true;
        using var posted = new BlockingCollection<Action>();
        var redraws = 0;
        using var session = new NavigationSession(@"C:\root", (path, _) =>
        {
            if (path == @"C:\root\slow")
            {
                slowStarted.TrySetResult();
                gate.Task.Wait(TimeSpan.FromSeconds(5));
                return new DirectoryListing([new("inside.txt", false)]);
            }

            if (path == @"C:\root\empty")
                return new DirectoryListing([]);

            if (path == @"C:\root" && failRoot)
                return DirectoryListing.Failure(DirectoryReadError.AccessDenied);

            return new DirectoryListing([new("slow", true), new("empty", true)]);
        });
        session.Resize(10);

        // Pending initial read: PinTab is ignored and not queued.
        var start = session.StartAsync(posted.Add, () => redraws++);
        await session.ExecuteAsync(PinTab);
        session.LeftTabs.HasTabs.Should().BeFalse();
        redraws.Should().Be(0);

        await start;
        Drain(posted);
        session.Left.ReadError.Should().Be(DirectoryReadError.AccessDenied);

        // Root ReadError: PinTab is ignored.
        var redrawsAfterError = redraws;
        await session.ExecuteAsync(PinTab);
        session.LeftTabs.HasTabs.Should().BeFalse();
        redraws.Should().Be(redrawsAfterError);

        // Recover root via Refresh, then test with [..], zero filter matches, and branch loading.
        failRoot = false;
        await session.ExecuteAsync(Refresh);
        Drain(posted);
        session.Left.ReadError.Should().BeNull();

        // Explicitly select "slow" (row 0 = [..], row 1 = empty, row 2 = slow) so branch loading truly blocks in the read callback.
        await session.ExecuteAsync(Down); // empty
        await session.ExecuteAsync(Down); // slow
        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be("slow");
        var expandTask = session.ExecuteAsync(Expand);
        await slowStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        session.AppendFilterText("zzz"); // 0 matches
        session.Left.FilterMatchCount.Should().Be(0);
        session.Left.IsReadyForDirectoryOperation.Should().BeTrue();

        await session.ExecuteAsync(PinTab);
        session.LeftTabs.HasTabs.Should().BeTrue();
        session.LeftTabs.Tabs.Should().Equal(new PaneTab(@"C:\root", "root"));

        gate.SetResult();
        await expandTask;
        Drain(posted);

        // Open the empty folder itself and pin it while positioned on [..].
        session.ClearFilter();
        await session.ExecuteAsync(Home); // [..]
        await session.ExecuteAsync(Down); // empty
        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be("empty");
        await session.ExecuteAsync(Open);
        Drain(posted);
        session.Left.Path.Should().Be(@"C:\root\empty");
        session.Left.EntryCount.Should().Be(0);
        session.Left.IsParentSelected.Should().BeTrue();
        await session.ExecuteAsync(PinTab);
        Drain(posted);
        session.LeftTabs.Tabs.Should().Equal(
            new PaneTab(@"C:\root", "root"),
            new PaneTab(@"C:\root\empty", "empty"));
    }

    [Fact]
    public async Task GoToTabHome_NoOpWhenHealthyAtHome_OpensFromOtherPath_RetriesErrorsAndCancelsTransition()
    {
        var failHome = false;
        var blockSlow = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var readCalls = new List<string>();
        using var posted = new BlockingCollection<Action>();
        var redraws = 0;

        using var session = new NavigationSession(@"C:\home", (path, token) =>
        {
            readCalls.Add(path);
            if (path == @"C:\home\slow")
            {
                slowStarted.TrySetResult();
                try
                {
                    blockSlow.Task.Wait(token);
                }
                catch (OperationCanceledException)
                {
                    slowCancelled.TrySetResult();
                    throw;
                }
            }

            if (path == @"C:\home" && failHome)
                return DirectoryListing.Failure(DirectoryReadError.ReadFailed);

            return path switch
            {
                @"C:\home" => new DirectoryListing([new("other", true), new("slow", true), new("h.txt", false)]),
                @"C:\home\other" => new DirectoryListing([new("o.txt", false)]),
                _ => new DirectoryListing([])
            };
        });
        session.Resize(10);
        await session.StartAsync(posted.Add, () => redraws++);
        Drain(posted);

        await session.ExecuteAsync(PinTab);
        session.AppendFilterText("h");
        await session.ExecuteAsync(ToggleMark);
        readCalls.Clear();
        var redrawsBeforeHome = redraws;

        // Already healthy at home -> no-op, preserves filter and marks.
        await session.ExecuteAsync(GoToTabHome);
        redraws.Should().Be(redrawsBeforeHome);
        readCalls.Should().BeEmpty();
        session.Left.IsFilterActive.Should().BeTrue();
        session.Left.MarkCount.Should().Be(1);

        // Navigate away to C:\home\other, filter and mark there.
        session.ClearFilter();
        await session.ExecuteAsync(Home);
        await session.ExecuteAsync(Down); // other
        await session.ExecuteAsync(Open);
        Drain(posted);
        session.AppendFilterText("o");
        await session.ExecuteAsync(ToggleMark);
        session.Left.Path.Should().Be(@"C:\home\other");
        readCalls.Clear();

        // Fail GoToTabHome -> preserves tree, filter, marks, sets OpenError.
        failHome = true;
        await session.ExecuteAsync(GoToTabHome);
        Drain(posted);
        session.Left.Path.Should().Be(@"C:\home\other");
        session.Left.OpenError.Should().Be(DirectoryReadError.ReadFailed);
        session.Left.IsFilterActive.Should().BeTrue();
        session.Left.MarkCount.Should().Be(1);

        // Retry GoToTabHome after home becomes available -> opens home, clears filter and marks.
        failHome = false;
        await session.ExecuteAsync(GoToTabHome);
        Drain(posted);
        session.Left.Path.Should().Be(@"C:\home");
        session.Left.OpenError.Should().BeNull();
        session.Left.IsFilterActive.Should().BeFalse();
        session.Left.MarkCount.Should().Be(0);

        // In-flight transition to slow subfolder is cancelled by GoToTabHome.
        await session.ExecuteAsync(Down); // slow
        var openSlow = session.ExecuteAsync(Open);
        await slowStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        session.Left.LoadingPath.Should().Be(@"C:\home\slow");

        await session.ExecuteAsync(GoToTabHome);
        await slowCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await openSlow;
        Drain(posted);
        session.Left.Path.Should().Be(@"C:\home");
        session.Left.LoadingPath.Should().BeNull();

        // Trigger refresh error at home -> GoToTabHome allows retry even though Path == HomePath.
        failHome = true;
        await session.ExecuteAsync(Refresh);
        Drain(posted);
        session.Left.RefreshError.Should().Be(DirectoryReadError.ReadFailed);

        failHome = false;
        readCalls.Clear();
        await session.ExecuteAsync(GoToTabHome);
        Drain(posted);
        readCalls.Should().Equal(@"C:\home");
        session.Left.RefreshError.Should().BeNull();
        blockSlow.TrySetResult();
    }

    [Fact]
    public async Task BackgroundReadAndClose_KeepOtherTabsAndSharedInitialReadIsolated()
    {
        var tab2Started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tab2Cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseTab2 = new ManualResetEventSlim();
        using var posted = new BlockingCollection<Action>();
        var readIndex = 0;

        using var session = new NavigationSession(@"C:\work", (path, token) =>
        {
            var call = Interlocked.Increment(ref readIndex);
            if (call >= 2)
            {
                tab2Started.TrySetResult();
                try
                {
                    releaseTab2.Wait(token);
                }
                catch (OperationCanceledException)
                {
                    tab2Cancelled.TrySetResult();
                    throw;
                }
            }

            return new DirectoryListing([new($"file-{call}.txt", false)]);
        });
        session.Resize(10);
        await session.StartAsync(posted.Add, () => { });
        Drain(posted);

        await session.ExecuteAsync(PinTab);
        var tab1 = session.Left;

        // Pin second tab -> starts individual read.
        var pin2Task = session.ExecuteAsync(PinTab);
        await tab2Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var tab2 = session.Left;
        tab2.LoadingPath.Should().Be(@"C:\work");

        // Switch back to tab 1 while tab 2 is still loading.
        await session.ExecuteAsync(PreviousTab);
        session.Left.Should().BeSameAs(tab1);

        // Switch to tab 2 and close it while loading -> cancels tab 2's read without cancelling loader.
        await session.ExecuteAsync(NextTab);
        await session.ExecuteAsync(CloseTab);
        await tab2Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await pin2Task;
        Drain(posted);

        session.Left.Should().BeSameAs(tab1);
        session.LeftTabs.Tabs.Should().HaveCount(1);

        // Loader is still alive for subsequent operations.
        releaseTab2.Set();
        await session.ExecuteAsync(Refresh);
        Drain(posted);
        tab1.EntryAt(0).Entry.Name.Should().Be("file-3.txt");
    }

    [Fact]
    public async Task SwitchDuringSlowRead_ResultAppliesOnlyToOriginalTab()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        using var posted = new BlockingCollection<Action>();

        using var session = new NavigationSession(@"C:\work", (path, token) =>
        {
            if (path == @"C:\work\slow")
            {
                started.TrySetResult();
                release.Wait(token);
                return new DirectoryListing([new("arrived.txt", false)]);
            }

            return new DirectoryListing([new("slow", true)]);
        });
        session.Resize(10);
        await session.StartAsync(posted.Add, () => { });
        Drain(posted);

        await session.ExecuteAsync(PinTab);
        var tab1 = session.Left;
        await session.ExecuteAsync(PinTab);
        Drain(posted);
        var tab2 = session.Left;

        // Open slow subfolder in tab 2, then switch to tab 1 before completion.
        var openTask = session.ExecuteAsync(Open);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await session.ExecuteAsync(PreviousTab);
        session.Left.Should().BeSameAs(tab1);

        release.Set();
        await openTask;
        Drain(posted);

        // Active stays tab 1; tab 2 received the result.
        session.Left.Should().BeSameAs(tab1);
        tab1.Path.Should().Be(@"C:\work");
        tab2.Path.Should().Be(@"C:\work\slow");
        tab2.EntryAt(0).Entry.Name.Should().Be("arrived.txt");
    }

    [Fact]
    public async Task SidesAndDriveSelection_OperateIndependentlyPerSide()
    {
        using var posted = new BlockingCollection<Action>();
        var drives = new DriveListing([new('C', @"C:\"), new('D', @"D:\")]);
        using var session = new NavigationSession(
            @"C:\work",
            (path, _) => new DirectoryListing([new($"entry-{FolderDisplayName.FromPath(path)}", false)]),
            _ => drives);
        session.Resize(10);
        await session.StartAsync(posted.Add, () => { });
        DrainUntil(posted, () => session.Left.IsReadyForDirectoryOperation && session.DriveBar.HasLoaded);

        await session.ExecuteAsync(PinTab);
        await session.ExecuteAsync(PinTab);
        Drain(posted);
        var leftTab1 = session.Left;
        await session.ExecuteAsync(PreviousTab);
        var leftTab0 = session.Left;

        await session.ExecuteAsync(SwitchPane);
        await session.ExecuteAsync(PinTab);
        session.ActiveSide.Should().Be(PaneSide.Right);
        session.Inactive.Should().BeSameAs(leftTab0);

        // Drive selection on Left opens D:\ in Left's active tab (leftTab0) and leaves leftTab1 untouched.
        await session.BeginDriveSelectionAsync(PaneSide.Left);
        Drain(posted);
        await session.ConfirmDriveLetterAsync('D');
        Drain(posted);

        session.ActiveSide.Should().Be(PaneSide.Left);
        session.Left.Should().BeSameAs(leftTab0);
        leftTab0.Path.Should().Be(@"D:\");
        leftTab1.Path.Should().Be(@"C:\work");
        session.RightTabs.Tabs.Should().HaveCount(1);
    }

    [Fact]
    public async Task GoToPath_RejectsSubmitIfActiveTabSwitchedOrClosed()
    {
        var pending = new Queue<Action>();
        using var session = new NavigationSession(
            @"C:\work",
            (_, _) => new DirectoryListing([new("a.txt", false)]),
            probe: (path, _) => new PathProbeResult(PathTarget.Directory, path));
        session.Resize(10);
        await session.StartAsync(pending.Enqueue, () => { });
        Drain(pending);

        await session.ExecuteAsync(PinTab);
        await session.ExecuteAsync(PinTab);
        Drain(pending);

        using var nav = session.TryBeginGoToPath()!;
        PathNavigationError? error = null;
        var submit = nav.SubmitAsync(@"C:\other", e => error = e);
        await session.ExecuteAsync(PreviousTab);
        await submit;
        Drain(pending);

        error.Should().Be(PathNavigationError.PaneChanged);
        session.Left.Path.Should().Be(@"C:\work");
    }

    [Fact]
    public async Task Resize_PerSideHeightsAndSwitchBackClampsViewport()
    {
        var entries = Enumerable.Range(0, 30).Select(i => new DirectoryEntry($"f{i:00}.txt", false)).ToArray();
        var pending = new Queue<Action>();
        using var session = new NavigationSession(@"C:\work", (_, _) => new DirectoryListing([.. entries]));
        session.Resize(10, 12);
        await session.StartAsync(pending.Enqueue, () => { });
        Drain(pending);

        await session.ExecuteAsync(PinTab);
        await session.ExecuteAsync(End); // cursor = 29
        var tab1 = session.Left;
        tab1.Top.Should().Be(21); // 10 content rows -> 9 entry rows ([..] takes 1) -> 30 - 9 = 21

        await session.ExecuteAsync(PinTab);
        Drain(pending);
        session.Resize(4, 12); // shrink left side while tab 1 is hidden

        await session.ExecuteAsync(PreviousTab);
        session.Left.Should().BeSameAs(tab1);
        tab1.Cursor.Should().Be(29);
        tab1.Top.Should().Be(27); // 4 content rows -> 3 entry rows -> 30 - 3 = 27
    }

    [Fact]
    public async Task BatchOperationsAndSilentRefresh_ReconcileHiddenTabsRespectingMarkLimitsAndClosedSource()
    {
        var listing = new DirectoryListing([new("a.txt", false), new("b.txt", false)]);
        var readCalls = new ConcurrentBag<string>();
        using var pending = new BlockingCollection<Action>();
        using var session = new NavigationSession(@"C:\dir", (path, _) =>
        {
            readCalls.Add(path);
            return listing;
        });
        session.Resize(10);
        await session.StartAsync(pending.Add, () => { });
        Drain(pending);

        // Left: tab1 (C:\dir, marks a.txt with ID 1), tab2 (C:\dir, marks a.txt with ID 1 — same local ID!)
        await session.ExecuteAsync(PinTab);
        await session.ExecuteAsync(ToggleMark); // tab1 mark ID 1 on a.txt
        var tab1 = session.Left;

        await session.ExecuteAsync(PinTab);
        Drain(pending);
        await session.ExecuteAsync(ToggleMark); // tab2 mark ID 1 on a.txt
        var tab2 = session.Left;

        // Right: also marks a.txt (ID 1) and b.txt (ID 2)
        await session.ExecuteAsync(SwitchPane);
        await session.ExecuteAsync(ToggleMark);
        await session.ExecuteAsync(Down);
        await session.ExecuteAsync(ToggleMark);
        var right = session.Right;
        await session.ExecuteAsync(SwitchPane);

        // Plan deletion from tab2 (captures anchor limits for tab1, tab2, right).
        var (_, batchSelection) = FileOperationWorkflow.PlanDeletion(session, FileOperationKind.DeletePermanently, recycleAvailable: true);
        batchSelection.Should().NotBeNull();
        var snapshot = batchSelection!.Prepare();

        // Pin tab3 AFTER operation started and mark a.txt in tab3 (its anchor limit must be 0 -> preserved!).
        await session.ExecuteAsync(PinTab);
        Drain(pending);
        await session.ExecuteAsync(ToggleMark);
        var tab3 = session.Left;

        // Also add a new mark on b.txt in tab1 AFTER anchor (ID 2 > limit 1 -> preserved!).
        await session.ExecuteAsync(NextTab); // back to tab1
        session.Left.Should().BeSameAs(tab1);
        await session.ExecuteAsync(Down);
        await session.ExecuteAsync(ToggleMark);
        tab1.MarkCount.Should().Be(2);

        // Close source tab2 BEFORE reconciliation & refresh!
        await session.ExecuteAsync(NextTab); // tab2
        session.Left.Should().BeSameAs(tab2);
        await session.ExecuteAsync(CloseTab);

        // Reconcile preview invalidation of a.txt -> tab1's old mark on a.txt (ID 1 <= 1) and right's mark on a.txt cleared;
        // tab3's new mark on a.txt (limit 0) and tab1's new mark on b.txt preserved!
        var invalidatedId = snapshot.EffectiveTargets[0].CoveredMarks[0].Mark.Id;
        session.ReconcileInvalidatedMarks(snapshot, new HashSet<long> { invalidatedId });

        tab1.GetMarksSnapshot().Select(m => m.NormalizedPath).Should().Equal(@"C:\dir\b.txt");
        right.GetMarksSnapshot().Select(m => m.NormalizedPath).Should().Equal(@"C:\dir\b.txt");
        tab3.GetMarksSnapshot().Select(m => m.NormalizedPath).Should().Equal(@"C:\dir\a.txt");

        // Silent refresh updates all remaining living panes (tab1, tab3, right) once each!
        readCalls.Clear();
        listing = new DirectoryListing([new("b.txt", false)]);
        await session.RefreshAfterOperationAsync(new OperationRefreshPlan(
            [@"C:\dir"],
            OriginAnchor: snapshot.Anchor,
            DeletedPaths: [@"C:\dir\a.txt"]));
        Drain(pending);

        readCalls.Should().HaveCount(3);
        tab1.EntryCount.Should().Be(1);
        tab3.EntryCount.Should().Be(1);
        right.EntryCount.Should().Be(1);
    }

    [Fact]
    public async Task HiddenTabMarks_DoNotAffectActiveTabOperationTargeting()
    {
        var pending = new Queue<Action>();
        using var session = new NavigationSession(@"C:\dir", (_, _) =>
            new DirectoryListing([new("a.txt", false), new("b.txt", false)]));
        session.Resize(10);
        await session.StartAsync(pending.Enqueue, () => { });
        Drain(pending);

        await session.ExecuteAsync(PinTab);
        await session.ExecuteAsync(ToggleMark); // mark a.txt in tab1
        await session.ExecuteAsync(PinTab);
        Drain(pending);
        await session.ExecuteAsync(Down); // cursor on b.txt in tab2, no marks in tab2

        var (single, batch) = FileOperationWorkflow.PlanDeletion(session, FileOperationKind.DeletePermanently, recycleAvailable: true);
        batch.Should().BeNull();
        single.Should().NotBeNull();
        single!.SourcePath.Should().Be(@"C:\dir\b.txt");
    }

    [Fact]
    public async Task CloseTab_CancelsBranchReadAndRefreshAndIgnoresLateCompletions()
    {
        var branchStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var branchCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var gate = new ManualResetEventSlim();
        using var posted = new BlockingCollection<Action>();

        using var session = new NavigationSession(@"C:\work", (path, token) =>
        {
            if (path == @"C:\work\sub")
            {
                branchStarted.TrySetResult();
                try
                {
                    gate.Wait(token);
                }
                catch (OperationCanceledException)
                {
                    branchCancelled.TrySetResult();
                    throw;
                }
                return new DirectoryListing([new("child.txt", false)]);
            }

            return new DirectoryListing([new("sub", true), new("a.txt", false)]);
        });
        session.Resize(10);
        await session.StartAsync(posted.Add, () => { });
        Drain(posted);

        await session.ExecuteAsync(PinTab);
        var tab1 = session.Left;
        await session.ExecuteAsync(PinTab);
        Drain(posted);

        // Start branch expansion in tab2, then close tab2 -> branch read must cancel without disturbing tab1!
        var expandTask = session.ExecuteAsync(Expand);
        await branchStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await session.ExecuteAsync(CloseTab);
        await branchCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await expandTask;
        Drain(posted);

        session.Left.Should().BeSameAs(tab1);
        tab1.Path.Should().Be(@"C:\work");
        tab1.EntryCount.Should().Be(2);
    }

    [Fact]
    public async Task WorkingDirectoryRename_UpdatesWorkingPathWhileKeepingPinnedHomeAndLabel()
    {
        using var posted = new BlockingCollection<Action>();
        var renamedListing = new DirectoryListing([new("file.txt", false)]);
        using var session = new NavigationSession(@"C:\base", (path, _) => path switch
        {
            @"C:\base" => new DirectoryListing([new("old", true)]),
            @"C:\base\old" => new DirectoryListing([new("file.txt", false)]),
            @"C:\base\renamed" => renamedListing,
            _ => new DirectoryListing([])
        });
        session.Resize(10);
        await session.StartAsync(posted.Add, () => { });
        Drain(posted);

        await session.ExecuteAsync(PinTab); // HomePath = C:\base, Label = "base"
        await session.ExecuteAsync(Open);   // Navigate into C:\base\old
        Drain(posted);
        session.Left.Path.Should().Be(@"C:\base\old");

        // Silent refresh renames C:\base\old -> C:\base\renamed while tab's pinned HomePath/Label stay unchanged.
        await session.RefreshAfterOperationAsync(new OperationRefreshPlan(
            [@"C:\base"],
            RenamedPath: new PathRename(@"C:\base\old", @"C:\base\renamed")));
        Drain(posted);

        session.Left.Path.Should().Be(@"C:\base\renamed");
        session.LeftTabs.Tabs.Should().Equal(new PaneTab(@"C:\base", "base"));

        await session.ExecuteAsync(PinTab);
        Drain(posted);
        session.LeftTabs.Tabs.Should().Equal(new PaneTab(@"C:\base", "base"), new PaneTab(@"C:\base\renamed", "renamed"));
    }

    [Fact]
    public async Task RefreshSelectionResolver_DoesNotMoveCursorInOtherTabToCreatedEntry()
    {
        using var posted = new BlockingCollection<Action>();
        var entries = new List<DirectoryEntry> { new("alpha.txt", false), new("zeta.txt", false) };
        using var session = new NavigationSession(@"C:\shared", (_, _) => new DirectoryListing([.. entries]));
        session.Resize(10);
        await session.StartAsync(posted.Add, () => { });
        Drain(posted);

        await session.ExecuteAsync(PinTab);
        await session.ExecuteAsync(End); // tab1 cursor on zeta.txt
        var tab1 = session.Left;

        await session.ExecuteAsync(PinTab);
        Drain(posted);
        var tab2 = session.Left; // tab2 cursor on alpha.txt

        var anchor = session.CaptureOperationAnchor(); // origin is tab2
        entries.Add(new("middle.txt", false));
        await session.RefreshAfterOperationAsync(new OperationRefreshPlan(
            [@"C:\shared"],
            OriginAnchor: anchor,
            TargetParentPath: @"C:\shared",
            TargetEntryName: "middle.txt",
            SelectionKind: RefreshSelectionKind.SelectName));
        Drain(posted);

        // Origin tab2 jumps to newly created middle.txt; hidden tab1 stays on zeta.txt!
        tab2.SelectedEntry!.Value.Entry.Name.Should().Be("middle.txt");
        tab1.SelectedEntry!.Value.Entry.Name.Should().Be("zeta.txt");
    }

    [Fact]
    public async Task GoToTabHome_OpensCaseSensitiveSiblingFolderWithDifferentContent()
    {
        var readCalls = new List<string>();
        using var posted = new BlockingCollection<Action>();
        using var session = new NavigationSession(@"C:\base\Work", (path, _) =>
        {
            readCalls.Add(path);
            return path switch
            {
                @"C:\base\Work" => new DirectoryListing([new("upper.txt", false)]),
                @"C:\base\work" => new DirectoryListing([new("lower.txt", false)]),
                @"C:\base" => new DirectoryListing([new("Work", true), new("work", true)]),
                _ => new DirectoryListing([])
            };
        });
        session.Resize(10);
        await session.StartAsync(posted.Add, () => { });
        Drain(posted);

        await session.ExecuteAsync(PinTab);
        await session.ExecuteAsync(Parent);
        Drain(posted);
        await session.ExecuteAsync(Down); // lower-case "work"
        await session.ExecuteAsync(Open);
        Drain(posted);
        session.Left.Path.Should().Be(@"C:\base\work");
        session.Left.EntryAt(0).Entry.Name.Should().Be("lower.txt");

        readCalls.Clear();
        await session.ExecuteAsync(GoToTabHome);
        Drain(posted);
        readCalls.Should().Equal(@"C:\base\Work");
        session.Left.Path.Should().Be(@"C:\base\Work");
        session.Left.EntryAt(0).Entry.Name.Should().Be("upper.txt");

        // Exact same path (case-sensitive) remains a no-op with no reads.
        readCalls.Clear();
        await session.ExecuteAsync(GoToTabHome);
        Drain(posted);
        readCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task SwitchAndClose_PreserveSavedFilterScrollWhenHeightIsUnchanged_AndClampAfterShrink()
    {
        using var posted = new BlockingCollection<Action>();
        using var session = new NavigationSession(@"C:\root", (path, _) => path switch
        {
            @"C:\root" => new DirectoryListing([new("a1", true), new("a2", true), new("a3", true), new("b", true)]),
            @"C:\root\b" => new DirectoryListing([new("a4", false), new("a5", false), new("a6", false), new("a7", false), new("a8", false)]),
            _ => new DirectoryListing([])
        });
        session.Resize(5); // 5 content rows -> 4 entry rows under active filter bar
        await session.StartAsync(posted.Add, () => { });
        Drain(posted);

        await session.ExecuteAsync(PinTab);
        var tab1 = session.Left;
        await session.ExecuteAsync(End); // b
        await session.ExecuteAsync(Expand);
        Drain(posted);
        session.AppendFilterText("a");
        await session.ExecuteAsync(Home); // cursor = 0 (a1)
        await session.ExecuteAsync(PageDown);
        tab1.Cursor.Should().Be(4); // a4 inside context b
        tab1.Top.Should().Be(4);

        // Pin second tab and return to first with unchanged height -> Top stays 4.
        await session.ExecuteAsync(PinTab);
        Drain(posted);
        await session.ExecuteAsync(PreviousTab);
        tab1.Cursor.Should().Be(4);
        tab1.Top.Should().Be(4);

        // Close neighbor tab while returning to first -> Top still stays 4.
        await session.ExecuteAsync(NextTab);
        await session.ExecuteAsync(CloseTab);
        session.Left.Should().BeSameAs(tab1);
        tab1.Cursor.Should().Be(4);
        tab1.Top.Should().Be(4);

        // Shrink height while tab 1 is hidden -> returning updates viewport height cleanly.
        await session.ExecuteAsync(PinTab);
        Drain(posted);
        session.Resize(3);
        await session.ExecuteAsync(PreviousTab);
        session.Left.Should().BeSameAs(tab1);
        tab1.Cursor.Should().Be(4);
    }

    [Fact]
    public async Task CloseInitialTab_ReleasesClosedPaneReferenceAfterInitialReadCompletes()
    {
        using var posted = new BlockingCollection<Action>();
        using var session = new NavigationSession(@"C:\work", (_, _) => new DirectoryListing([new("a.txt", false)]));
        session.Resize(10);
        await session.StartAsync(posted.Add, () => { });
        Drain(posted);

        var weakInitial = PinSecondAndCloseInitial(session, posted);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        weakInitial.IsAlive.Should().BeFalse();
        GC.KeepAlive(session);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference PinSecondAndCloseInitial(NavigationSession session, BlockingCollection<Action> posted)
    {
        var weak = new WeakReference(session.Left);
        session.ExecuteAsync(PinTab).GetAwaiter().GetResult();
        session.ExecuteAsync(PinTab).GetAwaiter().GetResult();
        Drain(posted);
        session.ExecuteAsync(PreviousTab).GetAwaiter().GetResult();
        session.ExecuteAsync(CloseTab).GetAwaiter().GetResult();
        return weak;
    }

    [Fact]
    public async Task CloseTab_CancelsPendingRefreshAndSortAndEmitsNoLateNotifications()
    {
        var refreshStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var refreshCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseRefresh = new ManualResetEventSlim();
        var blockRefresh = false;
        using var posted = new BlockingCollection<Action>();
        var redraws = 0;

        using var session = new NavigationSession(@"C:\work", (path, token) =>
        {
            if (path == @"C:\work" && Volatile.Read(ref blockRefresh))
            {
                refreshStarted.TrySetResult();
                try
                {
                    releaseRefresh.Wait(token);
                }
                catch (OperationCanceledException)
                {
                    refreshCancelled.TrySetResult();
                    throw;
                }
            }

            return new DirectoryListing([new("b.txt", false), new("a.txt", false)]);
        });
        session.Resize(10);
        await session.StartAsync(posted.Add, () => Interlocked.Increment(ref redraws));
        Drain(posted);

        await session.ExecuteAsync(PinTab);
        var tab1 = session.Left;
        var tab1Sort = tab1.Sort;
        await session.ExecuteAsync(PinTab);
        Drain(posted);
        var tab2 = session.Left;

        // Start a refresh and a deferred sort on tab 2, then close tab 2 before either posts back.
        Volatile.Write(ref blockRefresh, true);
        var refreshTask = session.ExecuteAsync(Refresh);
        await refreshStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var sortTask = session.ExecuteAsync(SortBySize);

        await session.ExecuteAsync(CloseTab);
        var redrawsAfterClose = Volatile.Read(ref redraws);

        await refreshCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        releaseRefresh.Set();
        await Task.WhenAll(refreshTask, sortTask);
        Drain(posted);

        Volatile.Read(ref redraws).Should().Be(redrawsAfterClose);
        session.Left.Should().BeSameAs(tab1);
        tab1.Sort.Should().Be(tab1Sort);
        tab2.LoadingPath.Should().BeNull();
    }

    [Fact]
    public async Task SwitchDuringDeferredSort_AppliesSortOnlyToOriginalTab()
    {
        using var posted = new BlockingCollection<Action>();
        using var session = new NavigationSession(@"C:\work", (_, _) =>
            new DirectoryListing([new("a.txt", false, SizeBytes: 10), new("b.txt", false, SizeBytes: 100)]));
        session.Resize(10);
        await session.StartAsync(posted.Add, () => { });
        Drain(posted);

        await session.ExecuteAsync(PinTab);
        var tab1 = session.Left;
        var tab1Sort = tab1.Sort;
        await session.ExecuteAsync(PinTab);
        Drain(posted);
        var tab2 = session.Left;
        tab2.EntryAt(0).Entry.Name.Should().Be("a.txt");

        // Defer applying the sort completion posted to the UI queue until after switching back to tab 1.
        var sortTask = session.ExecuteAsync(SortBySize);
        await sortTask;
        await session.ExecuteAsync(PreviousTab);
        session.Left.Should().BeSameAs(tab1);
        tab2.EntryAt(0).Entry.Name.Should().Be("a.txt"); // not yet applied

        Drain(posted);
        session.Left.Should().BeSameAs(tab1);
        tab1.Sort.Should().Be(tab1Sort);
        tab1.EntryAt(0).Entry.Name.Should().Be("a.txt");
        tab2.Sort.Column.Should().Be(PaneSortColumn.Size);
        tab2.EntryAt(0).Entry.Name.Should().Be("b.txt");
    }

    [Fact]
    public async Task GoToTabHome_FailurePreservesFilterCursorAndTopWhenMatchRemainsVisible()
    {
        var failHome = false;
        using var posted = new BlockingCollection<Action>();
        using var session = new NavigationSession(@"C:\sample", (path, _) =>
        {
            if (path == @"C:\sample" && failHome)
                return DirectoryListing.Failure(DirectoryReadError.AccessDenied);

            return path switch
            {
                @"C:\sample" => new DirectoryListing([new("sub", true)]),
                @"C:\sample\sub" => new DirectoryListing([new("a1", true), new("a2", true), new("a3", true), new("b", true)]),
                @"C:\sample\sub\b" => new DirectoryListing([new("a4", false), new("a5", false), new("a6", false), new("a7", false), new("a8", false)]),
                _ => new DirectoryListing([])
            };
        });
        session.Resize(5); // 5 content rows -> 4 entry rows under active filter bar
        await session.StartAsync(posted.Add, () => { });
        Drain(posted);

        await session.ExecuteAsync(PinTab);
        var tab = session.Left;
        await session.ExecuteAsync(Down); // sub
        await session.ExecuteAsync(Open);
        Drain(posted);
        await session.ExecuteAsync(End); // b
        await session.ExecuteAsync(Expand);
        Drain(posted);

        session.AppendFilterText("a");
        await session.ExecuteAsync(Home); // cursor = 0 (a1)
        await session.ExecuteAsync(PageDown);
        tab.Cursor.Should().Be(4); // a4 inside context b
        tab.Top.Should().Be(4);

        failHome = true;
        await session.ExecuteAsync(GoToTabHome);
        Drain(posted);

        tab.Path.Should().Be(@"C:\sample\sub");
        tab.OpenError.Should().Be(DirectoryReadError.AccessDenied);
        tab.IsFilterActive.Should().BeTrue();
        tab.Cursor.Should().Be(4);
        tab.Top.Should().Be(4);
    }

    [Fact]
    public void CloseTab_CancelsPendingTreeSortRequestAndIgnoresLateCompletion()
    {
        var nav = new DirectoryNavigation(@"C:\work");
        nav.InitialRead.Complete(new DirectoryListing([new("a.txt", false, SizeBytes: 10), new("b.txt", false, SizeBytes: 100)]));

        nav.Execute(PinTab, 10);
        var tab1 = nav.Left;
        var tab1Sort = tab1.Sort;

        var tab2Read = nav.Execute(PinTab, 10).ReadRequest!;
        var tab2 = nav.Left;
        tab2.SetBackgroundEnqueuers(_ => { }, _ => { }, _ => { });
        tab2Read.Complete(new DirectoryListing([new("a.txt", false, SizeBytes: 10), new("b.txt", false, SizeBytes: 100)]));

        var sortRequest = tab2.ChangeSort(PaneSortColumn.Size)!;
        sortRequest.IsCancelled.Should().BeFalse();

        nav.Execute(CloseTab, 10);

        sortRequest.IsCancelled.Should().BeTrue();
        sortRequest.Complete([]).Should().BeFalse();
        nav.Left.Should().BeSameAs(tab1);
        tab1.Sort.Should().Be(tab1Sort);
        tab1.EntryAt(0).Entry.Name.Should().Be("a.txt");
    }

    private static void Drain(Queue<Action> pending)
    {
        while (pending.Count > 0)
            pending.Dequeue()();
    }

    private static void Drain(BlockingCollection<Action> pending)
    {
        while (pending.TryTake(out var action))
            action();
    }

    private static void DrainUntil(BlockingCollection<Action> pending, Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            if (pending.TryTake(out var action, TimeSpan.FromMilliseconds(20)))
                action();
        }
        condition().Should().BeTrue();
    }
}
