using System.Runtime.CompilerServices;
using Paelyx.Twyx.Application.Navigation;
using Xunit;
using static Paelyx.Twyx.Application.Navigation.NavigationCommand;

namespace Paelyx.Twyx.Host.Tests;

public class DirectoryTreeNavigationTests
{
    [Fact]
    public void Expand_SecondPressEntersFirstChildAndEnterOpensNestedDirectory()
    {
        var navigation = CreateSampleRoot();
        var pane = navigation.Left;

        navigation.Execute(Down, 10);
        navigation.Execute(Down, 10); // Папка3
        var expandRequest = navigation.Execute(Expand, 10)!;

        Assert.Equal(Path.Combine("root", "Папка3"), expandRequest.Path);
        Assert.Equal(2, pane.Cursor);
        Assert.Equal(BranchState.Loading, pane.SelectedEntry!.Value.BranchState);
        Assert.Null(navigation.Execute(Expand, 10)); // ignored while loading

        expandRequest.Complete(new DirectoryListing([
            new("Проекты", true),
            new("заметки.txt", false)
        ]));

        Assert.Equal("root", pane.Path);
        Assert.Equal(2, pane.Cursor);
        Assert.Equal(6, pane.EntryCount);
        Assert.Equal(4, navigation.Right.EntryCount); // independent pane state
        Assert.Equal(BranchState.Expanded, pane.EntryAt(2).BranchState);
        Assert.Equal(Path.Combine("root", "Папка3", "Проекты"), pane.EntryAt(3).FullPath);
        Assert.Equal(1, pane.EntryAt(3).Depth);

        // Second → moves to first child without starting a new read.
        Assert.Null(navigation.Execute(Expand, 10));
        Assert.Equal(3, pane.Cursor);
        Assert.Equal("Проекты", pane.SelectedEntry!.Value.Entry.Name);

        // Enter on nested folder replaces root listing and clears all expansions.
        var openRequest = navigation.Execute(Open, 10)!;
        Assert.Equal(Path.Combine("root", "Папка3", "Проекты"), openRequest.Path);
        openRequest.Complete(new DirectoryListing([new("план.txt", false)]));

        Assert.Equal(openRequest.Path, pane.Path);
        Assert.Equal(1, pane.EntryCount);
        Assert.Equal(0, pane.Cursor);
        Assert.Equal(0, pane.EntryAt(0).Depth);
        Assert.Equal("план.txt", pane.SelectedEntry!.Value.Entry.Name);
    }

    [Fact]
    public void Collapse_FromDeepFileAndExpandedFoldersForgetsDescendantsAndKeepsSiblings()
    {
        var navigation = CreateSampleRoot();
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
        Assert.Equal("план.txt", pane.SelectedEntry!.Value.Entry.Name);
        Assert.Equal(2, pane.SelectedEntry!.Value.Depth);

        // First ← collapses Проекты and selects Проекты
        navigation.Execute(Collapse, 10);
        Assert.Equal(4, pane.Cursor);
        Assert.Equal("Проекты", pane.SelectedEntry!.Value.Entry.Name);
        Assert.Equal(BranchState.Collapsed, pane.SelectedEntry!.Value.BranchState);

        // Second ← from collapsed Проекты inside Папка3 collapses Папка3 and selects Папка3
        navigation.Execute(Collapse, 10);
        Assert.Equal(3, pane.Cursor);
        Assert.Equal("Папка3", pane.SelectedEntry!.Value.Entry.Name);
        Assert.Equal(BranchState.Collapsed, pane.SelectedEntry!.Value.BranchState);

        // Sibling Папка1 is still expanded
        Assert.Equal(BranchState.Expanded, pane.EntryAt(0).BranchState);
        Assert.Equal(5, pane.EntryCount);

        // Re-expanding Папка3 reads disk again and does not remember Проекты expansion
        var reread = navigation.Execute(Expand, 10)!;
        reread.Complete(new DirectoryListing([new("Проекты", true), new("заметки.txt", false)]));
        Assert.Equal(BranchState.Collapsed, pane.EntryAt(4).BranchState);

        // ← on ordinary top-level row stays put
        navigation.Execute(End, 10); // Папка4
        var versionBefore = pane.ContentVersion;
        navigation.Execute(Collapse, 10);
        Assert.Equal("Папка4", pane.SelectedEntry!.Value.Entry.Name);
        Assert.Equal(versionBefore, pane.ContentVersion);
    }

