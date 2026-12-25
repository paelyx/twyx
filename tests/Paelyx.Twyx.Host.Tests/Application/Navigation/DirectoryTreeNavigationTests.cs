using System.Runtime.CompilerServices;
using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Navigation.Loading;
using Paelyx.Twyx.Host.Tests.Infrastructure;
using Xunit;
using static Paelyx.Twyx.Application.Navigation.NavigationCommand;

namespace Paelyx.Twyx.Host.Tests.Application.Navigation;

public class DirectoryTreeNavigationTests
{
    [Fact]
    public void Expand_SecondPressEntersFirstChildAndEnterOpensNestedDirectory()
    {
        var navigation = Prepare(new Builder().WithSampleRoot());
        var pane = navigation.Left;

        navigation.Execute(Down, 10);
        navigation.Execute(Down, 10); // Папка3
        var expandRequest = navigation.Execute(Expand, 10)!;

        expandRequest.Path.Should().Be(Path.Combine("root", "Папка3"));
        pane.Cursor.Should().Be(2);
        pane.SelectedEntry!.Value.BranchState.Should().Be(BranchState.Loading);
        navigation.Execute(Expand, 10).Should().BeNull(); // ignored while loading

        expandRequest.Complete(new DirectoryListing([
            new("Проекты", true),
            new("заметки.txt", false)
        ]));

        pane.Path.Should().Be("root");
        pane.Cursor.Should().Be(2);
        pane.EntryCount.Should().Be(6);
        navigation.Right.EntryCount.Should().Be(4); // independent pane state
        pane.EntryAt(2).BranchState.Should().Be(BranchState.Expanded);
        pane.EntryAt(3).FullPath.Should().Be(Path.Combine("root", "Папка3", "Проекты"));
        pane.EntryAt(3).Depth.Should().Be(1);

        // Second → moves to first child without starting a new read.
        navigation.Execute(Expand, 10).Should().BeNull();
        pane.Cursor.Should().Be(3);
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("Проекты");

        // Enter on nested folder replaces root listing and clears all expansions.
        var openRequest = navigation.Execute(Open, 10)!;
        openRequest.Path.Should().Be(Path.Combine("root", "Папка3", "Проекты"));
        openRequest.Complete(new DirectoryListing([new("план.txt", false)]));

        pane.Path.Should().Be(openRequest.Path);
        pane.EntryCount.Should().Be(1);
        pane.Cursor.Should().Be(0);
        pane.EntryAt(0).Depth.Should().Be(0);
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("план.txt");
    }

    [Fact]
    public void Collapse_FromDeepFileAndExpandedFoldersForgetsDescendantsAndKeepsSiblings()
    {
        var navigation = Prepare(new Builder().WithSampleRoot());
        var pane = navigation.Left;

        // Expand Папка1 (sibling that must survive)
        navigation.Execute(Expand, 10)!.Complete(new DirectoryListing([new("sibling.txt", false)]));

        // Move to Папка3 (now row 3), expand it
        navigation.Execute(Down, 10); // sibling.txt
        navigation.Execute(Down, 10); // Папка2
        navigation.Execute(Down, 10); // Папка3
        navigation.Execute(Expand, 10)!.Complete(new DirectoryListing([
            new("Проекты", true),
            new("заметки.txt", false)
        ]));

        // Enter Проекты and expand it
        navigation.Execute(Expand, 10); // cursor -> Проекты (row 4)
        navigation.Execute(Expand, 10)!.Complete(new DirectoryListing([new("план.txt", false)]));
        navigation.Execute(Expand, 10); // cursor -> план.txt (row 5)
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("план.txt");
        pane.SelectedEntry!.Value.Depth.Should().Be(2);

        // First ← collapses Проекты and selects Проекты
        navigation.Execute(Collapse, 10);
        pane.Cursor.Should().Be(4);
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("Проекты");
        pane.SelectedEntry!.Value.BranchState.Should().Be(BranchState.Collapsed);

        // Second ← from collapsed Проекты inside Папка3 collapses Папка3 and selects Папка3
        navigation.Execute(Collapse, 10);
        pane.Cursor.Should().Be(3);
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("Папка3");
        pane.SelectedEntry!.Value.BranchState.Should().Be(BranchState.Collapsed);

        // Sibling Папка1 is still expanded
        pane.EntryAt(0).BranchState.Should().Be(BranchState.Expanded);
        pane.EntryCount.Should().Be(5);

        // Re-expanding Папка3 reads disk again and does not remember Проекты expansion
        var reread = navigation.Execute(Expand, 10)!;
        reread.Complete(new DirectoryListing([new("Проекты", true), new("заметки.txt", false)]));
        pane.EntryAt(4).BranchState.Should().Be(BranchState.Collapsed);

        // ← on ordinary top-level row stays put
        navigation.Execute(End, 10); // Папка4
        var versionBefore = pane.ContentVersion;
        navigation.Execute(Collapse, 10);
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("Папка4");
        pane.ContentVersion.Should().Be(versionBefore);
    }

