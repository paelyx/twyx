using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Navigation.Loading;
using Paelyx.Twyx.Application.Navigation.Refresh;
using Xunit;
using static Paelyx.Twyx.Application.Navigation.NavigationCommand;

namespace Paelyx.Twyx.Host.Tests.Application.Navigation;

public sealed class CollapseAllBranchesTests
{
    private static Dictionary<string, DirectoryListing> CreateAcceptanceFs() => new(StringComparer.OrdinalIgnoreCase)
    {
        [@"D:\Work"] = new([
            new("docs", true),
            new("src", true),
            new("tests", true),
            new("README.md", false)
        ]),
        [@"D:\Work\docs"] = new([new("guide.md", false), new("notes.md", false)]),
        [@"D:\Work\src"] = new([new("App", true), new("Lib", true)]),
        [@"D:\Work\src\App"] = new([new("Program.cs", false), new("Startup.cs", false)]),
        [@"D:\Work\src\Lib"] = new([new("Helper.cs", false)]),
        [@"D:\Work\tests"] = new([new("App", true)]),
        [@"D:\Work\tests\App"] = new([new("Program.cs", false), new("Tests.cs", false)])
    };

    [Theory]
    [InlineData(@"D:\Work\src\App\Program.cs", "src", false)]
    [InlineData(@"D:\Work\src\App", "src", false)]
    [InlineData(@"D:\Work\tests\App\Program.cs", "tests", false)]
    [InlineData(@"D:\Work\src", "src", false)]
    [InlineData(@"D:\Work\README.md", "README.md", false)]
    [InlineData(null, null, true)]
    public async Task AcceptanceScenario_CollapsesAllLeftBranchesWithoutTouchingRightOrMarks(
        string? startFullPath,
        string? expectedName,
        bool expectParentSelected)
    {
        var fs = CreateAcceptanceFs();
        var reads = 0;
        var posted = new Queue<Action>();
        var redraws = 0;
        using var session = new NavigationSession(@"D:\Work", (path, _) =>
        {
            reads++;
            return fs[path];
        });
        // Small height (1 [..] + 3 entries) so part of the expanded tree scrolls off screen
        session.Resize(4);
        await session.StartAsync(posted.Enqueue, () => redraws++);
        Drain(posted);

        // Expand docs, src/App, src/Lib, tests/App in Left pane
        await ExpandByPathAsync(session, posted, @"D:\Work\docs");
        await ExpandByPathAsync(session, posted, @"D:\Work\src");
        await ExpandByPathAsync(session, posted, @"D:\Work\src\App");
        await ExpandByPathAsync(session, posted, @"D:\Work\src\Lib");
        await ExpandByPathAsync(session, posted, @"D:\Work\tests");
        await ExpandByPathAsync(session, posted, @"D:\Work\tests\App");

        // Mark src/App/Program.cs, tests/App/Program.cs, README.md in Left
        await ToggleMarkByPathAsync(session, @"D:\Work\src\App\Program.cs");
        await ToggleMarkByPathAsync(session, @"D:\Work\tests\App\Program.cs");
        await ToggleMarkByPathAsync(session, @"D:\Work\README.md");

        // Switch to Right, expand src/App, mark src/App/Startup.cs, leave cursor there
        await session.ExecuteAsync(SwitchPane);
        await ExpandByPathAsync(session, posted, @"D:\Work\src");
        await ExpandByPathAsync(session, posted, @"D:\Work\src\App");
        await ToggleMarkByPathAsync(session, @"D:\Work\src\App\Startup.cs");
        var rightBefore = CaptureState(session.Right);

        // Switch back to Left and position cursor on the requested target row
        await session.ExecuteAsync(SwitchPane);
        if (startFullPath is null)
            await session.ExecuteAsync(Home);
        else
            await MoveToPathAsync(session.Left, session, startFullPath);

        var leftMarksBefore = session.Left.MarkVersion;
        var readsBefore = reads;
        var redrawsBefore = redraws;

        // Single CollapseAll command on Left
        await session.ExecuteAsync(CollapseAll);

        reads.Should().Be(readsBefore, "CollapseAll must not read the disk");
        redraws.Should().Be(redrawsBefore + 1);

        // Left shows only root entries (+ pinned [..])
        session.Left.Path.Should().Be(@"D:\Work");
        session.Left.HasParent.Should().BeTrue();
        session.Left.EntryCount.Should().Be(4);
        Enumerable.Range(0, session.Left.EntryCount)
            .Select(i => session.Left.EntryAt(i))
            .Should().OnlyContain(e => e.Depth == 0 && !e.IsExpanded);
        Enumerable.Range(0, session.Left.EntryCount)
            .Select(i => session.Left.EntryAt(i).Entry.Name)
            .Should().Equal("docs", "src", "tests", "README.md");

        // Expected selection and visibility
        if (expectParentSelected)
        {
            session.Left.IsParentSelected.Should().BeTrue();
            session.Left.Cursor.Should().BeNull();
        }
        else
        {
            session.Left.IsParentSelected.Should().BeFalse();
            session.Left.SelectedEntry!.Value.Entry.Name.Should().Be(expectedName);
            session.Left.Cursor.Should().BeInRange(session.Left.Top, session.Left.Top + 2);
        }

        // Marks preserved, 2 hidden
        session.Left.MarkVersion.Should().Be(leftMarksBefore);
        session.Left.MarkCount.Should().Be(3);
        session.Left.HiddenMarkCount.Should().Be(2);

        // Right pane completely unchanged
        CaptureState(session.Right).Should().Be(rightBefore);

        // Repeat press is a complete no-op
        var leftContentAfter = session.Left.ContentVersion;
        var leftNavAfter = session.Left.UserNavigationVersion;
        var redrawsAfter = redraws;
        await session.ExecuteAsync(CollapseAll);
        session.Left.ContentVersion.Should().Be(leftContentAfter);
        session.Left.UserNavigationVersion.Should().Be(leftNavAfter);
        redraws.Should().Be(redrawsAfter);

        // Re-expanding src shows App and Lib collapsed; re-expanding App reveals Program.cs mark
        await ExpandByPathAsync(session, posted, @"D:\Work\src");
        var appEntry = FindEntry(session.Left, @"D:\Work\src\App");
        var libEntry = FindEntry(session.Left, @"D:\Work\src\Lib");
        appEntry.BranchState.Should().Be(BranchState.Collapsed);
        libEntry.BranchState.Should().Be(BranchState.Collapsed);

        await ExpandByPathAsync(session, posted, @"D:\Work\src\App");
        session.Left.IsMarked(FindEntry(session.Left, @"D:\Work\src\App\Program.cs")).Should().BeTrue();
        session.Left.MarkCount.Should().Be(3);
        session.Left.HiddenMarkCount.Should().Be(1);
    }