    [Fact]
    public void BranchUpAndDown_FollowNotesExampleAndParentPriority()
    {
        var navigation = CreateSampleRoot();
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
        Assert.Equal("заметки.txt", pane.SelectedEntry!.Value.Entry.Name);

        // Ctrl+↑ from заметки.txt skips Проекты and selects direct parent Папка3 (row 2)
        navigation.Execute(BranchUp, 10);
        Assert.Equal(2, pane.Cursor);
        Assert.Equal("Папка3", pane.SelectedEntry!.Value.Entry.Name);
        Assert.Equal(BranchState.Expanded, pane.EntryAt(3).BranchState); // Проекты still expanded

        // Ctrl+↑ at top-level Папка3 with no expanded folder above stays at row 2
        navigation.Execute(BranchUp, 10);
        Assert.Equal(2, pane.Cursor);

        // Ctrl+↓ from Папка3 goes to nested Проекты (row 3)
        navigation.Execute(BranchDown, 10);
        Assert.Equal(3, pane.Cursor);
        Assert.Equal("Проекты", pane.SelectedEntry!.Value.Entry.Name);

        // Move back to заметки.txt (row 5), Ctrl+↓ goes to Папка4 (row 6)
        navigation.Execute(Down, 10); // план.txt
        navigation.Execute(Down, 10); // заметки.txt
        navigation.Execute(BranchDown, 10);
        Assert.Equal(6, pane.Cursor);
        Assert.Equal("Папка4", pane.SelectedEntry!.Value.Entry.Name);

        // Ctrl+↓ at last expanded folder stops
        navigation.Execute(BranchDown, 10);
        Assert.Equal(6, pane.Cursor);

        // Ctrl+↑ from top-level Папка4 goes to previous expanded folder in list order (Проекты, row 3)
        navigation.Execute(BranchUp, 10);
        Assert.Equal(3, pane.Cursor);
        Assert.Equal("Проекты", pane.SelectedEntry!.Value.Entry.Name);

        // Ctrl+↑ from nested Проекты goes to direct parent Папка3 (row 2)
        navigation.Execute(BranchUp, 10);
        Assert.Equal(2, pane.Cursor);
        Assert.Equal("Папка3", pane.SelectedEntry!.Value.Entry.Name);

        // From Папка3, ← collapses Папка3 together with nested Проекты
        navigation.Execute(Collapse, 10);
        Assert.Equal(2, pane.Cursor);
        Assert.Equal(BranchState.Collapsed, pane.EntryAt(2).BranchState);
        Assert.Equal("Папка4", pane.EntryAt(3).Entry.Name);
        Assert.Equal(BranchState.Expanded, pane.EntryAt(3).BranchState);
    }

    [Fact]
    public void BranchUpAndDown_FallBackToUpAndDownWhenNoBranchesAreExpanded()
    {
        var navigation = CreateSampleRoot();
        var pane = navigation.Left;

        navigation.Execute(BranchDown, 10);
        Assert.Equal(1, pane.Cursor);
        navigation.Execute(BranchUp, 10);
        Assert.Equal(0, pane.Cursor);

        // A failed expand clears expanded state, so Ctrl+↑/↓ still act as ↑/↓.
        navigation.Execute(Expand, 10)!.Complete(DirectoryListing.Failure(DirectoryReadError.AccessDenied));
        Assert.False(pane.EntryAt(0).IsExpanded);
        Assert.Equal(DirectoryReadError.AccessDenied, pane.EntryAt(0).BranchError);

        navigation.Execute(BranchDown, 10);
        Assert.Equal(1, pane.Cursor);
        navigation.Execute(BranchUp, 10);
        Assert.Equal(0, pane.Cursor);
    }