    [Fact]
    public void BranchUpAndDown_FollowNotesExampleAndParentPriority()
    {
        var navigation = Prepare(new Builder().WithSampleRoot());
        var pane = navigation.Left;

        // Expand Папка3 (row 2)
        navigation.Execute(Down, 10);
        navigation.Execute(Down, 10);
        navigation.Execute(Expand, 10)!.Complete(new DirectoryListing([
            new("Проекты", true),
            new("заметки.txt", false)
        ]));

        // Expand Проекты (row 3)
        navigation.Execute(Expand, 10);
        navigation.Execute(Expand, 10)!.Complete(new DirectoryListing([new("план.txt", false)]));

        // Expand Папка4 (row 6)
        navigation.Execute(End, 10);
        navigation.Execute(Expand, 10)!.Complete(new DirectoryListing([new("doc.txt", false)]));

        // Layout:
        // 0: Папка1
        // 1: Папка2
        // 2: ▾ Папка3
        // 3:   ▾ Проекты
        // 4:     план.txt
        // 5:   заметки.txt
        // 6: ▾ Папка4
        // 7:   doc.txt

        // Put cursor on заметки.txt (row 5)
        navigation.Execute(Up, 10);
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("заметки.txt");

        // Ctrl+↑ from заметки.txt skips Проекты and selects direct parent Папка3 (row 2)
        navigation.Execute(BranchUp, 10);
        pane.Cursor.Should().Be(2);
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("Папка3");
        pane.EntryAt(3).BranchState.Should().Be(BranchState.Expanded); // Проекты still expanded

        // Ctrl+↑ at top-level Папка3 with no expanded folder above stays at row 2
        navigation.Execute(BranchUp, 10);
        pane.Cursor.Should().Be(2);

        // Ctrl+↓ from Папка3 goes to nested Проекты (row 3)
        navigation.Execute(BranchDown, 10);
        pane.Cursor.Should().Be(3);
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("Проекты");

        // Move back to заметки.txt (row 5), Ctrl+↓ goes to Папка4 (row 6)
        navigation.Execute(Down, 10); // план.txt
        navigation.Execute(Down, 10); // заметки.txt
        navigation.Execute(BranchDown, 10);
        pane.Cursor.Should().Be(6);
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("Папка4");

        // Ctrl+↓ at last expanded folder stops
        navigation.Execute(BranchDown, 10);
        pane.Cursor.Should().Be(6);

        // Ctrl+↑ from top-level Папка4 goes to previous expanded folder in list order (Проекты, row 3)
        navigation.Execute(BranchUp, 10);
        pane.Cursor.Should().Be(3);
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("Проекты");

        // Ctrl+↑ from nested Проекты goes to direct parent Папка3 (row 2)
        navigation.Execute(BranchUp, 10);
        pane.Cursor.Should().Be(2);
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("Папка3");

        // From Папка3, ← collapses Папка3 together with nested Проекты
        navigation.Execute(Collapse, 10);
        pane.Cursor.Should().Be(2);
        pane.EntryAt(2).BranchState.Should().Be(BranchState.Collapsed);
        pane.EntryAt(3).Entry.Name.Should().Be("Папка4");
        pane.EntryAt(3).BranchState.Should().Be(BranchState.Expanded);
    }

