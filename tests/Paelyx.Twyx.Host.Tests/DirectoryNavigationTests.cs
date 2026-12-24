using Paelyx.Twyx.Application.Navigation;
using Xunit;
using static Paelyx.Twyx.Application.Navigation.NavigationCommand;

namespace Paelyx.Twyx.Host.Tests;

public class DirectoryNavigationTests
{
    [Fact]
    public void InitialRead_SharesListingAndKeepsPaneSelectedWhileLoading()
    {
        var navigation = new DirectoryNavigation("root");
        var request = navigation.InitialRead;
        var listing = new DirectoryListing([new("folder", true)]);

        Assert.Same(navigation.Left, navigation.Active);
        Assert.Equal("root", request.Path);
        Assert.Null(navigation.Execute(Open, 5));
        navigation.Execute(SwitchPane, 5);
        request.Complete(listing);

        Assert.Same(navigation.Right, navigation.Active);
        Assert.Same(listing, navigation.Left.Listing);
        Assert.Same(listing, navigation.Right.Listing);
        Assert.Equal((0, 0), Position(navigation.Left));
        Assert.Equal((0, 0), Position(navigation.Right));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(DirectoryReadError.AccessDenied)]
    public void InitialRead_WithoutEntriesHasNoCursor(DirectoryReadError? error)
    {
        var navigation = new DirectoryNavigation("root");
        navigation.InitialRead.Complete(error is { } failure ? DirectoryListing.Failure(failure) : new DirectoryListing(default));

        navigation.Execute(End, 1);
        navigation.Execute(PageDown, 1);
        Assert.Null(navigation.Execute(Open, 1));

        Assert.Equal(error, navigation.Active.ReadError);
        Assert.Null(navigation.Active.LoadingPath);
        Assert.Null(navigation.Active.Cursor);
        Assert.Null(navigation.Active.SelectedEntry);
        Assert.Equal(0, navigation.Active.Top);
    }

    [Fact]
    public void SelectedEntry_ResolvesSameNameAgainstEachPanesDirectory()
    {
        var navigation = Prepare(new Builder().WithDirectories(2));
        navigation.Execute(Down, 1);
        var selected = navigation.Active.SelectedEntry!.Value;
        var read = navigation.Execute(Open, 1)!;

        Assert.Equal(Path.Combine("root", "dir1"), selected.FullPath);
        Assert.Equal(selected.FullPath, read.Path);
        Assert.Null(navigation.Active.SelectedEntry);

        read.Complete(new DirectoryListing([new("dir0", false)]));
        var file = navigation.Active.SelectedEntry!.Value;
        Assert.Equal(Path.Combine("root", "dir1", "dir0"), file.FullPath);
        Assert.False(file.Entry.IsDirectory);
        Assert.Null(navigation.Execute(Open, 1));

        navigation.Execute(SwitchPane, 1);
        Assert.Equal(Path.Combine("root", "dir0"), navigation.Active.SelectedEntry!.Value.FullPath);
        Assert.Equal(selected.FullPath, file.ParentPath);
    }

    [Fact]
    public void Open_LateResultFromFailedAttemptDoesNotReplaceRetryForSamePath()
    {
        var navigation = Prepare(new Builder().WithDirectories(1));
        var first = navigation.Execute(Open, 1)!;
        first.Complete(DirectoryListing.Failure(DirectoryReadError.AccessDenied));
        var retry = navigation.Execute(Open, 1)!;

        first.Complete(new DirectoryListing([new("stale", false)]));

        Assert.Equal(retry.Path, navigation.Active.LoadingPath);
        Assert.Equal("root", navigation.Active.Path);
        var listing = new DirectoryListing([new("current", false)]);
        retry.Complete(listing);
        Assert.Same(listing, navigation.Active.Listing);
    }