    [Fact]
    public void Expand_EmptyAndErrorBranchesBehavePerRulesAndAllowRetry()
    {
        var navigation = CreateSampleRoot();
        var pane = navigation.Left;

        // Empty folder stays expanded and can be collapsed, second → does nothing.
        var emptyRequest = navigation.Execute(Expand, 10)!;
        emptyRequest.Complete(new DirectoryListing([]));
        Assert.Equal(BranchState.Empty, pane.EntryAt(0).BranchState);
        Assert.True(pane.EntryAt(0).IsExpanded);
        var version = pane.ContentVersion;
        Assert.Null(navigation.Execute(Expand, 10));
        Assert.Equal(version, pane.ContentVersion);

        navigation.Execute(Collapse, 10);
        Assert.Equal(BranchState.Collapsed, pane.EntryAt(0).BranchState);

        // Failed folder loses expanded state and next → retries.
        var failedRequest = navigation.Execute(Expand, 10)!;
        failedRequest.Complete(DirectoryListing.Failure(DirectoryReadError.AccessDenied));
        Assert.Equal(BranchState.Collapsed, pane.EntryAt(0).BranchState);
        Assert.Equal(DirectoryReadError.AccessDenied, pane.EntryAt(0).BranchError);

        var retry = navigation.Execute(Expand, 10)!;
        Assert.Equal(BranchState.Loading, pane.EntryAt(0).BranchState);
        Assert.Null(pane.EntryAt(0).BranchError);
        retry.Complete(new DirectoryListing([new("recovered.txt", false)]));
        Assert.Equal(BranchState.Expanded, pane.EntryAt(0).BranchState);
        Assert.Equal("recovered.txt", pane.EntryAt(1).Entry.Name);
    }

    [Fact]
    public void Expand_AtBottomEdgeScrollsOneRowWhenViewportHasAtLeastTwoRows()
    {
        var navigation = CreateSampleRoot();
        var pane = navigation.Left;

        // Viewport of 2 rows: move to Папка3 (row 2, Top = 1 -> bottom edge)
        navigation.Execute(Down, 2);
        navigation.Execute(Down, 2);
        Assert.Equal((2, 1), (pane.Cursor, pane.Top));

        navigation.Execute(Expand, 2)!.Complete(new DirectoryListing([new("child1", false), new("child2", false)]));
        Assert.Equal((2, 2), (pane.Cursor, pane.Top)); // scrolled by 1 to show child1 at row 3

        // With 1-row viewport, do not scroll off the folder
        navigation.Execute(Collapse, 1);
        navigation.Resize(1);
        Assert.Equal((2, 2), (pane.Cursor, pane.Top));
        navigation.Execute(Expand, 1)!.Complete(new DirectoryListing([new("child1", false)]));
        Assert.Equal((2, 2), (pane.Cursor, pane.Top));
    }

    [Fact]
    public void Expand_InsertionAboveCursorPreservesSelectedEntryAndScreenRow()
    {
        var navigation = new DirectoryNavigation("root");
        navigation.InitialRead.Complete(new DirectoryListing([
            new("dir0", true),
            new("dir1", true),
            new("dir2", true),
            new("dir3", true),
            new("dir4", true),
            new("dir5", true)
        ]));
        var pane = navigation.Left;

        // Expand dir0 at row 0, then move cursor down to dir4 (row 4, Top = 1, screenRow = 3)
        var req0 = navigation.Execute(Expand, 4)!;
        navigation.Execute(Down, 4);
        navigation.Execute(Down, 4);
        navigation.Execute(Down, 4);
        navigation.Execute(Down, 4);
        Assert.Equal((4, 1), (pane.Cursor, pane.Top));
        Assert.Equal("dir4", pane.SelectedEntry!.Value.Entry.Name);

        // Now dir0 finishes loading with 3 children above cursor
        req0.Complete(new DirectoryListing([
            new("c0", false),
            new("c1", false),
            new("c2", false)
        ]));

        // Cursor shifted from 4 to 7, Top shifted from 1 to 4 -> same entry at same screen row (7 - 4 == 3)
        Assert.Equal("dir4", pane.SelectedEntry!.Value.Entry.Name);
        Assert.Equal((7, 4), (pane.Cursor, pane.Top));
    }

