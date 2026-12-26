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

    [Theory]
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
        using var navigation = session.BeginGoToPath();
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
        using var navigation = session.BeginGoToPath();
        await navigation.SubmitAsync(input, error => error.Should().Be(expected));
        pending.Dequeue()();

        Snapshot(session.Right).Should().Be(before);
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
        using var navigation = session.BeginGoToPath();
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
        }, probe: (_, _) => PathTarget.File);
        session.Resize(20);
        await session.StartAsync(pending.Enqueue, () => { });
        pending.Dequeue()();
        await session.ExecuteAsync(SortBySize);
        pending.Dequeue()();
        using var navigation = session.BeginGoToPath();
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
    public async Task UnexpectedReaderFailure_DoesNotLeaveRequestPending()
    {
        var pending = new Queue<Action>();
        using var session = new NavigationSession(Start, (path, _) =>
            path == Start ? new DirectoryListing([]) : throw new IOException(), probe: (_, _) => PathTarget.Directory);
        await session.StartAsync(pending.Enqueue, () => { });
        pending.Dequeue()();
        using var navigation = session.BeginGoToPath();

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
        }, probe: (_, _) => PathTarget.Directory);
        await session.StartAsync(pending.Enqueue, () => { });
        pending.Dequeue()();
        var before = Snapshot(session.Left);
        using var navigation = session.BeginGoToPath();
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
            probe: (_, _) => PathTarget.Directory);
        await session.StartAsync(pending.Enqueue, () => { });
        var initial = pending.Dequeue();
        using var navigation = session.BeginGoToPath();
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
        using var navigation = session.BeginGoToPath();
        await navigation.SubmitAsync("next", error => error.Should().Be(PathNavigationError.PaneChanged));
        var complete = pending.Dequeue();
        if (rename)
            await session.RefreshAfterOperationAsync(new OperationRefreshPlan([], RenamedPath: new PathRename(Start, @"D:\New")));
        else
            await session.ExecuteAsync(SwitchPane);
        complete();

        session.Right.Path.Should().Be(rename ? @"D:\New" : Start);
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
            @"D:\denied" => PathTarget.AccessDenied,
            @"D:\missing" => PathTarget.NotFound,
            @"D:\unreadable" => PathTarget.ReadFailed,
            @"D:\file.txt" => PathTarget.File,
            _ => PathTarget.Directory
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
