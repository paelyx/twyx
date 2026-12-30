using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Navigation.Loading;
using Paelyx.Twyx.Host.Tests.Infrastructure;
using Xunit;
using static Paelyx.Twyx.Application.Navigation.NavigationCommand;

namespace Paelyx.Twyx.Host.Tests.Application.Navigation;

public class DirectoryNavigationTests
{
    [Fact]
    public void InitialRead_SharesListingAndKeepsPaneSelectedWhileLoading()
    {
        var data = new Builder().WithPendingInitialRead();
        var navigation = Prepare(data);
        var request = navigation.InitialRead;
        var listing = new DirectoryListing([new("folder", true)]);

        navigation.Active.Should().BeSameAs(navigation.Left);
        request.Path.Should().Be(data.Root);
        navigation.Execute(Open, 5).ReadRequest.Should().BeNull();
        navigation.Execute(SwitchPane, 5);
        request.Complete(listing);

        navigation.Active.Should().BeSameAs(navigation.Right);
        navigation.Left.Listing.Should().BeSameAs(listing);
        navigation.Right.Listing.Should().BeSameAs(listing);
        navigation.Left.Position().Should().Be((0, 0));
        navigation.Right.Position().Should().Be((0, 0));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(DirectoryReadError.AccessDenied)]
    public void InitialRead_WithoutEntriesHasNoCursor(DirectoryReadError? error)
    {
        var data = new Builder();
        if (error is { } failure)
            data.WithInitialError(failure);
        var navigation = Prepare(data);

        navigation.Execute(End, 1);
        navigation.Execute(PageDown, 1);
        navigation.Execute(Open, 1).ReadRequest.Should().BeNull();

        navigation.Active.ReadError.Should().Be(error);
        navigation.Active.LoadingPath.Should().BeNull();
        navigation.Active.Cursor.Should().BeNull();
        navigation.Active.SelectedEntry.Should().BeNull();
        navigation.Active.Top.Should().Be(0);
    }

    [Fact]
    public void SelectedEntry_ResolvesSameNameAgainstEachPanesDirectory()
    {
        var data = new Builder().WithDirectories(2);
        var navigation = Prepare(data);
        navigation.Execute(Down, 1);
        var selected = navigation.Active.SelectedEntry!.Value;
        var read = navigation.Execute(Open, 1).ReadRequest!;

        selected.FullPath.Should().Be(Path.Combine("root", "dir1"));
        read.Path.Should().Be(selected.FullPath);
        navigation.Active.SelectedEntry.Should().BeNull();

        read.Complete(new DirectoryListing([new("dir0", false)]));
        var file = navigation.Active.SelectedEntry!.Value;
        file.FullPath.Should().Be(Path.Combine("root", "dir1", "dir0"));
        file.Entry.IsDirectory.Should().BeFalse();
        navigation.Execute(Open, 1).ReadRequest.Should().BeNull();

        navigation.Execute(SwitchPane, 1);
        navigation.Active.SelectedEntry!.Value.FullPath.Should().Be(Path.Combine("root", "dir0"));
        file.ParentPath.Should().Be(selected.FullPath);
    }

    [Fact]
    public void Open_LateResultFromFailedAttemptDoesNotReplaceRetryForSamePath()
    {
        var data = new Builder().WithDirectories(1);
        var navigation = Prepare(data);
        var first = navigation.Execute(Open, 1).ReadRequest!;
        first.Complete(DirectoryListing.Failure(DirectoryReadError.AccessDenied));
        var retry = navigation.Execute(Open, 1).ReadRequest!;

        first.Complete(new DirectoryListing([new("stale", false)]));

        navigation.Active.LoadingPath.Should().Be(retry.Path);
        navigation.Active.Path.Should().Be("root");
        var listing = new DirectoryListing([new("current", false)]);
        retry.Complete(listing);
        navigation.Active.Listing.Should().BeSameAs(listing);
    }