    [Fact]
    public void Expand_ReverseOrderCompletionAcrossSiblingsUpdatesRowPositionsCorrectly()
    {
        var navigation = CreateSampleRoot();
        var pane = navigation.Left;

        var req1 = navigation.Execute(Expand, 10)!; // Папка1 (row 0)
        navigation.Execute(Down, 10);
        navigation.Execute(Down, 10);
        var req3 = navigation.Execute(Expand, 10)!; // Папка3 (row 2)
        navigation.Execute(Down, 10); // Папка4 (row 3)

        // Complete req3 first, then req1
        req3.Complete(new DirectoryListing([new("three-a", false), new("three-b", false)]));
        Assert.Equal("Папка4", pane.SelectedEntry!.Value.Entry.Name);
        Assert.Equal(5, pane.Cursor);

        req1.Complete(new DirectoryListing([new("one-a", false)]));
        Assert.Equal("Папка4", pane.SelectedEntry!.Value.Entry.Name);
        Assert.Equal(6, pane.Cursor);
        Assert.Equal("one-a", pane.EntryAt(1).Entry.Name);
        Assert.Equal("three-a", pane.EntryAt(4).Entry.Name);
    }

    [Fact]
    public void Expand_CollapseBeforeResponseCancelsRequestAndIgnoresLateRetryCollision()
    {
        var navigation = CreateSampleRoot();
        var pane = navigation.Left;

        var first = navigation.Execute(Expand, 10)!;
        navigation.Execute(Collapse, 10);
        Assert.True(first.IsCancelled);

        // Re-expand same folder before stale response arrives
        var second = navigation.Execute(Expand, 10)!;
        Assert.False(first.Complete(new DirectoryListing([new("stale", false)])));
        Assert.Equal(BranchState.Loading, pane.EntryAt(0).BranchState);

        Assert.True(second.Complete(new DirectoryListing([new("fresh", false)])));
        Assert.Equal(BranchState.Expanded, pane.EntryAt(0).BranchState);
        Assert.Equal("fresh", pane.EntryAt(1).Entry.Name);
    }

    [Fact]
    public void Open_SameNamedFoldersInDifferentBranchesResolveDistinctFullPaths()
    {
        var navigation = new DirectoryNavigation("root");
        navigation.InitialRead.Complete(new DirectoryListing([
            new("a", true),
            new("b", true)
        ]));

        navigation.Execute(Expand, 10)!.Complete(new DirectoryListing([new("shared", true)]));
        navigation.Execute(Down, 10);
        navigation.Execute(Down, 10);
        navigation.Execute(Expand, 10)!.Complete(new DirectoryListing([new("shared", true)]));

        navigation.Execute(Down, 10); // b\shared
        Assert.Equal(Path.Combine("root", "b", "shared"), navigation.Left.SelectedEntry!.Value.FullPath);
        var openB = navigation.Execute(Open, 10)!;
        Assert.Equal(Path.Combine("root", "b", "shared"), openB.Path);
    }