    [Fact]
    public async Task LoadAsync_DisposeCancelsInFlightReadAndIgnoresLaterLoads()
    {
        var navigation = new DirectoryNavigation("root");
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        var pending = new Queue<Action>();
        var reads = 0;
        using var loader = new DirectoryLoader((_, token) =>
        {
            reads++;
            started.SetResult(token);
            resume.Wait(TimeSpan.FromSeconds(5));
            token.ThrowIfCancellationRequested();
            return new DirectoryListing([]);
        }, pending.Enqueue, () => { });

        var loading = loader.LoadAsync(navigation.InitialRead);
        var token = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        loader.Dispose();
        loader.Dispose();
        resume.Set();
        await loading;
        await loader.LoadAsync(navigation.InitialRead);

        Assert.True(token.IsCancellationRequested);
        Assert.Equal(1, reads);
        Assert.Empty(pending);
        Assert.Null(navigation.Left.Listing);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LoadAsync_UnexpectedFailureReleasesPaneAndAllowsRetry(bool unrelatedCancellation)
    {
        var navigation = Prepare(new Builder().WithDirectories(1));
        var request = navigation.Execute(Open, 1)!;
        var pending = new Queue<Action>();
        var redraws = 0;
        using var loader = new DirectoryLoader((_, _) =>
        {
            if (unrelatedCancellation)
                throw new OperationCanceledException();
            throw new InvalidOperationException();
        }, pending.Enqueue, () => redraws++);

        await loader.LoadAsync(request);
        Assert.Equal(request.Path, navigation.Active.LoadingPath);
        Assert.Single(pending).Invoke();

        Assert.Equal(1, redraws);
        Assert.Null(navigation.Active.LoadingPath);
        Assert.Equal(DirectoryReadError.ReadFailed, navigation.Active.OpenError);
        Assert.Equal(request.Path, navigation.Execute(Open, 1)!.Path);
    }

    [Fact]
    public async Task ExecuteAsync_RedrawsOnlyWhenTheVisibleStateChanges()
    {
        var pending = new Queue<Action>();
        var redraws = 0;
        using var session = new NavigationSession("root", (path, _) => path == "root"
            ? new DirectoryListing([new("file", false), new("folder", true)])
            : DirectoryListing.Failure(DirectoryReadError.AccessDenied));
        session.Resize(1);
        await session.StartAsync(pending.Enqueue, () => redraws++);
        await session.ExecuteAsync(Down);
        Assert.Equal(0, redraws);
        pending.Dequeue()();
        await session.ExecuteAsync(Up);
        await session.ExecuteAsync(Open);
        Assert.Equal(1, redraws);
        await session.ExecuteAsync(Down);
        await session.ExecuteAsync(Down);
        Assert.Equal(2, redraws);
        await session.ExecuteAsync(Open);
        Assert.Equal(3, redraws);
        pending.Dequeue()();
        Assert.Equal(4, redraws);
        await session.ExecuteAsync(Down);
        Assert.Null(session.Active.OpenError);
        Assert.Equal(5, redraws);
        await session.ExecuteAsync(SwitchPane);
        Assert.Equal(6, redraws);
    }

    [Fact]
    public async Task Parent_UsesLatestViewportWhenResultArrives()
    {
        var pending = new Queue<Action>();
        using var session = new NavigationSession(@"C:\child", (_, _) =>
            new DirectoryListing([new("first", false), new("child", true)]));
        session.Resize(5);
        await session.StartAsync(pending.Enqueue, () => { });
        pending.Dequeue()();

        await session.ExecuteAsync(Parent);
        session.Resize(1);
        pending.Dequeue()();

        Assert.Equal((1, 1), Position(session.Active));
    }

    [Fact]
    public async Task LoadAsync_AppliesReaderResultOnlyWhenDispatchedToOriginalPane()
    {
        var navigation = Prepare(new Builder().WithDirectories(1));
        var request = navigation.Execute(Open, 1)!;
        var listing = new DirectoryListing([new("file", false)]);
        var pending = new Queue<Action>();
        var redraws = 0;
        string? requestedPath = null;
        CancellationToken readToken = default;
        using var loader = new DirectoryLoader((path, token) =>
        {
            requestedPath = path;
            readToken = token;
            return listing;
        }, pending.Enqueue, () => redraws++);

        await loader.LoadAsync(request);
        Assert.Equal(request.Path, requestedPath);
        Assert.True(readToken.CanBeCanceled);
        navigation.Execute(SwitchPane, 1);
        Assert.Equal(request.Path, navigation.Left.LoadingPath);
        Assert.Equal(0, redraws);

        Assert.Single(pending).Invoke();
        Assert.Same(listing, navigation.Left.Listing);
        Assert.Same(navigation.Right, navigation.Active);
        Assert.Equal("root", navigation.Right.Path);
        Assert.Equal(1, redraws);
    }

    [Theory]
    [InlineData(5, 0, 0, 0)]
    [InlineData(5, 1, 5, 5)]
    [InlineData(5, 2, 10, 7)]
    [InlineData(5, 3, 11, 7)]
    [InlineData(1, 1, 1, 1)]
    [InlineData(20, 1, 11, 0)]
    [InlineData(0, 1, 0, 0)]
    public void PageDown_MovesByViewportAndClampsLastPage(int rows, int pages, int cursor, int top)
    {
        var data = new Builder().WithDirectories(12).WithExpectedPosition(cursor, top);
        var navigation = Prepare(data);

        for (var i = 0; i < pages; i++)
            navigation.Execute(PageDown, rows);

        Assert.Equal(data.Expected, Position(navigation.Active));
    }

    [Fact]
    public void PageCommands_PreserveScreenRowUntilPartialPage()
    {
        var navigation = Prepare(new Builder().WithDirectories(12));
        navigation.Execute(Down, 5);
        navigation.Execute(Down, 5);

        navigation.Execute(PageDown, 5);
        Assert.Equal((7, 5), Position(navigation.Active));
        navigation.Execute(PageDown, 5);
        Assert.Equal((11, 7), Position(navigation.Active));
        navigation.Execute(PageUp, 5);
        Assert.Equal((6, 2), Position(navigation.Active));
        navigation.Execute(PageUp, 5);
        Assert.Equal((1, 0), Position(navigation.Active));
        navigation.Execute(PageUp, 5);
        Assert.Equal((0, 0), Position(navigation.Active));
    }

    [Fact]
    public void Arrows_StopAtEndsAndScrollOnlyWhenNecessary()
    {
        var navigation = Prepare(new Builder().WithDirectories(4));
        navigation.Execute(End, 2);
        navigation.Execute(Down, 2);
        Assert.Equal((3, 2), Position(navigation.Active));
        navigation.Execute(Up, 2);
        Assert.Equal((2, 2), Position(navigation.Active));
        navigation.Execute(Up, 2);
        Assert.Equal((1, 1), Position(navigation.Active));
        navigation.Execute(Home, 2);
        navigation.Execute(Up, 2);
        Assert.Equal((0, 0), Position(navigation.Active));
        navigation.Execute(Down, 1);
        Assert.Equal((1, 1), Position(navigation.Active));
    }

    [Fact]
    public void Resize_RepositionsBothPanesWithoutLosingTheirCursors()
    {
        var navigation = Prepare(new Builder().WithDirectories(12));
        navigation.Execute(End, 5);
        navigation.Execute(SwitchPane, 5);
        navigation.Execute(Down, 5);
        navigation.Execute(SwitchPane, 5);
        Assert.Equal((11, 7), Position(navigation.Active));

        navigation.Resize(0);
        Assert.Equal((11, 7), Position(navigation.Left));
        navigation.Resize(1);
        Assert.Equal((11, 11), Position(navigation.Left));
        Assert.Equal((1, 1), Position(navigation.Right));
        navigation.Resize(8);
        Assert.Equal((11, 4), Position(navigation.Left));
        Assert.Equal((1, 1), Position(navigation.Right));
    }

    [Fact]
    public void Open_ConcurrentReadsCompleteInReverseOrderOnTheirOriginalPanes()
    {
        var navigation = Prepare(new Builder().WithDirectories(3));
        var left = navigation.Execute(Open, 1)!;
        navigation.Execute(Down, 1);
        Assert.Null(navigation.Execute(Open, 1));
        Assert.Null(navigation.Left.Cursor);
        navigation.Execute(SwitchPane, 1);
        navigation.Execute(End, 1);
        var right = navigation.Execute(Open, 1)!;
        navigation.Execute(SwitchPane, 1);
        Assert.Equal(Path.Combine("root", "dir0"), left.Path);
        Assert.Equal(Path.Combine("root", "dir2"), right.Path);

        var rightListing = new DirectoryListing([new("file", false)]);
        right.Complete(rightListing);
        Assert.Same(navigation.Left, navigation.Active);
        Assert.Equal(left.Path, navigation.Left.LoadingPath);
        Assert.Equal("root", navigation.Left.Path);
        Assert.Equal(right.Path, navigation.Right.Path);
        Assert.Same(rightListing, navigation.Right.Listing);
        Assert.Equal((0, 0), Position(navigation.Right));

        navigation.Execute(SwitchPane, 1);
        left.Complete(new DirectoryListing([]));
        Assert.Same(navigation.Right, navigation.Active);
        Assert.Equal(left.Path, navigation.Left.Path);
        Assert.Null(navigation.Left.Cursor);
        Assert.Empty(navigation.Left.Listing!.Entries);
        Assert.Same(rightListing, navigation.Right.Listing);
        Assert.Null(navigation.Execute(Open, 1));
        Assert.Null(navigation.Right.LoadingPath);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Open_HidesPreviousRowsUntilTheReadCompletes(bool success)
    {
        var navigation = Prepare(new Builder().WithDirectories(3));
        navigation.Execute(End, 1);
        var pane = navigation.Active;
        var selected = pane.SelectedEntry;
        var request = navigation.Execute(Open, 1)!;

        Assert.Equal(0, pane.EntryCount);
        Assert.Throws<ArgumentOutOfRangeException>(() => pane.EntryAt(0));
        Assert.Null(pane.SelectedEntry);
        Assert.Null(pane.Cursor);
        Assert.Equal(0, pane.Top);
        Assert.Equal(3, navigation.Right.EntryCount);

        request.Complete(success
            ? new DirectoryListing([new("file", false)])
            : DirectoryListing.Failure(DirectoryReadError.AccessDenied));

        Assert.Equal(success ? 1 : 3, pane.EntryCount);
        Assert.Equal(success ? (0, 0) : (2, 2), Position(pane));
        Assert.Equal(success ? new PaneEntry(request.Path, new("file", false)) : selected, pane.SelectedEntry);
    }

    [Theory]
    [InlineData(DirectoryReadError.AccessDenied)]
    [InlineData(DirectoryReadError.ReadFailed)]
    public void Open_FailurePreservesSelectionAndAllowsRetry(DirectoryReadError error)
    {
        var navigation = Prepare(new Builder().WithDirectories(3));
        var pane = navigation.Left;
        var listing = pane.Listing;
        navigation.Execute(End, 1);
        var request = navigation.Execute(Open, 1)!;

        request.Complete(DirectoryListing.Failure(error));
        navigation.Execute(SwitchPane, 1);
        navigation.Execute(Down, 1);
        Assert.Equal(error, pane.OpenError);
        Assert.Equal("root", pane.Path);
        Assert.Same(listing, pane.Listing);
        Assert.Equal((2, 2), Position(pane));

        navigation.Execute(SwitchPane, 1);
        var retry = navigation.Execute(Open, 1)!;
        Assert.Null(pane.OpenError);
        Assert.Equal(request.Path, retry.Path);
        retry.Complete(new DirectoryListing([new("file", false)]));
        Assert.Equal(request.Path, pane.Path);
        Assert.Equal((0, 0), Position(pane));
    }

    [Theory]
    [InlineData(@"C:\")]
    [InlineData(@"\\server\share\")]
    public void Parent_AtRootDoesNotStartRead(string root)
    {
        var navigation = new DirectoryNavigation(root);
        navigation.InitialRead.Complete(new DirectoryListing([new("folder", true)]));

        Assert.Null(navigation.Execute(Parent, 1));
        Assert.Null(navigation.Active.LoadingPath);
        Assert.Equal(root, navigation.Active.Path);
        Assert.Equal((0, 0), Position(navigation.Active));
    }

    [Fact]
    public void Parent_SelectsChildInOriginalPaneEvenAfterSwitch()
    {
        var navigation = new DirectoryNavigation(@"C:\Work\Child\");
        Assert.Null(navigation.Execute(Parent, 1));
        navigation.InitialRead.Complete(DirectoryListing.Failure(DirectoryReadError.AccessDenied));

        var request = navigation.Execute(Parent, 1)!;
        Assert.Equal(@"C:\Work", request.Path);
        Assert.Null(navigation.Execute(Parent, 1));
        navigation.Execute(SwitchPane, 1);
        request.Complete(new DirectoryListing([new("other", true), new("child", true)]));

        Assert.Same(navigation.Right, navigation.Active);
        Assert.Equal(@"C:\Work\Child\", navigation.Right.Path);
        Assert.Equal(request.Path, navigation.Left.Path);
        Assert.Equal((1, 1), Position(navigation.Left));
    }

    [Fact]
    public void Parent_FailedReadPreservesPositionAndRetryHandlesMissingChild()
    {
        var navigation = new DirectoryNavigation(@"C:\Child");
        var listing = new DirectoryListing([new("first", false), new("second", false)]);
        navigation.InitialRead.Complete(listing);
        navigation.Execute(End, 1);

        navigation.Execute(Parent, 1)!.Complete(DirectoryListing.Failure(DirectoryReadError.AccessDenied));
        Assert.Equal(DirectoryReadError.AccessDenied, navigation.Active.OpenError);
        Assert.Equal(@"C:\Child", navigation.Active.Path);
        Assert.Same(listing, navigation.Active.Listing);
        Assert.Equal((1, 1), Position(navigation.Active));

        navigation.Execute(Parent, 1)!.Complete(new DirectoryListing([new("other", true), new("Child", false)]));
        Assert.Null(navigation.Active.OpenError);
        Assert.Equal(@"C:\", navigation.Active.Path);
        Assert.Equal((0, 0), Position(navigation.Active));
    }

    private static (int? Cursor, int Top) Position(DirectoryPane pane) => (pane.Cursor, pane.Top);

    private static DirectoryNavigation Prepare(Builder data)
    {
        var navigation = new DirectoryNavigation("root");
        navigation.InitialRead.Complete(new DirectoryListing([.. data.Entries]));
        return navigation;
    }

    private sealed class Builder
    {
        public List<DirectoryEntry> Entries { get; } = [];
        public (int? Cursor, int Top) Expected { get; private set; }

        public Builder WithDirectories(int count)
        {
            for (var i = 0; i < count; i++)
                Entries.Add(new DirectoryEntry($"dir{i}", true));
            return this;
        }

        public Builder WithExpectedPosition(int cursor, int top)
        {
            Expected = (cursor, top);
            return this;
        }
    }
}