    [Fact]
    public void BranchUpAndDown_FallBackToUpAndDownWhenNoBranchesAreExpanded()
    {
        var navigation = Prepare(new Builder().WithSampleRoot());
        var pane = navigation.Left;

        navigation.Execute(BranchDown, 10);
        pane.Cursor.Should().Be(1);
        navigation.Execute(BranchUp, 10);
        pane.Cursor.Should().Be(0);

        // A failed expand clears expanded state, so Ctrl+↑/↓ still act as ↑/↓.
        navigation.Execute(Expand, 10)!.Complete(DirectoryListing.Failure(DirectoryReadError.AccessDenied));
        pane.EntryAt(0).IsExpanded.Should().BeFalse();
        pane.EntryAt(0).BranchError.Should().Be(DirectoryReadError.AccessDenied);

        navigation.Execute(BranchDown, 10);
        pane.Cursor.Should().Be(1);
        navigation.Execute(BranchUp, 10);
        pane.Cursor.Should().Be(0);
    }

    [Fact]
    public void Expand_EmptyAndErrorBranchesBehavePerRulesAndAllowRetry()
    {
        var navigation = Prepare(new Builder().WithSampleRoot());
        var pane = navigation.Left;

        // Empty folder stays expanded and can be collapsed, second → does nothing.
        var emptyRequest = navigation.Execute(Expand, 10)!;
        emptyRequest.Complete(new DirectoryListing([]));
        pane.EntryAt(0).BranchState.Should().Be(BranchState.Empty);
        pane.EntryAt(0).IsExpanded.Should().BeTrue();
        var version = pane.ContentVersion;
        navigation.Execute(Expand, 10).Should().BeNull();
        pane.ContentVersion.Should().Be(version);

        navigation.Execute(Collapse, 10);
        pane.EntryAt(0).BranchState.Should().Be(BranchState.Collapsed);

        // Failed folder loses expanded state and next → retries.
        var failedRequest = navigation.Execute(Expand, 10)!;
        failedRequest.Complete(DirectoryListing.Failure(DirectoryReadError.AccessDenied));
        pane.EntryAt(0).BranchState.Should().Be(BranchState.Collapsed);
        pane.EntryAt(0).BranchError.Should().Be(DirectoryReadError.AccessDenied);

        var retry = navigation.Execute(Expand, 10)!;
        pane.EntryAt(0).BranchState.Should().Be(BranchState.Loading);
        pane.EntryAt(0).BranchError.Should().BeNull();
        retry.Complete(new DirectoryListing([new("recovered.txt", false)]));
        pane.EntryAt(0).BranchState.Should().Be(BranchState.Expanded);
        pane.EntryAt(1).Entry.Name.Should().Be("recovered.txt");
    }

    [Fact]
    public void Expand_AtBottomEdgeScrollsOneRowWhenViewportHasAtLeastTwoRows()
    {
        var navigation = Prepare(new Builder().WithSampleRoot());
        var pane = navigation.Left;

        // Viewport of 2 rows: move to Папка3 (row 2, Top = 1 -> bottom edge)
        navigation.Execute(Down, 2);
        navigation.Execute(Down, 2);
        pane.Position().Should().Be((2, 1));

        navigation.Execute(Expand, 2)!.Complete(new DirectoryListing([new("child1", false), new("child2", false)]));
        pane.Position().Should().Be((2, 2)); // scrolled by 1 to show child1 at row 3

        // With 1-row viewport, do not scroll off the folder
        navigation.Execute(Collapse, 1);
        navigation.Resize(1);
        pane.Position().Should().Be((2, 2));
        navigation.Execute(Expand, 1)!.Complete(new DirectoryListing([new("child1", false)]));
        pane.Position().Should().Be((2, 2));
    }

    [Fact]
    public void Expand_InsertionAboveCursorPreservesSelectedEntryAndScreenRow()
    {
        var data = new Builder()
            .WithDirectories("dir0", "dir1", "dir2", "dir3", "dir4", "dir5")
            .WithExpectedPosition(7, 4);
        var navigation = Prepare(data);
        var pane = navigation.Left;

        // Expand dir0 at row 0, then move cursor down to dir4 (row 4, Top = 1, screenRow = 3)
        var req0 = navigation.Execute(Expand, 4)!;
        navigation.Execute(Down, 4);
        navigation.Execute(Down, 4);
        navigation.Execute(Down, 4);
        navigation.Execute(Down, 4);
        pane.Position().Should().Be((4, 1));
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("dir4");

        // Now dir0 finishes loading with 3 children above cursor
        req0.Complete(new DirectoryListing([
            new("c0", false),
            new("c1", false),
            new("c2", false)
        ]));

        // Cursor shifted from 4 to 7, Top shifted from 1 to 4 -> same entry at same screen row (7 - 4 == 3)
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("dir4");
        pane.Position().Should().Be(data.Expected);
    }