    [Fact]
    public async Task Open_FailedTransitionRestoresTreeAndAppliesDeferredBranchCompletion()
    {
        var pending = new Queue<Action>();
        var reads = new Dictionary<string, DirectoryListing>
        {
            ["root"] = new([new("a", true), new("b", true), new("c", true)]),
            [Path.Combine("root", "a")] = new([new("a1", false), new("a2", false)]),
            [Path.Combine("root", "b")] = DirectoryListing.Failure(DirectoryReadError.AccessDenied)
        };
        var redraws = 0;
        using var session = new NavigationSession("root", (path, _) => reads[path]);
        session.Resize(10);
        await session.StartAsync(pending.Enqueue, () => redraws++);
        pending.Dequeue()(); // initial read
        redraws = 0;

        // Start expanding 'a', move down to 'b', press Enter on 'b'
        await session.ExecuteAsync(Expand); // queues read for 'a'
        await session.ExecuteAsync(Down);   // cursor on 'b' (row 1)
        await session.ExecuteAsync(Open);   // queues read for 'b'
        var redrawsWhileLoading = redraws;

        // Branch read 'a' finishes while 'b' is still loading: must NOT disturb loading screen!
        pending.Dequeue()();
        Assert.Equal(redrawsWhileLoading, redraws);
        Assert.Equal(Path.Combine("root", "b"), session.Left.LoadingPath);

        // Now 'b' fails: restores tree, applies deferred 'a' completion, preserves 'b' selected!
        pending.Dequeue()();
        Assert.Equal(redrawsWhileLoading + 1, redraws);
        Assert.Equal(DirectoryReadError.AccessDenied, session.Left.OpenError);
        Assert.Equal("root", session.Left.Path);
        Assert.Equal("b", session.Left.SelectedEntry!.Value.Entry.Name);
        Assert.Equal(3, session.Left.Cursor); // shifted by 2 children of 'a'
        Assert.Equal("a1", session.Left.EntryAt(1).Entry.Name);
    }

    [Fact]
    public async Task Open_SuccessfulTransitionCancelsPendingBranchReadsAndDropsOldTree()
    {
        var branchStarted = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseBranch = new ManualResetEventSlim();
        var pending = new Queue<Action>();

        using var session = new NavigationSession("root", (path, token) =>
        {
            if (path == "root")
                return new DirectoryListing([new("slow", true), new("fast", true)]);

            if (path == Path.Combine("root", "slow"))
            {
                branchStarted.TrySetResult(token);
                releaseBranch.Wait(TimeSpan.FromSeconds(5));
                token.ThrowIfCancellationRequested();
                return new DirectoryListing([new("late", false)]);
            }

            return new DirectoryListing([new("inside-fast", false)]);
        });

        session.Resize(10);
        await session.StartAsync(pending.Enqueue, () => { });
        pending.Dequeue()();

        var slowTask = session.ExecuteAsync(Expand); // starts 'slow' branch read
        var slowToken = await branchStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await session.ExecuteAsync(Down); // move to 'fast'
        await session.ExecuteAsync(Open); // open 'fast'
        pending.Dequeue()(); // complete 'fast'

        Assert.True(slowToken.IsCancellationRequested);
        Assert.Equal(Path.Combine("root", "fast"), session.Left.Path);
        Assert.Equal(1, session.Left.EntryCount);
        Assert.Equal("inside-fast", session.Left.EntryAt(0).Entry.Name);

        releaseBranch.Set();
        await slowTask;
        Assert.Empty(pending);
    }

    [Fact]
    public async Task Collapse_CancelsInFlightChildBranchReadsInLoader()
    {
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var pending = new Queue<Action>();

        using var session = new NavigationSession("root", (path, token) =>
        {
            if (path == "root")
                return new DirectoryListing([new("parent", true)]);

            if (path == Path.Combine("root", "parent"))
                return new DirectoryListing([new("child", true)]);

            started.TrySetResult(token);
            release.Wait(TimeSpan.FromSeconds(5));
            token.ThrowIfCancellationRequested();
            return new DirectoryListing([new("grandchild", false)]);
        });

        session.Resize(10);
        await session.StartAsync(pending.Enqueue, () => { });
        pending.Dequeue()();

        await session.ExecuteAsync(Expand); // parent
        pending.Dequeue()();
        await session.ExecuteAsync(Expand); // enter child
        var childRead = session.ExecuteAsync(Expand); // start child load
        var childToken = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Collapse parent while child is still loading -> cancels child read!
        await session.ExecuteAsync(BranchUp);
        await session.ExecuteAsync(Collapse);

        Assert.True(childToken.IsCancellationRequested);
        release.Set();
        await childRead;
        Assert.Empty(pending);
    }