    [Fact]
    public async Task CollapseAll_WorksOnRightPaneWithoutAffectingLeft()
    {
        var fs = CreateAcceptanceFs();
        var posted = new Queue<Action>();
        using var session = new NavigationSession(@"D:\Work", (path, _) => fs[path]);
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        await ExpandByPathAsync(session, posted, @"D:\Work\docs");
        var leftBefore = CaptureState(session.Left);

        await session.ExecuteAsync(SwitchPane);
        await ExpandByPathAsync(session, posted, @"D:\Work\src");
        await ExpandByPathAsync(session, posted, @"D:\Work\src\App");
        await MoveToPathAsync(session.Right, session, @"D:\Work\src\App\Program.cs");

        await session.ExecuteAsync(CollapseAll);

        session.Right.EntryCount.Should().Be(4);
        session.Right.SelectedEntry!.Value.Entry.Name.Should().Be("src");
        CaptureState(session.Left).Should().Be(leftBefore);
    }

    [Theory]
    [InlineData(@"D:\Empty", true)]
    [InlineData(@"D:\", false)]
    public async Task CollapseAll_OnEmptyDirectoryDoesNothing(string path, bool hasParent)
    {
        var posted = new Queue<Action>();
        var redraws = 0;
        using var session = new NavigationSession(path, (_, _) => new DirectoryListing([]));
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => redraws++);
        Drain(posted);
        redraws = 0;

        var contentBefore = session.Left.ContentVersion;
        var navBefore = session.Left.UserNavigationVersion;
        await session.ExecuteAsync(CollapseAll);

        session.Left.HasParent.Should().Be(hasParent);
        session.Left.IsParentSelected.Should().Be(hasParent);
        session.Left.ContentVersion.Should().Be(contentBefore);
        session.Left.UserNavigationVersion.Should().Be(navBefore);
        redraws.Should().Be(0);
    }

    [Fact]
    public async Task CollapseAll_OnlyErrorBranches_IsNoOpAndPreservesOpenErrorAndBranchErrors()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [@"D:\Work"] = new([new("bad", true), new("good", true)]),
            [@"D:\Work\bad"] = DirectoryListing.Failure(DirectoryReadError.AccessDenied),
            [@"D:\Work\good"] = DirectoryListing.Failure(DirectoryReadError.ReadFailed)
        };
        var posted = new Queue<Action>();
        var redraws = 0;
        using var session = new NavigationSession(@"D:\Work", (path, _) => fs[path]);
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => redraws++);
        Drain(posted);

        await ExpandByPathAsync(session, posted, @"D:\Work\bad");
        session.Left.EntryAt(0).BranchError.Should().Be(DirectoryReadError.AccessDenied);

        // Trigger OpenError by failing to open "good"
        await MoveToPathAsync(session.Left, session, @"D:\Work\good");
        await session.ExecuteAsync(Open);
        Drain(posted);
        session.Left.OpenError.Should().Be(DirectoryReadError.ReadFailed);

        var contentBefore = session.Left.ContentVersion;
        var navBefore = session.Left.UserNavigationVersion;
        var cursorBefore = session.Left.Cursor;
        var topBefore = session.Left.Top;
        redraws = 0;

        await session.ExecuteAsync(CollapseAll);

        session.Left.OpenError.Should().Be(DirectoryReadError.ReadFailed);
        session.Left.EntryAt(0).BranchError.Should().Be(DirectoryReadError.AccessDenied);
        session.Left.ContentVersion.Should().Be(contentBefore);
        session.Left.UserNavigationVersion.Should().Be(navBefore);
        session.Left.Cursor.Should().Be(cursorBefore);
        session.Left.Top.Should().Be(topBefore);
        redraws.Should().Be(0);
    }

    [Fact]
    public async Task CollapseAll_MixedStates_CollapsesExpandedLoadingEmptyAndKeepsRootErrorRow()
    {
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var posted = new Queue<Action>();
        var redraws = 0;
        using var session = new NavigationSession(@"D:\Work", (path, token) =>
        {
            if (path == @"D:\Work")
                return new([new("a-expanded", true), new("b-error", true), new("c-empty", true), new("d-loading", true), new("z.txt", false)]);
            if (path == @"D:\Work\a-expanded")
                return new([new("sub.txt", false)]);
            if (path == @"D:\Work\b-error")
                return DirectoryListing.Failure(DirectoryReadError.AccessDenied);
            if (path == @"D:\Work\c-empty")
                return new([]);

            started.TrySetResult(token);
            release.Wait(TimeSpan.FromSeconds(5));
            token.ThrowIfCancellationRequested();
            return new([new("late.txt", false)]);
        });
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => redraws++);
        Drain(posted);

        await ExpandByPathAsync(session, posted, @"D:\Work\a-expanded");
        await ExpandByPathAsync(session, posted, @"D:\Work\b-error");
        await ExpandByPathAsync(session, posted, @"D:\Work\c-empty");
        await MoveToPathAsync(session.Left, session, @"D:\Work\d-loading");
        var loadingTask = session.ExecuteAsync(Expand);
        var loadingToken = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        session.Left.EntryAt(0).BranchState.Should().Be(BranchState.Expanded);
        session.Left.EntryAt(2).BranchError.Should().Be(DirectoryReadError.AccessDenied);
        session.Left.EntryAt(3).BranchState.Should().Be(BranchState.Empty);
        session.Left.EntryAt(4).BranchState.Should().Be(BranchState.Loading);

        await session.ExecuteAsync(CollapseAll);

        loadingToken.IsCancellationRequested.Should().BeTrue();
        release.Set();
        await loadingTask;
        Drain(posted);

        session.Left.EntryCount.Should().Be(5);
        session.Left.EntryAt(0).BranchState.Should().Be(BranchState.Collapsed);
        session.Left.EntryAt(1).BranchError.Should().Be(DirectoryReadError.AccessDenied);
        session.Left.EntryAt(2).BranchState.Should().Be(BranchState.Collapsed);
        session.Left.EntryAt(3).BranchState.Should().Be(BranchState.Collapsed);
        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be("d-loading");

        // Second press does nothing because only collapsed error row remains
        var versionAfter = session.Left.ContentVersion;
        redraws = 0;
        await session.ExecuteAsync(CollapseAll);
        session.Left.ContentVersion.Should().Be(versionAfter);
        redraws.Should().Be(0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CollapseAll_SingleEmptyOrLoadingFolderNotifiesEvenWhenCursorTopAndCountUnchanged(bool isEmpty)
    {
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var posted = new Queue<Action>();
        var redraws = 0;
        using var session = new NavigationSession(@"D:\Work", (path, token) =>
        {
            if (path == @"D:\Work")
                return new([new("only", true)]);
            if (isEmpty)
                return new([]);

            started.TrySetResult(token);
            release.Wait(TimeSpan.FromSeconds(5));
            token.ThrowIfCancellationRequested();
            return new([new("late.txt", false)]);
        });
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => redraws++);
        Drain(posted);

        Task? pending = null;
        if (isEmpty)
        {
            await session.ExecuteAsync(Expand);
            Drain(posted);
            session.Left.EntryAt(0).BranchState.Should().Be(BranchState.Empty);
        }
        else
        {
            pending = session.ExecuteAsync(Expand);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            session.Left.EntryAt(0).BranchState.Should().Be(BranchState.Loading);
        }

        var cursorBefore = session.Left.Cursor;
        var topBefore = session.Left.Top;
        var countBefore = session.Left.EntryCount;
        var contentBefore = session.Left.ContentVersion;
        var navBefore = session.Left.UserNavigationVersion;
        redraws = 0;

        await session.ExecuteAsync(CollapseAll);

        session.Left.Cursor.Should().Be(cursorBefore);
        session.Left.Top.Should().Be(topBefore);
        session.Left.EntryCount.Should().Be(countBefore);
        session.Left.ContentVersion.Should().Be(contentBefore + 1);
        session.Left.UserNavigationVersion.Should().Be(navBefore + 1);
        session.Left.EntryAt(0).BranchState.Should().Be(BranchState.Collapsed);
        redraws.Should().Be(1);

        release.Set();
        if (pending is not null)
            await pending;
        Drain(posted);
    }

    [Fact]
    public async Task CollapseAll_RootDirectoryWithoutParentAndResizeKeepsLastRowVisible()
    {
        var entries = Enumerable.Range(0, 12).Select(i => new DirectoryEntry($"d{i:00}", true)).ToArray();
        var posted = new Queue<Action>();
        using var session = new NavigationSession(@"D:\", (path, _) =>
            path == @"D:\" ? new([.. entries]) : new([new("c1", false), new("c2", false)]));
        session.Resize(4);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        await ExpandByPathAsync(session, posted, @"D:\d00");
        await MoveToPathAsync(session.Left, session, @"D:\d11");
        await session.ExecuteAsync(Expand);
        Drain(posted);
        await MoveToPathAsync(session.Left, session, @"D:\d11\c2");

        await session.ExecuteAsync(CollapseAll);

        session.Left.HasParent.Should().BeFalse();
        session.Left.EntryCount.Should().Be(12);
        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be("d11");
        session.Left.Cursor.Should().Be(11);
        session.Left.Top.Should().Be(8);

        // Shrink viewport and confirm cursor stays visible
        session.Resize(2);
        session.Left.Cursor.Should().Be(11);
        session.Left.Top.Should().Be(10);
    }

    [Fact]
    public async Task CollapseAll_CancelsDescendantReadsButKeepsOtherPaneReadAndIgnoresLateReExpandCollision()
    {
        var childStarted = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var rightStarted = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseChild = new ManualResetEventSlim();
        using var releaseRight = new ManualResetEventSlim();
        var firstChildRead = true;
        var posted = new Queue<Action>();

        using var session = new NavigationSession(@"D:\Work", (path, token) =>
        {
            if (path == @"D:\Work")
                return new([new("parent", true), new("other", true)]);
            if (path == @"D:\Work\parent")
                return new([new("child", true)]);
            if (path == @"D:\Work\parent\child")
            {
                if (firstChildRead)
                {
                    firstChildRead = false;
                    childStarted.TrySetResult(token);
                    releaseChild.Wait(TimeSpan.FromSeconds(5));
                    return new([new("stale.txt", false)]);
                }

                return new([new("fresh.txt", false)]);
            }

            rightStarted.TrySetResult(token);
            releaseRight.Wait(TimeSpan.FromSeconds(5));
            return new([new("right-item.txt", false)]);
        });
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        // Start a read in Right pane
        await session.ExecuteAsync(SwitchPane);
        await MoveToPathAsync(session.Right, session, @"D:\Work\other");
        var rightTask = session.ExecuteAsync(Expand);
        var rightToken = await rightStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Expand parent and start slow read on parent\child in Left pane
        await session.ExecuteAsync(SwitchPane);
        await ExpandByPathAsync(session, posted, @"D:\Work\parent");
        await MoveToPathAsync(session.Left, session, @"D:\Work\parent\child");
        var staleChildTask = session.ExecuteAsync(Expand);
        var childToken = await childStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // CollapseAll cancels Left descendant read, keeps Right read active
        await session.ExecuteAsync(CollapseAll);
        childToken.IsCancellationRequested.Should().BeTrue();
        rightToken.IsCancellationRequested.Should().BeFalse();

        // Re-expand parent and child before stale response is released ("other" sorts before "parent")
        await ExpandByPathAsync(session, posted, @"D:\Work\parent");
        await ExpandByPathAsync(session, posted, @"D:\Work\parent\child");
        FindEntry(session.Left, @"D:\Work\parent\child\fresh.txt").Entry.Name.Should().Be("fresh.txt");

        releaseChild.Set();
        await staleChildTask;
        releaseRight.Set();
        await rightTask;
        Drain(posted);

        // Stale response did not overwrite Left; Right completed normally
        Enumerable.Range(0, session.Left.EntryCount).Select(i => session.Left.EntryAt(i).Entry.Name)
            .Should().Contain("fresh.txt").And.NotContain("stale.txt");
        Enumerable.Range(0, session.Right.EntryCount).Select(i => session.Right.EntryAt(i).Entry.Name)
            .Should().Contain("right-item.txt");
    }

    [Fact]
    public async Task CollapseAll_WhileTransitionReadIsPending_DoesNothing()
    {
        var pending = new Queue<Action>();
        using var session = new NavigationSession(@"D:\Work", (path, _) =>
        {
            if (path == @"D:\Work")
                return new([new("a", true), new("b", true)]);
            if (path == @"D:\Work\b")
                return DirectoryListing.Failure(DirectoryReadError.AccessDenied);
            return new([new("inside.txt", false)]);
        });
        session.Resize(10);
        await session.StartAsync(pending.Enqueue, () => { });
        Drain(pending);

        await ExpandByPathAsync(session, pending, @"D:\Work\a");
        await MoveToPathAsync(session.Left, session, @"D:\Work\b");
        await session.ExecuteAsync(Open); // b is now LoadingPath
        session.Left.LoadingPath.Should().Be(@"D:\Work\b");

        await session.ExecuteAsync(CollapseAll);

        // Complete transition with failure -> restored tree still has 'a' expanded!
        pending.Dequeue()();
        session.Left.Path.Should().Be(@"D:\Work");
        session.Left.OpenError.Should().Be(DirectoryReadError.AccessDenied);
        session.Left.EntryAt(0).IsExpanded.Should().BeTrue();
        session.Left.EntryCount.Should().Be(3);
    }

    [Fact]
    public async Task CollapseAll_WithActiveFilterAndMatchingNestedEntry_ClearsFilterAndSelectsRootBranch()
    {
        var fs = CreateAcceptanceFs();
        var reads = 0;
        var posted = new Queue<Action>();
        using var session = new NavigationSession(@"D:\Work", (path, _) =>
        {
            reads++;
            return fs[path];
        });
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        await ExpandByPathAsync(session, posted, @"D:\Work\docs");
        await ExpandByPathAsync(session, posted, @"D:\Work\src");
        await ExpandByPathAsync(session, posted, @"D:\Work\src\App");
        await ExpandByPathAsync(session, posted, @"D:\Work\tests");
        await ExpandByPathAsync(session, posted, @"D:\Work\tests\App");

        // Filter to "Prog" — matches src\App\Program.cs and tests\App\Program.cs (neither "src" nor "tests" matches "Prog")
        session.Left.AppendFilterText("Prog", 10);
        session.Left.IsFilterActive.Should().BeTrue();
        session.Left.SelectedEntry!.Value.FullPath.Should().Be(@"D:\Work\src\App\Program.cs");

        // Move to second direct match (tests\App\Program.cs)
        await session.ExecuteAsync(Down);
        session.Left.SelectedEntry!.Value.FullPath.Should().Be(@"D:\Work\tests\App\Program.cs");

        var readsBefore = reads;
        var viewBefore = session.Left.ViewVersion;

        // Ordinary Left (Collapse) does nothing while filtering
        await session.ExecuteAsync(Collapse);
        session.Left.IsFilterActive.Should().BeTrue();
        session.Left.FilterQuery.Should().Be("Prog");
        session.Left.SelectedEntry!.Value.FullPath.Should().Be(@"D:\Work\tests\App\Program.cs");

        // CollapseAll clears filter and selects "tests"
        await session.ExecuteAsync(CollapseAll);
        reads.Should().Be(readsBefore);
        session.Left.IsFilterActive.Should().BeFalse();
        session.Left.FilterQuery.Should().BeEmpty();
        session.Left.ViewVersion.Should().Be(viewBefore + 1);
        session.Left.EntryCount.Should().Be(4);
        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be("tests");
        Enumerable.Range(0, session.Left.EntryCount).Select(session.Left.EntryAt)
            .Should().OnlyContain(e => !e.IsExpanded && e.Depth == 0);
    }

    [Theory]
    [InlineData(@"D:\Work\src\App\Program.cs", "src", false)]
    [InlineData(@"D:\Work\README.md", "README.md", false)]
    [InlineData(null, null, true)]
    public async Task CollapseAll_WithZeroFilterMatchesAndExpandedBranches_ClearsFilterAndUsesSavedOrigin(
        string? originPath,
        string? expectedName,
        bool expectParentSelected)
    {
        var fs = CreateAcceptanceFs();
        var posted = new Queue<Action>();
        using var session = new NavigationSession(@"D:\Work", (path, _) => fs[path]);
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        await ExpandByPathAsync(session, posted, @"D:\Work\src");
        await ExpandByPathAsync(session, posted, @"D:\Work\src\App");
        if (originPath is null)
            await session.ExecuteAsync(Home);
        else
            await MoveToPathAsync(session.Left, session, originPath);

        session.Left.AppendFilterText("zzzzzz", 10);
        session.Left.IsFilterActive.Should().BeTrue();
        session.Left.EntryCount.Should().Be(0);
        session.Left.Cursor.Should().BeNull();

        await session.ExecuteAsync(CollapseAll);

        session.Left.IsFilterActive.Should().BeFalse();
        session.Left.EntryCount.Should().Be(4);
        if (expectParentSelected)
        {
            session.Left.IsParentSelected.Should().BeTrue();
            session.Left.Cursor.Should().BeNull();
        }
        else
        {
            session.Left.SelectedEntry!.Value.Entry.Name.Should().Be(expectedName);
        }
    }

    [Fact]
    public async Task CollapseAll_WithZeroFilterMatchesAndDeletedOrigin_FallsBackToSavedIndex()
    {
        var fs = CreateAcceptanceFs();
        var posted = new Queue<Action>();
        using var session = new NavigationSession(@"D:\Work", (path, _) => fs[path]);
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        await ExpandByPathAsync(session, posted, @"D:\Work\docs");
        // Move to docs\notes.md (tree row 2: docs=0, guide.md=1, notes.md=2)
        await MoveToPathAsync(session.Left, session, @"D:\Work\docs\notes.md");
        session.Left.Cursor.Should().Be(2);

        // Start filtering with zero matches
        session.Left.AppendFilterText("zzzzzz", 10);
        session.Left.IsFilterActive.Should().BeTrue();
        session.Left.EntryCount.Should().Be(0);

        // Remove docs\notes.md and refresh while filtered; FallbackIndex 2 now points to "src"
        fs[@"D:\Work\docs"] = new([new("guide.md", false)]);
        await session.RefreshAfterOperationAsync(new OperationRefreshPlan([@"D:\Work\docs"], DeletedPath: @"D:\Work\docs\notes.md"));
        Drain(posted);

        await session.ExecuteAsync(CollapseAll);

        session.Left.IsFilterActive.Should().BeFalse();
        session.Left.EntryCount.Should().Be(4);
        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be("src");
        Enumerable.Range(0, session.Left.EntryCount).Select(session.Left.EntryAt)
            .Should().OnlyContain(e => !e.IsExpanded && e.Depth == 0);
    }

    [Fact]
    public async Task CollapseAll_WithActiveFilterAndNoExpandedBranches_KeepsFilterAndSelection()
    {
        var posted = new Queue<Action>();
        var redraws = 0;
        using var session = new NavigationSession(@"D:\Work", (_, _) =>
            new([new("alpha.txt", false), new("beta.txt", false)]));
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => redraws++);
        Drain(posted);

        session.Left.AppendFilterText("al", 10);
        var contentBefore = session.Left.ContentVersion;
        var viewBefore = session.Left.ViewVersion;
        var navBefore = session.Left.UserNavigationVersion;
        redraws = 0;

        await session.ExecuteAsync(CollapseAll);

        session.Left.IsFilterActive.Should().BeTrue();
        session.Left.FilterQuery.Should().Be("al");
        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be("alpha.txt");
        session.Left.ContentVersion.Should().Be(contentBefore);
        session.Left.ViewVersion.Should().Be(viewBefore);
        session.Left.UserNavigationVersion.Should().Be(navBefore);
        redraws.Should().Be(0);
    }

    private static async Task ExpandByPathAsync(NavigationSession session, Queue<Action> posted, string fullPath)
    {
        await MoveToPathAsync(session.Active, session, fullPath);
        await session.ExecuteAsync(Expand);
        Drain(posted);
    }

    private static async Task ToggleMarkByPathAsync(NavigationSession session, string fullPath)
    {
        await MoveToPathAsync(session.Active, session, fullPath);
        await session.ExecuteAsync(ToggleMark);
    }

    private static async Task MoveToPathAsync(DirectoryPane pane, NavigationSession session, string fullPath)
    {
        var target = Enumerable.Range(0, pane.EntryCount)
            .Single(i => string.Equals(pane.EntryAt(i).FullPath, fullPath, StringComparison.OrdinalIgnoreCase));
        if (pane.IsParentSelected)
            await session.ExecuteAsync(Down);

        while (pane.Cursor < target)
            await session.ExecuteAsync(Down);
        while (pane.Cursor > target)
            await session.ExecuteAsync(Up);
    }

    private static PaneEntry FindEntry(DirectoryPane pane, string fullPath) =>
        Enumerable.Range(0, pane.EntryCount)
            .Select(pane.EntryAt)
            .Single(e => string.Equals(e.FullPath, fullPath, StringComparison.OrdinalIgnoreCase));

    private static (int EntryCount, int? Cursor, int Top, bool ParentSelected, long ContentVersion, long MarkVersion, int MarkCount, int HiddenMarkCount)
        CaptureState(DirectoryPane pane) =>
        (pane.EntryCount, pane.Cursor, pane.Top, pane.IsParentSelected, pane.ContentVersion, pane.MarkVersion, pane.MarkCount, pane.HiddenMarkCount);

    private static void Drain(Queue<Action> posted)
    {
        while (posted.Count > 0)
            posted.Dequeue()();
    }
}