    [Fact]
    public void Expand_ReverseOrderCompletionAcrossSiblingsUpdatesRowPositionsCorrectly()
    {
        var navigation = Prepare(new Builder().WithSampleRoot());
        var pane = navigation.Left;

        var req1 = navigation.Execute(Expand, 10)!; // Папка1 (row 0)
        navigation.Execute(Down, 10);
        navigation.Execute(Down, 10);
        var req3 = navigation.Execute(Expand, 10)!; // Папка3 (row 2)
        navigation.Execute(Down, 10); // Папка4 (row 3)

        // Complete req3 first, then req1
        req3.Complete(new DirectoryListing([new("three-a", false), new("three-b", false)]));
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("Папка4");
        pane.Cursor.Should().Be(5);

        req1.Complete(new DirectoryListing([new("one-a", false)]));
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("Папка4");
        pane.Cursor.Should().Be(6);
        pane.EntryAt(1).Entry.Name.Should().Be("one-a");
        pane.EntryAt(4).Entry.Name.Should().Be("three-a");
    }

    [Fact]
    public void Expand_CollapseBeforeResponseCancelsRequestAndIgnoresLateRetryCollision()
    {
        var navigation = Prepare(new Builder().WithSampleRoot());
        var pane = navigation.Left;

        var first = navigation.Execute(Expand, 10)!;
        navigation.Execute(Collapse, 10);
        first.IsCancelled.Should().BeTrue();

        // Re-expand same folder before stale response arrives
        var second = navigation.Execute(Expand, 10)!;
        first.Complete(new DirectoryListing([new("stale", false)])).Should().BeFalse();
        pane.EntryAt(0).BranchState.Should().Be(BranchState.Loading);

        second.Complete(new DirectoryListing([new("fresh", false)])).Should().BeTrue();
        pane.EntryAt(0).BranchState.Should().Be(BranchState.Expanded);
        pane.EntryAt(1).Entry.Name.Should().Be("fresh");
    }

    [Fact]
    public void Open_SameNamedFoldersInDifferentBranchesResolveDistinctFullPaths()
    {
        var navigation = Prepare(new Builder().WithDirectories("a", "b"));

        navigation.Execute(Expand, 10)!.Complete(new DirectoryListing([new("shared", true)]));
        navigation.Execute(Down, 10);
        navigation.Execute(Down, 10);
        navigation.Execute(Expand, 10)!.Complete(new DirectoryListing([new("shared", true)]));

        navigation.Execute(Down, 10); // b\shared
        navigation.Left.SelectedEntry!.Value.FullPath.Should().Be(Path.Combine("root", "b", "shared"));
        var openB = navigation.Execute(Open, 10)!;
        openB.Path.Should().Be(Path.Combine("root", "b", "shared"));
    }

    [Fact]
    public async Task Open_FailedTransitionRestoresTreeAndAppliesDeferredBranchCompletion()
    {
        var data = new Builder()
            .WithDirectories("a", "b", "c")
            .WithListing(Path.Combine("root", "a"), new([new("a1", false), new("a2", false)]))
            .WithReadError(Path.Combine("root", "b"), DirectoryReadError.AccessDenied)
            .WithViewport(10);
        var pending = new Queue<Action>();
        var redraws = 0;
        using var session = await PrepareSession(data, pending, () => redraws++);
        redraws = 0;

        // Start expanding 'a', move down to 'b', press Enter on 'b'
        await session.ExecuteAsync(Expand); // queues read for 'a'
        await session.ExecuteAsync(Down);   // cursor on 'b' (row 1)
        await session.ExecuteAsync(Open);   // queues read for 'b'
        var redrawsWhileLoading = redraws;

        // Branch read 'a' finishes while 'b' is still loading: must NOT disturb loading screen!
        pending.Dequeue()();
        redraws.Should().Be(redrawsWhileLoading);
        session.Left.LoadingPath.Should().Be(Path.Combine("root", "b"));

        // Now 'b' fails: restores tree, applies deferred 'a' completion, preserves 'b' selected!
        pending.Dequeue()();
        redraws.Should().Be(redrawsWhileLoading + 1);
        session.Left.OpenError.Should().Be(DirectoryReadError.AccessDenied);
        session.Left.Path.Should().Be("root");
        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be("b");
        session.Left.Cursor.Should().Be(3); // shifted by 2 children of 'a'
        session.Left.EntryAt(1).Entry.Name.Should().Be("a1");
    }

