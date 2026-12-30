using System.Collections.Concurrent;
using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Navigation.Refresh;
using Paelyx.Twyx.Application.Paths;
using Paelyx.Twyx.Host.Tests.Infrastructure;
using Xunit;
using static Paelyx.Twyx.Application.Navigation.NavigationCommand;

namespace Paelyx.Twyx.Host.Tests.Application.Navigation;

public class PathNavigationTests
{
    private const string Start = @"C:\Projects\App";

    [Fact]
    public async Task TryBeginGoToPath_RequiresRunningSessionAndProbe()
    {
        using var session = new NavigationSession(Start, (_, _) => new DirectoryListing([]),
            probe: (_, _) => new(PathTarget.Directory));
        session.TryBeginGoToPath().Should().BeNull();
        await session.StartAsync(action => action(), () => { });
        using var navigation = session.TryBeginGoToPath();
        navigation.Should().NotBeNull();
        session.Dispose();
        session.TryBeginGoToPath().Should().BeNull();

        using var noProbe = new NavigationSession(Start, (_, _) => new DirectoryListing([]));
        await noProbe.StartAsync(action => action(), () => { });
        noProbe.TryBeginGoToPath().Should().BeNull();
    }

    [Theory]
    [InlineData("d:\\", @"D:\", false)]
    [InlineData("\"d:\\My Files\\data \"", @"D:\My Files\data ", true)]
    [InlineData("\"..\\Docs\"", @"C:\Projects\Docs", true)]
    [InlineData(@"..\Docs", @"C:\Projects\Docs", true)]
    [InlineData(@"./build./nested/../test ", @"C:\Projects\App\build.\test ", true)]
    [InlineData(@"D:/", @"D:\", false)]
    [InlineData(@"..\..\..", @"C:\", false)]
    [InlineData(@"\\server\share\", @"\\server\share", false)]
    [InlineData(@"//server/share/../my folder", @"\\server\share\my folder", true)]
    public async Task Submit_OpensEmptyDirectoryFromPanePathEvenWithNestedSelection(string input, string expected, bool parent)
    {
        var pending = new Queue<Action>();
        using var session = await PrepareTree(pending, new DirectoryListing([]));
        var other = Snapshot(session.Left);
        using var navigation = session.TryBeginGoToPath()!;
        await navigation.SubmitAsync(input, error => error.Should().BeNull());
        pending.Dequeue()();

        session.Right.Path.Should().Be(expected);
        session.Right.EntryCount.Should().Be(0);
        session.Right.IsParentSelected.Should().Be(parent);
        session.Right.Position().Should().Be(((int?)null, 0));
        Snapshot(session.Left).Should().Be(other);
    }

    [Theory]
    [InlineData("", PathNavigationError.InvalidPath)]
    [InlineData("\"D:\\file.txt\\\"", PathNavigationError.InvalidPath)]
    [InlineData("\"D:\\file.txt", PathNavigationError.InvalidPath)]
    [InlineData("D:\\file.txt\"", PathNavigationError.InvalidPath)]
    [InlineData("  ", PathNavigationError.InvalidPath)]
    [InlineData(@"C:folder", PathNavigationError.InvalidPath)]
    [InlineData(@"\folder", PathNavigationError.InvalidPath)]
    [InlineData(@"\\server", PathNavigationError.InvalidPath)]
    [InlineData(@"\\server\", PathNavigationError.InvalidPath)]
    [InlineData(@"\\?\C:\", PathNavigationError.InvalidPath)]
    [InlineData(@"\\server\..\folder", PathNavigationError.InvalidPath)]
    [InlineData(@"bad*name", PathNavigationError.InvalidPath)]
    [InlineData(@"D:\file.txt/", PathNavigationError.InvalidPath)]
    [InlineData(@"D:\denied", PathNavigationError.AccessDenied)]
    [InlineData(@"D:\missing", PathNavigationError.NotFound)]
    [InlineData(@"D:\unreadable", PathNavigationError.ReadFailed)]
    [InlineData(@"D:\file.txt", PathNavigationError.ReadFailed)]
    public async Task Failure_PreservesExpandedTreeSelectionScrollAndVersions(string input, PathNavigationError expected)
    {
        var pending = new Queue<Action>();
        using var session = await PrepareTree(pending, DirectoryListing.Failure(DirectoryReadError.ReadFailed));
        var before = Snapshot(session.Right);
        using var navigation = session.TryBeginGoToPath()!;
        await navigation.SubmitAsync(input, error => error.Should().Be(expected));
        pending.Dequeue()();

        Snapshot(session.Right).Should().Be(before);
    }

    [Fact]
    public async Task Submit_UsesStoredFileNameWhenInputIsAShortAlias()
    {
        const string name = "Project Summary December.txt";
        using var session = new NavigationSession(Start, (_, _) => new DirectoryListing([new(name, false)]),
            probe: (_, _) => new(PathTarget.File, Path.Combine(Start, name)));
        await session.StartAsync(action => action(), () => { });
        using var navigation = session.TryBeginGoToPath()!;

        await navigation.SubmitAsync("PROJEC~1.TXT", error => error.Should().BeNull());

        session.Active.SelectedEntry!.Value.Entry.Name.Should().Be(name);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OperationBeforeApply_RechecksTargetAndUsesFreshListing(bool deleteTarget)
    {
        using var posted = new BlockingCollection<Action>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var listing = new DirectoryListing([new("file.txt", false), new("other.txt", false)]);
        using var session = new NavigationSession(Start, (_, _) => listing,
            probe: (path, _) => new(listing.Entries.Any(e => e.Name == Path.GetFileName(path)) ? PathTarget.File : PathTarget.NotFound));
        await session.StartAsync(posted.Add, () => { });
        posted.Take(timeout.Token)();
        using var navigation = session.TryBeginGoToPath()!;
        var results = new List<PathNavigationError?>();
        await navigation.SubmitAsync("file.txt", results.Add);
        var apply = posted.Take(timeout.Token);

        var removed = deleteTarget ? "file.txt" : "other.txt";
        var remaining = deleteTarget ? "other.txt" : "file.txt";
        listing = new DirectoryListing([new(remaining, false)]);
        await session.RefreshAfterOperationAsync(new OperationRefreshPlan([Start], DeletedPath: Path.Combine(Start, removed)));
        apply();
        while (results.Count == 0 || posted.Count > 0)
            posted.Take(timeout.Token)();

        results.Should().ContainSingle().Which.Should().Be(deleteTarget ? PathNavigationError.NotFound : null);
        foreach (var pane in new[] { session.Left, session.Right })
            pane.VisibleListing!.Entries.Should().ContainSingle().Which.Name.Should().Be(remaining);
        if (!deleteTarget)
            session.Active.SelectedEntry!.Value.Entry.Name.Should().Be("file.txt");
    }

    [Theory]
    [InlineData("gone")]
    [InlineData("directory")]
    [InlineData("ambiguous")]
    public async Task FileMustStillExistUnambiguouslyInFreshParentListing(string scenario)
    {
        var pending = new Queue<Action>();
        var fresh = scenario switch
        {
            "directory" => new DirectoryListing([new("file.txt", true)]),
            "ambiguous" => new DirectoryListing([new("File.txt", false), new("FILE.txt", false)]),
            _ => new DirectoryListing([])
        };
        using var session = await PrepareTree(pending, fresh);
        var before = Snapshot(session.Right);
        using var navigation = session.TryBeginGoToPath()!;
        await navigation.SubmitAsync(@"D:\file.txt", error => error.Should().Be(PathNavigationError.NotFound));
        pending.Dequeue()();

        Snapshot(session.Right).Should().Be(before);
    }

    [Fact]
    public async Task FileInCurrentDirectory_UsesCurrentSortAndLatestViewportAndRefreshesAfterSuggestions()
    {
        var pending = new Queue<Action>();
        var reads = 0;
        using var session = new NavigationSession(Start, (_, _) =>
        {
            reads++;
            return new DirectoryListing([new("file.txt", false, SizeBytes: reads), new("folder", true),
                new("z", false, SizeBytes: 80), new("x", false, SizeBytes: 70), new("a", false, SizeBytes: 50)]);
        }, probe: (_, _) => new(PathTarget.File));
        session.Resize(20);
        await session.StartAsync(pending.Enqueue, () => { });
        pending.Dequeue()();
        await session.ExecuteAsync(SortBySize);
        pending.Dequeue()();
        using var navigation = session.TryBeginGoToPath()!;
        foreach (var text in new[] { "F", "fo", "fol" })
        {
            await navigation.SuggestAsync(text, TimeSpan.Zero, (_, names) => names.Should().Equal("folder"));
            pending.Dequeue()();
        }

        reads.Should().Be(2);
        var version = session.Active.UserNavigationVersion;
        await navigation.SubmitAsync("FILE.txt", error => error.Should().BeNull());
        session.Resize(3);
        pending.Dequeue()();

        reads.Should().Be(3);
        session.Active.SelectedEntry!.Value.Entry.Should().Be(new DirectoryEntry("file.txt", false, SizeBytes: 3));
        session.Active.Position().Should().Be(((int?)3, 2));
        session.Active.UserNavigationVersion.Should().Be(version + 1);
    }

    [Fact]
    public async Task DeniedParentRead_PreservesExpandedTreeAndReturnsAccessDenied()
    {
        var pending = new Queue<Action>();
        using var session = await PrepareTree(pending, DirectoryListing.Failure(DirectoryReadError.AccessDenied));
        using var navigation = session.TryBeginGoToPath()!;
        var before = Snapshot(session.Right);

        await navigation.SubmitAsync(@"D:\file.txt", error => error.Should().Be(PathNavigationError.AccessDenied));
        pending.Dequeue()();

        Snapshot(session.Right).Should().Be(before);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BlockedSuggestion_OnlyLatestEditRunsAndEnterDoesNotWait(bool submit)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var reads = new ConcurrentQueue<string>();
        var pending = new Queue<Action>();
        using var session = new NavigationSession(Start, (path, _) =>
        {
            if (path == Start)
                return new DirectoryListing([]);

            reads.Enqueue(path);
            if (path == @"\\slow\share")
            {
                started.SetResult();
                release.Wait(TimeSpan.FromSeconds(10));
            }

            return new DirectoryListing([new("Docs", true)]);
        }, probe: (_, _) => new(PathTarget.Directory));
        await session.StartAsync(pending.Enqueue, () => { });
        pending.Dequeue()();
        using var navigation = session.TryBeginGoToPath()!;
        var first = navigation.SuggestAsync(@"\\slow\share\a", TimeSpan.Zero, (_, _) => throw new InvalidOperationException());
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var stale = navigation.SuggestAsync(@"D:\stale\", TimeSpan.Zero, (_, _) => throw new InvalidOperationException());
            var latest = navigation.SuggestAsync(@"D:\latest\D", TimeSpan.Zero, (_, names) => names.Should().Equal("Docs"));
            await stale.WaitAsync(TimeSpan.FromSeconds(5));
            if (submit)
            {
                await navigation.SubmitAsync(@"D:\target", error => error.Should().BeNull()).WaitAsync(TimeSpan.FromSeconds(5));
                pending.Dequeue()();
                session.Active.Path.Should().Be(@"D:\target");
            }

            release.Set();
            await Task.WhenAll(first, latest);
            if (!submit)
                pending.Dequeue()();
            reads.Should().Equal(@"\\slow\share", submit ? @"D:\target" : @"D:\latest");
            pending.Should().BeEmpty();
        }
        finally
        {
            release.Set();
            await first;
        }
    }

    [Fact]
    public async Task UnexpectedReaderFailure_DoesNotLeaveRequestPending()
    {
        var pending = new Queue<Action>();
        using var session = new NavigationSession(Start, (path, _) =>
            path == Start ? new DirectoryListing([]) : throw new IOException(), probe: (_, _) => new(PathTarget.Directory));
        await session.StartAsync(pending.Enqueue, () => { });
        pending.Dequeue()();
        using var navigation = session.TryBeginGoToPath()!;

        await navigation.SubmitAsync("next", error => error.Should().Be(PathNavigationError.ReadFailed));
        pending.Dequeue()();

        session.Left.Path.Should().Be(Start);
    }

    [Fact]
    public async Task ClosingDuringRead_CancelsWithoutChangingPane()
    {
        var pending = new Queue<Action>();
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var session = new NavigationSession(Start, (path, token) =>
        {
            if (path != Start)
            {
                var cancelled = token.WaitHandle;
                started.SetResult(token);
                cancelled.WaitOne(TimeSpan.FromSeconds(5));
                token.ThrowIfCancellationRequested();
            }
            return new DirectoryListing([]);
        }, probe: (_, _) => new(PathTarget.Directory));
        await session.StartAsync(pending.Enqueue, () => { });
        pending.Dequeue()();
        var before = Snapshot(session.Left);
        using var navigation = session.TryBeginGoToPath()!;
        var task = navigation.SubmitAsync("next", _ => throw new InvalidOperationException());
        var token = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        navigation.Dispose();
        await task;

        token.IsCancellationRequested.Should().BeTrue();
        pending.Should().BeEmpty();
        Snapshot(session.Left).Should().Be(before);
    }

    [Fact]
    public async Task SuccessfulTransition_DoesNotCancelSharedInitialReadOrLetItOverwriteNewPath()
    {
        var pending = new Queue<Action>();
        using var session = new NavigationSession(Start, (_, _) => new DirectoryListing([new("first", false)]),
            probe: (_, _) => new(PathTarget.Directory));
        await session.StartAsync(pending.Enqueue, () => { });
        var initial = pending.Dequeue();
        using var navigation = session.TryBeginGoToPath()!;
        await navigation.SubmitAsync("next", error => error.Should().BeNull());
        pending.Dequeue()();
        initial();

        session.Left.Path.Should().Be(Start + @"\next");
        session.Right.Path.Should().Be(Start);
        session.Right.SelectedEntry!.Value.Entry.Name.Should().Be("first");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PendingRelativeNavigation_RejectsChangedPaneOrBasePath(bool rename)
    {
        var pending = new Queue<Action>();
        using var session = await PrepareTree(pending, new DirectoryListing([]));
        using var navigation = session.TryBeginGoToPath()!;
        await navigation.SubmitAsync("next", error => error.Should().Be(PathNavigationError.PaneChanged));
        var complete = pending.Dequeue();
        if (rename)
            await session.RefreshAfterOperationAsync(new OperationRefreshPlan([], RenamedPath: new PathRename(Start, @"D:\New")));
        else
            await session.ExecuteAsync(SwitchPane);
        complete();

        session.Right.Path.Should().Be(rename ? @"D:\New" : Start);
    }

    [Theory]
    [InlineData(PaneSide.Left)]
    [InlineData(PaneSide.Right)]
    public async Task SubmitDirectory_FileTargetReturnsNotADirectoryWithoutReadingParentOrChangingPanes(PaneSide side)
    {
        var pending = new Queue<Action>();
        var readPaths = new List<string>();
        using var session = new NavigationSession(Start, (path, _) =>
        {
            readPaths.Add(path);
            return new DirectoryListing([new("folder", true), new("file.txt", false)]);
        }, probe: (path, _) => path == @"D:\file.txt" ? new(PathTarget.File) : new(PathTarget.Directory));
        await session.StartAsync(pending.Enqueue, () => { });
        pending.Dequeue()();
        if (side == PaneSide.Right)
            await session.ExecuteAsync(SwitchPane);

        readPaths.Clear();
        var leftBefore = Snapshot(session.Left);
        var rightBefore = Snapshot(session.Right);
        using var navigation = session.TryBeginGoToPath()!;

        PathNavigationError? outcome = null;
        await navigation.SubmitDirectoryAsync(@"D:\file.txt", error => outcome = error);
        pending.Dequeue()();

        outcome.Should().Be(PathNavigationError.NotADirectory);
        readPaths.Should().BeEmpty();
        Snapshot(session.Left).Should().Be(leftBefore);
        Snapshot(session.Right).Should().Be(rightBefore);
    }

    [Theory]
    [InlineData("relative")]
    [InlineData(@"..\Docs")]
    [InlineData("\"D:\\Docs\"")]
    [InlineData("")]
    public async Task SubmitDirectory_RejectsRelativeQuotedOrEmptyPaths(string input)
    {
        var pending = new Queue<Action>();
        var reads = 0;
        using var session = new NavigationSession(Start, (_, _) =>
        {
            reads++;
            return new DirectoryListing([]);
        }, probe: (_, _) => new(PathTarget.Directory));
        await session.StartAsync(pending.Enqueue, () => { });
        pending.Dequeue()();
        reads = 0;
        using var navigation = session.TryBeginGoToPath()!;

        PathNavigationError? outcome = null;
        await navigation.SubmitDirectoryAsync(input, error => outcome = error);
        pending.Dequeue()();

        outcome.Should().Be(PathNavigationError.InvalidPath);
        reads.Should().Be(0);
    }

    [Fact]
    public async Task SubmitDirectory_PreservesDirectoryOnlyModeAcrossOperationRefreshAndLeavesOtherPaneUntouched()
    {
        using var posted = new BlockingCollection<Action>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var target = PathTarget.Directory;
        var parentReads = 0;
        using var session = new NavigationSession(Start, (path, _) =>
        {
            if (path == @"D:\")
                parentReads++;
            return new DirectoryListing([new("folder", true), new("file.txt", false)]);
        }, probe: (path, _) => path == @"D:\target" ? new(target) : new(PathTarget.Directory));
        await session.StartAsync(posted.Add, () => { });
        posted.Take(timeout.Token)();
        await session.ExecuteAsync(SwitchPane);
        await session.ExecuteAsync(MarkAll);
        session.AppendFilterText("f");
        var leftBefore = Snapshot(session.Left);

        using var navigation = session.TryBeginGoToPath()!;
        var results = new List<PathNavigationError?>();
        await navigation.SubmitDirectoryAsync(@"D:\target", results.Add);
        var apply = posted.Take(timeout.Token);

        // Folder gets replaced by a file before apply runs; recheck must keep directory-only mode and fail cleanly.
        target = PathTarget.File;
        await session.RefreshAfterOperationAsync(new OperationRefreshPlan([@"D:\target"]));
        apply();
        while (results.Count == 0 || posted.Count > 0)
            posted.Take(timeout.Token)();

        results.Should().ContainSingle().Which.Should().Be(PathNavigationError.NotADirectory);
        parentReads.Should().Be(0);
        session.Right.Path.Should().Be(Start);
        session.Right.IsFilterActive.Should().BeTrue();
        session.Right.MarkCount.Should().Be(2);
        Snapshot(session.Left).Should().Be(leftBefore);
    }

    [Fact]
    public async Task SubmitDirectory_OpensFolderClearsFilterAndMarksOnActivePaneOnly()
    {
        var pending = new Queue<Action>();
        using var session = new NavigationSession(Start, (path, _) => path switch
        {
            @"D:\Fav" => new DirectoryListing([new("inside.txt", false)]),
            _ => new DirectoryListing([new("alpha", true), new("beta.txt", false)])
        }, probe: (_, _) => new(PathTarget.Directory));
        session.Resize(5);
        await session.StartAsync(pending.Enqueue, () => { });
        pending.Dequeue()();
        await session.ExecuteAsync(MarkAll);
        session.AppendFilterText("a");
        var leftBefore = Snapshot(session.Left);

        await session.ExecuteAsync(SwitchPane);
        await session.ExecuteAsync(MarkAll);
        session.AppendFilterText("b");

        using var navigation = session.TryBeginGoToPath()!;
        await navigation.SubmitDirectoryAsync(@"D:\Fav", error => error.Should().BeNull());
        pending.Dequeue()();

        session.Right.Path.Should().Be(@"D:\Fav");
        session.Right.IsFilterActive.Should().BeFalse();
        session.Right.MarkCount.Should().Be(0);
        session.Right.SelectedEntry!.Value.Entry.Name.Should().Be("inside.txt");
        Snapshot(session.Left).Should().Be(leftBefore);
        session.Left.IsFilterActive.Should().BeTrue();
        session.Left.MarkCount.Should().Be(2);
    }

    [Fact]
    public async Task SubmitDirectory_ClosingCancelsAndIgnoresLateResponseWithoutChangingEitherPane()
    {
        var pending = new Queue<Action>();
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var session = new NavigationSession(Start, (path, token) =>
        {
            if (path == @"D:\Fav")
            {
                started.SetResult(token);
                token.WaitHandle.WaitOne(TimeSpan.FromSeconds(5));
                token.ThrowIfCancellationRequested();
            }
            return new DirectoryListing([new("item.txt", false)]);
        }, probe: (_, _) => new(PathTarget.Directory));
        await session.StartAsync(pending.Enqueue, () => { });
        pending.Dequeue()();
        var leftBefore = Snapshot(session.Left);
        var rightBefore = Snapshot(session.Right);

        using var navigation = session.TryBeginGoToPath()!;
        var task = navigation.SubmitDirectoryAsync(@"D:\Fav", _ => throw new InvalidOperationException());
        var token = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        navigation.Dispose();
        await task;

        token.IsCancellationRequested.Should().BeTrue();
        pending.Should().BeEmpty();
        Snapshot(session.Left).Should().Be(leftBefore);
        Snapshot(session.Right).Should().Be(rightBefore);
    }

    private static async Task<NavigationSession> PrepareTree(Queue<Action> pending, DirectoryListing destination)
    {
        var session = new NavigationSession(Start, (path, _) => path switch
        {
            Start => new DirectoryListing([new("branch", true)]),
            Start + @"\branch" => new DirectoryListing([new("a", false), new("b", false), new("c", false)]),
            _ => destination
        }, probe: (path, _) => path switch
        {
            @"D:\denied" => new(PathTarget.AccessDenied),
            @"D:\missing" => new(PathTarget.NotFound),
            @"D:\unreadable" => new(PathTarget.ReadFailed),
            @"D:\file.txt" => new(PathTarget.File),
            _ => new(PathTarget.Directory)
        });
        session.Resize(3);
        await session.StartAsync(pending.Enqueue, () => { });
        pending.Dequeue()();
        await session.ExecuteAsync(SwitchPane);
        await session.ExecuteAsync(Expand);
        pending.Dequeue()();
        await session.ExecuteAsync(End);
        session.Right.Top.Should().BePositive();
        session.Right.SelectedEntry!.Value.ParentPath.Should().Be(Start + @"\branch");
        return session;
    }

    private static object Snapshot(DirectoryPane pane) =>
        new { pane.Path, pane.VisibleListing, pane.SelectedEntry, pane.EntryCount, pane.Cursor, pane.Top, pane.ContentVersion, pane.UserNavigationVersion };
}