    [Fact]
    public async Task LoadAsync_DisposeCancelsInFlightReadAndIgnoresLaterLoads()
    {
        var data = new Builder().WithPendingInitialRead();
        var navigation = Prepare(data);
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

        token.IsCancellationRequested.Should().BeTrue();
        reads.Should().Be(1);
        pending.Should().BeEmpty();
        navigation.Left.Listing.Should().BeNull();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LoadAsync_UnexpectedFailureReleasesPaneAndAllowsRetry(bool unrelatedCancellation)
    {
        var data = new Builder().WithDirectories(1);
        var navigation = Prepare(data);
        var request = navigation.Execute(Open, 1).ReadRequest!;
        var pending = new Queue<Action>();
        var redraws = 0;
        using var loader = new DirectoryLoader((_, _) =>
        {
            if (unrelatedCancellation)
                throw new OperationCanceledException();
            throw new InvalidOperationException();
        }, pending.Enqueue, () => redraws++);

        await loader.LoadAsync(request);
        navigation.Active.LoadingPath.Should().Be(request.Path);
        pending.Should().ContainSingle().Which.Invoke();

        redraws.Should().Be(1);
        navigation.Active.LoadingPath.Should().BeNull();
        navigation.Active.OpenError.Should().Be(DirectoryReadError.ReadFailed);
        navigation.Execute(Open, 1).ReadRequest!.Path.Should().Be(request.Path);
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
        redraws.Should().Be(0);
        pending.Dequeue()();
        await session.ExecuteAsync(Up);
        redraws.Should().Be(1);
        await session.ExecuteAsync(Down);
        await session.ExecuteAsync(Down);
        await session.ExecuteAsync(Open);
        redraws.Should().Be(2);
        await session.ExecuteAsync(Up);
        redraws.Should().Be(3);
        await session.ExecuteAsync(Open);
        redraws.Should().Be(4);
        pending.Dequeue()();
        redraws.Should().Be(5);
        await session.ExecuteAsync(Down);
        session.Active.OpenError.Should().BeNull();
        redraws.Should().Be(6);
        await session.ExecuteAsync(SwitchPane);
        redraws.Should().Be(7);
    }

    [Fact]
    public async Task Parent_UsesLatestViewportWhenResultArrives()
    {
        var data = new Builder().WithExpectedPosition(1, 1);
        var pending = new Queue<Action>();
        using var session = new NavigationSession(@"C:\child", (_, _) =>
            new DirectoryListing([new("alpha", true), new("child", true)]));
        session.Resize(5);
        await session.StartAsync(pending.Enqueue, () => { });
        pending.Dequeue()();

        await session.ExecuteAsync(Parent);
        session.Resize(1);
        pending.Dequeue()();

        session.Active.Position().Should().Be(data.Expected);
    }

    [Fact]
    public async Task LoadAsync_AppliesReaderResultOnlyWhenDispatchedToOriginalPane()
    {
        var data = new Builder().WithDirectories(1);
        var navigation = Prepare(data);
        var request = navigation.Execute(Open, 1).ReadRequest!;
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
        requestedPath.Should().Be(request.Path);
        readToken.CanBeCanceled.Should().BeTrue();
        navigation.Execute(SwitchPane, 1);
        navigation.Left.LoadingPath.Should().Be(request.Path);
        redraws.Should().Be(0);

        pending.Should().ContainSingle().Which.Invoke();
        navigation.Left.Listing.Should().BeSameAs(listing);
        navigation.Active.Should().BeSameAs(navigation.Right);
        navigation.Right.Path.Should().Be("root");
        redraws.Should().Be(1);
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

        navigation.Active.Position().Should().Be(data.Expected);
    }

    [Fact]
    public void PageCommands_PreserveScreenRowUntilPartialPage()
    {
        var navigation = Prepare(new Builder().WithDirectories(12));
        navigation.Execute(Down, 5);
        navigation.Execute(Down, 5);

        navigation.Execute(PageDown, 5);
        navigation.Active.Position().Should().Be((7, 5));
        navigation.Execute(PageDown, 5);
        navigation.Active.Position().Should().Be((11, 7));
        navigation.Execute(PageUp, 5);
        navigation.Active.Position().Should().Be((6, 2));
        navigation.Execute(PageUp, 5);
        navigation.Active.Position().Should().Be((1, 0));
        navigation.Execute(PageUp, 5);
        navigation.Active.Position().Should().Be((0, 0));
    }

    [Fact]
    public void Arrows_StopAtEndsAndScrollOnlyWhenNecessary()
    {
        var navigation = Prepare(new Builder().WithDirectories(4));
        navigation.Execute(End, 2);
        navigation.Execute(Down, 2);
        navigation.Active.Position().Should().Be((3, 2));
        navigation.Execute(Up, 2);
        navigation.Active.Position().Should().Be((2, 2));
        navigation.Execute(Up, 2);
        navigation.Active.Position().Should().Be((1, 1));
        navigation.Execute(Home, 2);
        navigation.Execute(Up, 2);
        navigation.Active.Position().Should().Be((0, 0));
        navigation.Execute(Down, 1);
        navigation.Active.Position().Should().Be((1, 1));
    }

    [Fact]
    public void Resize_RepositionsBothPanesWithoutLosingTheirCursors()
    {
        var navigation = Prepare(new Builder().WithDirectories(12));
        navigation.Execute(End, 5);
        navigation.Execute(SwitchPane, 5);
        navigation.Execute(Down, 5);
        navigation.Execute(SwitchPane, 5);
        navigation.Active.Position().Should().Be((11, 7));

        navigation.Resize(0, 0);
        navigation.Left.Position().Should().Be((11, 7));
        navigation.Resize(1, 1);
        navigation.Left.Position().Should().Be((11, 11));
        navigation.Right.Position().Should().Be((1, 1));
        navigation.Resize(8, 8);
        navigation.Left.Position().Should().Be((11, 4));
        navigation.Right.Position().Should().Be((1, 1));
    }

    [Fact]
    public void Open_ConcurrentReadsCompleteInReverseOrderOnTheirOriginalPanes()
    {
        var navigation = Prepare(new Builder().WithDirectories(3));
        var left = navigation.Execute(Open, 1).ReadRequest!;
        navigation.Execute(Down, 1);
        navigation.Execute(Open, 1).ReadRequest.Should().BeNull();
        navigation.Left.Cursor.Should().BeNull();
        navigation.Execute(SwitchPane, 1);
        navigation.Execute(End, 1);
        var right = navigation.Execute(Open, 1).ReadRequest!;
        navigation.Execute(SwitchPane, 1);
        left.Path.Should().Be(Path.Combine("root", "dir0"));
        right.Path.Should().Be(Path.Combine("root", "dir2"));

        var rightListing = new DirectoryListing([new("file", false)]);
        right.Complete(rightListing);
        navigation.Active.Should().BeSameAs(navigation.Left);
        navigation.Left.LoadingPath.Should().Be(left.Path);
        navigation.Left.Path.Should().Be("root");
        navigation.Right.Path.Should().Be(right.Path);
        navigation.Right.Listing.Should().BeSameAs(rightListing);
        navigation.Right.Position().Should().Be((0, 0));

        navigation.Execute(SwitchPane, 1);
        left.Complete(new DirectoryListing([]));
        navigation.Active.Should().BeSameAs(navigation.Right);
        navigation.Left.Path.Should().Be(left.Path);
        navigation.Left.Cursor.Should().BeNull();
        navigation.Left.Listing!.Entries.Should().BeEmpty();
        navigation.Right.Listing.Should().BeSameAs(rightListing);
        navigation.Execute(Open, 1).ReadRequest.Should().BeNull();
        navigation.Right.LoadingPath.Should().BeNull();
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
        var request = navigation.Execute(Open, 1).ReadRequest!;

        pane.EntryCount.Should().Be(0);
        FluentActions.Invoking(() => pane.EntryAt(0)).Should().Throw<ArgumentOutOfRangeException>();
        pane.SelectedEntry.Should().BeNull();
        pane.Cursor.Should().BeNull();
        pane.Top.Should().Be(0);
        navigation.Right.EntryCount.Should().Be(3);

        request.Complete(success
            ? new DirectoryListing([new("file", false)])
            : DirectoryListing.Failure(DirectoryReadError.AccessDenied));

        pane.EntryCount.Should().Be(success ? 1 : 3);
        pane.Position().Should().Be(success ? (0, 0) : (2, 2));
        pane.SelectedEntry.Should().Be(success ? new PaneEntry(request.Path, new("file", false)) : selected);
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
        var request = navigation.Execute(Open, 1).ReadRequest!;

        request.Complete(DirectoryListing.Failure(error));
        navigation.Execute(SwitchPane, 1);
        navigation.Execute(Down, 1);
        pane.OpenError.Should().Be(error);
        pane.Path.Should().Be("root");
        pane.Listing.Should().BeSameAs(listing);
        pane.Position().Should().Be((2, 2));

        navigation.Execute(SwitchPane, 1);
        var retry = navigation.Execute(Open, 1).ReadRequest!;
        pane.OpenError.Should().BeNull();
        retry.Path.Should().Be(request.Path);
        retry.Complete(new DirectoryListing([new("file", false)]));
        pane.Path.Should().Be(request.Path);
        pane.Position().Should().Be((0, 0));
    }

    [Theory]
    [InlineData(@"C:\")]
    [InlineData(@"\\server\share\")]
    public void Parent_AtRootDoesNotStartRead(string root)
    {
        var data = new Builder()
            .WithRoot(root)
            .WithEntries(new DirectoryEntry("folder", true))
            .WithExpectedPosition(0, 0);
        var navigation = Prepare(data);

        navigation.Execute(Parent, 1).ReadRequest.Should().BeNull();
        navigation.Active.LoadingPath.Should().BeNull();
        navigation.Active.Path.Should().Be(root);
        navigation.Active.Position().Should().Be(data.Expected);
    }

    [Fact]
    public void Parent_SelectsChildInOriginalPaneEvenAfterSwitch()
    {
        var data = new Builder()
            .WithRoot(@"C:\Work\Child\")
            .WithPendingInitialRead();
        var navigation = Prepare(data);
        navigation.Execute(Parent, 1).ReadRequest.Should().BeNull();
        navigation.InitialRead.Complete(DirectoryListing.Failure(DirectoryReadError.AccessDenied));

        var request = navigation.Execute(Parent, 1).ReadRequest!;
        request.Path.Should().Be(@"C:\Work");
        navigation.Execute(Parent, 1).ReadRequest.Should().BeNull();
        navigation.Execute(SwitchPane, 1);
        request.Complete(new DirectoryListing([new("alpha", true), new("child", true)]));

        navigation.Active.Should().BeSameAs(navigation.Right);
        navigation.Right.Path.Should().Be(@"C:\Work\Child\");
        navigation.Left.Path.Should().Be(request.Path);
        navigation.Left.Position().Should().Be((1, 1));
    }

    [Fact]
    public void Parent_FailedReadPreservesPositionAndRetryHandlesMissingChild()
    {
        var data = new Builder()
            .WithRoot(@"C:\Child")
            .WithEntries(new DirectoryEntry("first", false), new DirectoryEntry("second", false));
        var navigation = Prepare(data);
        var listing = navigation.Active.Listing;
        navigation.Execute(End, 1);

        navigation.Execute(Parent, 1).ReadRequest!.Complete(DirectoryListing.Failure(DirectoryReadError.AccessDenied));
        navigation.Active.OpenError.Should().Be(DirectoryReadError.AccessDenied);
        navigation.Active.Path.Should().Be(@"C:\Child");
        navigation.Active.Listing.Should().BeSameAs(listing);
        navigation.Active.Position().Should().Be((1, 1));

        navigation.Execute(Parent, 1).ReadRequest!.Complete(new DirectoryListing([new("other", true), new("Child", false)]));
        navigation.Active.OpenError.Should().BeNull();
        navigation.Active.Path.Should().Be(@"C:\");
        navigation.Active.Position().Should().Be((0, 0));
    }

    [Fact]
    public void Parent_DisappearedChildSucceedsAndSelectsFirstEntry()
    {
        var data = new Builder()
            .WithRoot(@"C:\Work\Removed")
            .WithEntries(new DirectoryEntry("inside.txt", false));
        var navigation = Prepare(data);

        navigation.Execute(Parent, 5).ReadRequest!.Complete(new DirectoryListing([new("alpha", true), new("beta", true)]));

        navigation.Active.OpenError.Should().BeNull();
        navigation.Active.Path.Should().Be(@"C:\Work");
        navigation.Active.Position().Should().Be((0, 0));
        navigation.Active.SelectedEntry!.Value.Entry.Name.Should().Be("alpha");
    }

    [Fact]
    public void Open_LateErrorFromPreviousRequestDoesNotOverwriteNewerSuccess()
    {
        var navigation = Prepare(new Builder().WithDirectories(2));
        var first = navigation.Execute(Open, 5).ReadRequest!;
        var second = navigation.Active.OpenPath(Path.Combine("root", "dir1"));
        var listing = new DirectoryListing([new("fresh.txt", false)]);

        second.Complete(listing);
        first.Complete(DirectoryListing.Failure(DirectoryReadError.AccessDenied));

        navigation.Active.OpenError.Should().BeNull();
        navigation.Active.Path.Should().Be(second.Path);
        navigation.Active.Listing.Should().BeSameAs(listing);
        navigation.Active.Position().Should().Be((0, 0));
    }

    private static DirectoryNavigation Prepare(Builder data)
    {
        var navigation = new DirectoryNavigation(data.Root);
        if (!data.LeaveInitialReadPending)
        {
            var listing = data.InitialError is { } error
                ? DirectoryListing.Failure(error)
                : new DirectoryListing([.. data.Entries]);
            navigation.InitialRead.Complete(listing);
        }

        return navigation;
    }

    private sealed class Builder
    {
        public string Root { get; private set; } = "root";
        public List<DirectoryEntry> Entries { get; } = [];
        public DirectoryReadError? InitialError { get; private set; }
        public bool LeaveInitialReadPending { get; private set; }
        public (int? Cursor, int Top) Expected { get; private set; }

        public Builder WithRoot(string root)
        {
            Root = root;
            return this;
        }

        public Builder WithDirectories(int count)
        {
            for (var i = 0; i < count; i++)
                Entries.Add(new DirectoryEntry($"dir{i}", true));
            return this;
        }

        public Builder WithEntries(params DirectoryEntry[] entries)
        {
            Entries.AddRange(entries);
            return this;
        }

        public Builder WithInitialError(DirectoryReadError error)
        {
            InitialError = error;
            return this;
        }

        public Builder WithPendingInitialRead()
        {
            LeaveInitialReadPending = true;
            return this;
        }

        public Builder WithExpectedPosition(int? cursor, int top)
        {
            Expected = (cursor, top);
            return this;
        }
    }
}