    [Fact]
    public async Task Open_SuccessfulTransitionCancelsPendingBranchReadsAndDropsOldTree()
    {
        var branchStarted = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseBranch = new ManualResetEventSlim();
        var pending = new Queue<Action>();
        var data = new Builder()
            .WithDirectories("slow", "fast")
            .WithViewport(10);
        using var session = await PrepareSession(data, pending, () => { }, (path, token) =>
        {
            if (path == Path.Combine("root", "slow"))
            {
                branchStarted.TrySetResult(token);
                releaseBranch.Wait(TimeSpan.FromSeconds(5));
                token.ThrowIfCancellationRequested();
                return new DirectoryListing([new("late", false)]);
            }

            return new DirectoryListing([new("inside-fast", false)]);
        });

        var slowTask = session.ExecuteAsync(Expand); // starts 'slow' branch read
        var slowToken = await branchStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await session.ExecuteAsync(Down); // move to 'fast'
        await session.ExecuteAsync(Open); // open 'fast'
        pending.Dequeue()(); // complete 'fast'

        slowToken.IsCancellationRequested.Should().BeTrue();
        session.Left.Path.Should().Be(Path.Combine("root", "fast"));
        session.Left.EntryCount.Should().Be(1);
        session.Left.EntryAt(0).Entry.Name.Should().Be("inside-fast");

        releaseBranch.Set();
        await slowTask;
        pending.Should().BeEmpty();
    }

    [Fact]
    public async Task Collapse_CancelsInFlightChildBranchReadsInLoader()
    {
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var pending = new Queue<Action>();
        var data = new Builder()
            .WithDirectories("parent")
            .WithViewport(10);
        using var session = await PrepareSession(data, pending, () => { }, (path, token) =>
        {
            if (path == Path.Combine("root", "parent"))
                return new DirectoryListing([new("child", true)]);

            started.TrySetResult(token);
            release.Wait(TimeSpan.FromSeconds(5));
            token.ThrowIfCancellationRequested();
            return new DirectoryListing([new("grandchild", false)]);
        });

        await session.ExecuteAsync(Expand); // parent
        pending.Dequeue()();
        await session.ExecuteAsync(Expand); // enter child
        var childRead = session.ExecuteAsync(Expand); // start child load
        var childToken = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Collapse parent while child is still loading -> cancels child read!
        await session.ExecuteAsync(BranchUp);
        await session.ExecuteAsync(Collapse);

        childToken.IsCancellationRequested.Should().BeTrue();
        release.Set();
        await childRead;
        pending.Should().BeEmpty();
    }

    [Fact]
    public async Task Expand_SwitchesPaneAndDisposesCleanly()
    {
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var pending = new Queue<Action>();
        var redraws = 0;
        var data = new Builder()
            .WithDirectories("leftDir", "other")
            .WithViewport(10);
        using var session = await PrepareSession(data, pending, () => redraws++, (_, token) =>
        {
            started.TrySetResult(token);
            release.Wait(TimeSpan.FromSeconds(5));
            token.ThrowIfCancellationRequested();
            return new DirectoryListing([new("item", false)]);
        });

        var expandTask = session.ExecuteAsync(Expand);
        var token = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await session.ExecuteAsync(SwitchPane);
        await session.ExecuteAsync(Down);
        session.Active.Should().BeSameAs(session.Right);
        session.Right.Cursor.Should().Be(1);

        // Dispose cancels the branch read and prevents any later redraw.
        var redrawsBeforeDispose = redraws;
        session.Dispose();
        token.IsCancellationRequested.Should().BeTrue();
        release.Set();
        await expandTask;
        redraws.Should().Be(redrawsBeforeDispose);
    }