    [Fact]
    public async Task Expand_SwitchesPaneAndDisposesCleanly()
    {
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var pending = new Queue<Action>();
        var redraws = 0;

        using var session = new NavigationSession("root", (path, token) =>
        {
            if (path == "root")
                return new DirectoryListing([new("leftDir", true), new("other", true)]);

            started.TrySetResult(token);
            release.Wait(TimeSpan.FromSeconds(5));
            token.ThrowIfCancellationRequested();
            return new DirectoryListing([new("item", false)]);
        });

        session.Resize(10);
        await session.StartAsync(pending.Enqueue, () => redraws++);
        pending.Dequeue()();

        var expandTask = session.ExecuteAsync(Expand);
        var token = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await session.ExecuteAsync(SwitchPane);
        await session.ExecuteAsync(Down);
        Assert.Same(session.Right, session.Active);
        Assert.Equal(1, session.Right.Cursor);

        // Dispose cancels the branch read and prevents any later redraw.
        var redrawsBeforeDispose = redraws;
        session.Dispose();
        Assert.True(token.IsCancellationRequested);
        release.Set();
        await expandTask;
        Assert.Equal(redrawsBeforeDispose, redraws);
    }

    [Fact]
    public async Task Expand_InShortListPreservesScreenRowThroughSessionCompletion()
    {
        var pending = new Queue<Action>();
        var hundred = new DirectoryListing([.. Enumerable.Range(0, 100).Select(i => new DirectoryEntry($"f{i}", false))]);
        using var session = new NavigationSession("root", (path, _) => path == "root"
            ? new DirectoryListing([new("A", true), new("B", true), new("C", true)])
            : hundred);

        session.Resize(10);
        await session.StartAsync(pending.Enqueue, () => { });
        pending.Dequeue()();

        await session.ExecuteAsync(Expand); // A
        await session.ExecuteAsync(Down);   // B at screen row 1 (Cursor=1, Top=0)
        Assert.Equal((1, 0), (session.Left.Cursor, session.Left.Top));

        // Publish 100 children above cursor through the full session pipeline
        pending.Dequeue()();
        Assert.Equal("B", session.Left.SelectedEntry!.Value.Entry.Name);
        Assert.Equal((101, 100), (session.Left.Cursor, session.Left.Top));

        // Moving down to C keeps screen steady without snapping Top down
        await session.ExecuteAsync(Down);
        Assert.Equal("C", session.Left.SelectedEntry!.Value.Entry.Name);
        Assert.Equal((102, 100), (session.Left.Cursor, session.Left.Top));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Expand_SecondCompletionBelowCursorAndBoundaryBranchJumpPreserveScreenRow(bool completeAFirst)
    {
        var navigation = new DirectoryNavigation("root");
        navigation.InitialRead.Complete(new DirectoryListing([
            new("A", true),
            new("B", true),
            new("C", true)
        ]));
        var pane = navigation.Left;
        var hundred = new DirectoryListing([.. Enumerable.Range(0, 100).Select(i => new DirectoryEntry($"a{i}", false))]);
        var one = new DirectoryListing([new("c0", false)]);

        // Start expanding A (row 0) and C (row 2), then park cursor on B (row 1, Top = 0)
        var reqA = navigation.Execute(Expand, 10)!;
        navigation.Execute(End, 10);
        var reqC = navigation.Execute(Expand, 10)!;
        navigation.Execute(Up, 10);
        Assert.Equal((1, 0), (pane.Cursor, pane.Top));

        if (completeAFirst)
        {
            reqA.Complete(hundred);
            Assert.Equal((101, 100), (pane.Cursor, pane.Top));
            reqC.Complete(one);
        }
        else
        {
            reqC.Complete(one);
            Assert.Equal((1, 0), (pane.Cursor, pane.Top));
            reqA.Complete(hundred);
        }

        // B remains on screen row 1 (Cursor=101, Top=100) regardless of completion order
        Assert.Equal("B", pane.SelectedEntry!.Value.Entry.Name);
        Assert.Equal((101, 100), (pane.Cursor, pane.Top));

        // Move to last expanded folder C (row 102) and press Ctrl+↓ with no target below: Top stays 100
        navigation.Execute(Down, 10);
        Assert.Equal("C", pane.SelectedEntry!.Value.Entry.Name);
        Assert.Equal((102, 100), (pane.Cursor, pane.Top));
        navigation.Execute(BranchDown, 10);
        Assert.Equal((102, 100), (pane.Cursor, pane.Top));

        // Second → on C enters c0 without snapping Top down
        navigation.Execute(Expand, 10);
        Assert.Equal("c0", pane.SelectedEntry!.Value.Entry.Name);
        Assert.Equal((103, 100), (pane.Cursor, pane.Top));
    }

    [Fact]
    public void Open_CancelledBranchRequestReleasesOldTreeForGarbageCollection()
    {
        var (navigation, slowRequest, weakListingA) = SetupCancelledBranchScenario();
        Assert.True(slowRequest.IsCancelled);

        for (var i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(weakListingA.IsAlive);
        GC.KeepAlive(slowRequest);
        GC.KeepAlive(navigation);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (DirectoryNavigation Navigation, DirectoryReadRequest SlowRequest, WeakReference WeakListingA)
        SetupCancelledBranchScenario()
    {
        var navigation = new DirectoryNavigation("root");
        navigation.InitialRead.Complete(new DirectoryListing([
            new("A", true),
            new("B", true),
            new("C", true)
        ]));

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
    [InlineData("ctrl_up")]
    [InlineData("up")]
    [InlineData("home")]
    public void Collapse_ThreeLevelDeepBranchAfterScrollingRemovesAllDescendantsAndKeepsSibling(string returnMethod)
    {
        var navigation = new DirectoryNavigation("root");
        navigation.InitialRead.Complete(new DirectoryListing([new("A", true), new("S", true)]));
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
        Assert.Equal("D", pane.SelectedEntry!.Value.Entry.Name);

        switch (returnMethod)
        {
            case "ctrl_up":
                navigation.Execute(BranchUp, rows); // C
                navigation.Execute(BranchUp, rows); // B
                navigation.Execute(BranchUp, rows); // A
                break;
            case "up":
                while (pane.Cursor > 0)
                    navigation.Execute(Up, rows);
                break;
            case "home":
                navigation.Execute(Home, rows);
                break;
        }

        Assert.Equal("A", pane.SelectedEntry!.Value.Entry.Name);
        navigation.Execute(Collapse, rows);

        Assert.Equal(0, pane.Cursor);
        Assert.Equal("A", pane.SelectedEntry!.Value.Entry.Name);
        Assert.Equal(BranchState.Collapsed, pane.EntryAt(0).BranchState);
        Assert.Equal(3, pane.EntryCount); // A, ▾ S, s-child
        Assert.Equal("S", pane.EntryAt(1).Entry.Name);
        Assert.Equal(BranchState.Expanded, pane.EntryAt(1).BranchState);
        Assert.Equal("s-child", pane.EntryAt(2).Entry.Name);

        // Re-expanding A shows B collapsed
        navigation.Execute(Expand, rows)!.Complete(new DirectoryListing([new("a1", false), new("B", true)]));
        Assert.Equal(BranchState.Collapsed, pane.EntryAt(2).BranchState);
    }

    private static DirectoryNavigation CreateSampleRoot()
    {
        var navigation = new DirectoryNavigation("root");
        navigation.InitialRead.Complete(new DirectoryListing([
            new("Папка1", true),
            new("Папка2", true),
            new("Папка3", true),
            new("Папка4", true)
        ]));
        return navigation;
    }
}