    [Fact]
    public async Task Expand_InShortListPreservesScreenRowThroughSessionCompletion()
    {
        var hundred = new DirectoryListing([.. Enumerable.Range(0, 100).Select(i => new DirectoryEntry($"f{i}", false))]);
        var data = new Builder()
            .WithDirectories("A", "B", "C")
            .WithListing(Path.Combine("root", "A"), hundred)
            .WithViewport(10);
        var pending = new Queue<Action>();
        using var session = await PrepareSession(data, pending, () => { });

        await session.ExecuteAsync(Expand); // A
        await session.ExecuteAsync(Down);   // B at screen row 1 (Cursor=1, Top=0)
        session.Left.Position().Should().Be((1, 0));

        // Publish 100 children above cursor through the full session pipeline
        pending.Dequeue()();
        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be("B");
        session.Left.Position().Should().Be((101, 100));

        // Moving down to C keeps screen steady without snapping Top down
        await session.ExecuteAsync(Down);
        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be("C");
        session.Left.Position().Should().Be((102, 100));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Expand_SecondCompletionBelowCursorAndBoundaryBranchJumpPreserveScreenRow(bool completeAFirst)
    {
        var data = new Builder()
            .WithDirectories("A", "B", "C")
            .WithExpectedPosition(101, 100);
        var navigation = Prepare(data);
        var pane = navigation.Left;
        var hundred = new DirectoryListing([.. Enumerable.Range(0, 100).Select(i => new DirectoryEntry($"a{i}", false))]);
        var one = new DirectoryListing([new("c0", false)]);

        // Start expanding A (row 0) and C (row 2), then park cursor on B (row 1, Top = 0)
        var reqA = navigation.Execute(Expand, 10)!;
        navigation.Execute(End, 10);
        var reqC = navigation.Execute(Expand, 10)!;
        navigation.Execute(Up, 10);
        pane.Position().Should().Be((1, 0));

        if (completeAFirst)
        {
            reqA.Complete(hundred);
            pane.Position().Should().Be(data.Expected);
            reqC.Complete(one);
        }
        else
        {
            reqC.Complete(one);
            pane.Position().Should().Be((1, 0));
            reqA.Complete(hundred);
        }

        // B remains on screen row 1 (Cursor=101, Top=100) regardless of completion order
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("B");
        pane.Position().Should().Be(data.Expected);

        // Move to last expanded folder C (row 102) and press Ctrl+↓ with no target below: Top stays 100
        navigation.Execute(Down, 10);
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("C");
        pane.Position().Should().Be((102, 100));
        navigation.Execute(BranchDown, 10);
        pane.Position().Should().Be((102, 100));

        // Second → on C enters c0 without snapping Top down
        navigation.Execute(Expand, 10);
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("c0");
        pane.Position().Should().Be((103, 100));
    }

    [Fact]
    public void Open_CancelledBranchRequestReleasesOldTreeForGarbageCollection()
    {
        var (navigation, slowRequest, weakListingA) = SetupCancelledBranchScenario();
        slowRequest.IsCancelled.Should().BeTrue();

        for (var i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        weakListingA.IsAlive.Should().BeFalse();
        GC.KeepAlive(slowRequest);
        GC.KeepAlive(navigation);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (DirectoryNavigation Navigation, DirectoryReadRequest SlowRequest, WeakReference WeakListingA)
        SetupCancelledBranchScenario()
    {
        var navigation = Prepare(new Builder().WithDirectories("A", "B", "C"));

        var listingA = new DirectoryListing([.. Enumerable.Range(0, 1000).Select(i => new DirectoryEntry($"a{i}", false))]);
        var weakA = new WeakReference(listingA);
        navigation.Execute(Expand, 10)!.Complete(listingA);

        navigation.Execute(End, 10); // C
        var slowRequest = navigation.Execute(Expand, 10)!;

        navigation.Execute(Up, 10); // B
        navigation.Execute(Open, 10)!.Complete(new DirectoryListing([new("insideB", false)]));
        return (navigation, slowRequest, weakA);
    }

    [Theory]
    [InlineData(BranchUp)]
    [InlineData(Up)]
    [InlineData(Home)]
    public void Collapse_ThreeLevelDeepBranchAfterScrollingRemovesAllDescendantsAndKeepsSibling(NavigationCommand returnCommand)
    {
        var navigation = Prepare(new Builder().WithDirectories("A", "S"));
        var pane = navigation.Left;
        const int rows = 3;

        // Expand sibling S first
        navigation.Execute(Down, rows);
        navigation.Execute(Expand, rows)!.Complete(new DirectoryListing([new("s-child", false)]));

        // Return to A and expand 3 nested levels: A -> B -> C -> D
        navigation.Execute(Home, rows);
        navigation.Execute(Expand, rows)!.Complete(new DirectoryListing([new("a1", false), new("B", true)]));
        navigation.Execute(Down, rows);
        navigation.Execute(Down, rows); // B
        navigation.Execute(Expand, rows)!.Complete(new DirectoryListing([new("b1", false), new("C", true)]));
        navigation.Execute(Down, rows);
        navigation.Execute(Down, rows); // C
        navigation.Execute(Expand, rows)!.Complete(new DirectoryListing([new("c1", false), new("D", false)]));
        navigation.Execute(Down, rows);
        navigation.Execute(Down, rows); // D (scrolled!)
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("D");

        switch (returnCommand)
        {
            case BranchUp:
                navigation.Execute(BranchUp, rows); // C
                navigation.Execute(BranchUp, rows); // B
                navigation.Execute(BranchUp, rows); // A
                break;
            case Up:
                while (pane.Cursor > 0)
                    navigation.Execute(Up, rows);
                break;
            case Home:
                navigation.Execute(Home, rows);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(returnCommand), returnCommand, null);
        }

        pane.SelectedEntry!.Value.Entry.Name.Should().Be("A");
        navigation.Execute(Collapse, rows);

        pane.Cursor.Should().Be(0);
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("A");
        pane.EntryAt(0).BranchState.Should().Be(BranchState.Collapsed);
        pane.EntryCount.Should().Be(3); // A, ▾ S, s-child
        pane.EntryAt(1).Entry.Name.Should().Be("S");
        pane.EntryAt(1).BranchState.Should().Be(BranchState.Expanded);
        pane.EntryAt(2).Entry.Name.Should().Be("s-child");

        // Re-expanding A shows B collapsed
        navigation.Execute(Expand, rows)!.Complete(new DirectoryListing([new("a1", false), new("B", true)]));
        pane.EntryAt(2).BranchState.Should().Be(BranchState.Collapsed);
    }

    private static DirectoryNavigation Prepare(Builder data)
    {
        var navigation = new DirectoryNavigation("root");
        navigation.InitialRead.Complete(new DirectoryListing([.. data.Entries]));
        return navigation;
    }

    private static async Task<NavigationSession> PrepareSession(
        Builder data,
        Queue<Action> pending,
        Action onRedraw,
        Func<string, CancellationToken, DirectoryListing>? childReader = null)
    {
        var session = new NavigationSession("root", (path, token) =>
        {
            if (path == "root")
                return new DirectoryListing([.. data.Entries]);

            return data.Listings.TryGetValue(path, out var listing)
                ? listing
                : childReader!(path, token);
        });
        session.Resize(data.ViewportRows);
        await session.StartAsync(pending.Enqueue, onRedraw);
        pending.Dequeue()();
        return session;
    }

    private sealed class Builder
    {
        public List<DirectoryEntry> Entries { get; } = [];
        public Dictionary<string, DirectoryListing> Listings { get; } = [];
        public int ViewportRows { get; private set; } = 10;
        public (int? Cursor, int Top) Expected { get; private set; }

        public Builder WithSampleRoot() => WithDirectories("Папка1", "Папка2", "Папка3", "Папка4");

        public Builder WithDirectories(params string[] names)
        {
            foreach (var name in names)
                Entries.Add(new DirectoryEntry(name, true));
            return this;
        }

        public Builder WithListing(string path, DirectoryListing listing)
        {
            Listings[path] = listing;
            return this;
        }

        public Builder WithReadError(string path, DirectoryReadError error)
        {
            Listings[path] = DirectoryListing.Failure(error);
            return this;
        }

        public Builder WithViewport(int rows)
        {
            ViewportRows = rows;
            return this;
        }

        public Builder WithExpectedPosition(int? cursor, int top)
        {
            Expected = (cursor, top);
            return this;
        }
    }
}
