using System.Collections.Concurrent;
using System.Threading.Channels;
using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Navigation.Loading;
using Paelyx.Twyx.Application.Navigation.Refresh;
using Paelyx.Twyx.Application.Navigation.Sorting;
using Paelyx.Twyx.Application.Paths;
using Paelyx.Twyx.Host.Tests.Infrastructure;
using Xunit;
using static Paelyx.Twyx.Application.Navigation.NavigationCommand;

namespace Paelyx.Twyx.Host.Tests.Application.Navigation;

public sealed class OpenInOppositePaneTests
{
    private const string Root = @"C:\work";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AcceptanceScenario_OpensFolderAndRevealsFilesInOppositePaneWithoutLaunchingOrMovingFocus(bool leftToRight)
    {
        var fs = BuildScrollableTree();
        var launcher = new FakeFileLauncher();
        var posted = new Queue<Action>();
        var reads = new List<string>();
        using var session = new NavigationSession(Root, (path, _) =>
        {
            reads.Add(path);
            return fs[path];
        }, fileLauncher: launcher);
        session.Resize(leftRows: 4, rightRows: 4);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        if (!leftToRight)
            await session.ExecuteAsync(SwitchPane);

        var sourceSide = session.ActiveSide;
        var source = session.Active;
        var target = session.Inactive;
        var command = leftToRight ? OpenInRightPane : OpenInLeftPane;

        // Pick a different sort order in destination (Name descending).
        await session.ExecuteAsync(SwitchPane);
        await session.ExecuteAsync(SortByName);
        Drain(posted);
        target.Sort.Should().Be(new PaneSort(PaneSortColumn.Name, SortDirection.Descending));
        await session.ExecuteAsync(SwitchPane);

        // Expand both src and tests in source, and mark an unrelated file to confirm marks are ignored.
        await MoveToNameAsync(session, "src");
        await session.ExecuteAsync(Expand);
        Drain(posted);
        await MoveToNameAsync(session, "tests");
        await session.ExecuteAsync(Expand);
        Drain(posted);
        await MoveToFullPathAsync(session, Path.Combine(Root, "src", "z-00.txt"));
        await session.ExecuteAsync(ToggleMark);

        // 1. On folder src -> destination opens C:\work\src, source keeps both branches expanded.
        await MoveToNameAsync(session, "src");
        var sourceSnapshot = Snapshot(source);
        await session.ExecuteAsync(command);
        Drain(posted);

        session.ActiveSide.Should().Be(sourceSide);
        Snapshot(source).Should().BeEquivalentTo(sourceSnapshot);
        target.Path.Should().Be(Path.Combine(Root, "src"));
        target.Sort.Should().Be(new PaneSort(PaneSortColumn.Name, SortDirection.Descending));
        target.HighlightWhenInactive.Should().BeFalse();
        target.OpenError.Should().BeNull();
        launcher.Calls.Should().BeEmpty();

        // 2. On src\Program.cs -> parent already open, re-reads, scrolls to file, highlights it without launching.
        await MoveToFullPathAsync(session, Path.Combine(Root, "src", "Program.cs"));
        var sourceBeforeFile = Snapshot(source);
        var parent = Path.Combine(Root, "src");
        target.Path.Should().Be(parent);
        reads.Clear();
        await session.ExecuteAsync(command);
        Drain(posted);

        reads.Should().Equal(parent);
        session.ActiveSide.Should().Be(sourceSide);
        Snapshot(source).Should().BeEquivalentTo(sourceBeforeFile);
        target.Path.Should().Be(parent);
        target.SelectedEntry!.Value.FullPath.Should().Be(Path.Combine(parent, "Program.cs"));
        target.HighlightWhenInactive.Should().BeTrue();
        target.Top.Should().BePositive();
        target.Cursor!.Value.Should().BeInRange(target.Top, target.Top + 2); // 1 row reserved for [..]
        launcher.Calls.Should().BeEmpty();

        // 3. On tests\Program.cs -> destination reveals C:\work\tests\Program.cs; Tab focuses it and clears inactive highlight.
        await MoveToFullPathAsync(session, Path.Combine(Root, "tests", "Program.cs"));
        var sourceBeforeSecond = Snapshot(source);
        await session.ExecuteAsync(command);
        Drain(posted);

        session.ActiveSide.Should().Be(sourceSide);
        Snapshot(source).Should().BeEquivalentTo(sourceBeforeSecond);
        target.Path.Should().Be(Path.Combine(Root, "tests"));
        target.SelectedEntry!.Value.FullPath.Should().Be(Path.Combine(Root, "tests", "Program.cs"));
        target.HighlightWhenInactive.Should().BeTrue();
        target.Cursor!.Value.Should().BeInRange(target.Top, target.Top + 2);
        launcher.Calls.Should().BeEmpty();

        await session.ExecuteAsync(SwitchPane);
        session.Active.Should().BeSameAs(target);
        target.SelectedEntry!.Value.FullPath.Should().Be(Path.Combine(Root, "tests", "Program.cs"));
        target.HighlightWhenInactive.Should().BeFalse();

        // Switching back leaves no lingering inactive highlight.
        await session.ExecuteAsync(SwitchPane);
        target.HighlightWhenInactive.Should().BeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WrongDirection_IsCompleteNoOp(bool onLeft)
    {
        var reads = 0;
        var redraws = 0;
        var posted = new Queue<Action>();
        var launcher = new FakeFileLauncher();
        using var session = new NavigationSession(Root, (path, _) =>
        {
            reads++;
            return path == Root
                ? new DirectoryListing([new("folder", true), new("file.txt", false)])
                : DirectoryListing.Failure(DirectoryReadError.AccessDenied);
        }, fileLauncher: launcher);
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => redraws++);
        Drain(posted);

        if (!onLeft)
            await session.ExecuteAsync(SwitchPane);

        // Set OpenError on active pane to ensure wrong-direction command does not clear it.
        await session.ExecuteAsync(Open);
        Drain(posted);
        session.Active.OpenError.Should().Be(DirectoryReadError.AccessDenied);

        reads = 0;
        var redrawsBefore = redraws;
        var navBefore = session.Active.UserNavigationVersion;
        var targetBefore = Snapshot(session.Inactive);

        await session.ExecuteAsync(onLeft ? OpenInLeftPane : OpenInRightPane);

        reads.Should().Be(0);
        redraws.Should().Be(redrawsBefore);
        session.Active.OpenError.Should().Be(DirectoryReadError.AccessDenied);
        session.Active.UserNavigationVersion.Should().Be(navBefore);
        Snapshot(session.Inactive).Should().BeEquivalentTo(targetBefore);
        launcher.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task IneligiblePositions_ReturnNoOpWithoutTouchingDestinationOrErrors()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [Root] = new([new("Sub", true)]),
            [Path.Combine(Root, "Sub")] = new([new("match.txt", false)]),
            [@"C:\Empty"] = new([]),
            [@"C:\Denied"] = DirectoryListing.Failure(DirectoryReadError.AccessDenied)
        };
        var reads = 0;
        var redraws = 0;
        var posted = new Queue<Action>();
        var launcher = new FakeFileLauncher();

        using var session = new NavigationSession(Root, (path, _) =>
        {
            reads++;
            return fs[path];
        }, fileLauncher: launcher);
        session.Resize(10);

        // Keep the completed read queued so the pane is still loading.
        await session.StartAsync(posted.Enqueue, () => redraws++);
        session.Left.LoadingPath.Should().Be(Root);
        var readsWhileLoading = reads;
        var redrawsWhileLoading = redraws;
        await session.ExecuteAsync(OpenInRightPane);
        reads.Should().Be(readsWhileLoading);
        redraws.Should().Be(redrawsWhileLoading);
        posted.Should().ContainSingle();
        Drain(posted);

        // On [..] row
        await session.ExecuteAsync(Home);
        session.Left.IsParentSelected.Should().BeTrue();
        reads = 0;
        redraws = 0;
        await session.ExecuteAsync(OpenInRightPane);
        reads.Should().Be(0);
        redraws.Should().Be(0);

        // Context ancestor & zero filter matches
        await session.ExecuteAsync(Down); // Sub
        await session.ExecuteAsync(Expand);
        Drain(posted);
        session.AppendFilterText("mat").Should().BeTrue();
        session.Left.IsContextEntry(0).Should().BeTrue();
        session.Left.IsEntryEligible(0).Should().BeFalse();

        // Force direct filter match to work first, then zero matches
        session.Left.SelectedEntry!.Value.FullPath.Should().Be(Path.Combine(Root, "Sub", "match.txt"));
        session.AppendFilterText("zzz").Should().BeTrue();
        session.Left.FilterMatchCount.Should().Be(0);
        reads = 0;
        redraws = 0;
        await session.ExecuteAsync(OpenInRightPane);
        reads.Should().Be(0);
        redraws.Should().Be(0);

        // Empty directory
        using var emptySession = new NavigationSession(@"C:\Empty", (p, _) => fs[p], fileLauncher: launcher);
        emptySession.Resize(10);
        await emptySession.StartAsync(posted.Enqueue, () => redraws++);
        Drain(posted);
        redraws = 0;
        await emptySession.ExecuteAsync(OpenInRightPane);
        redraws.Should().Be(0);

        // Root error
        using var deniedSession = new NavigationSession(@"C:\Denied", (p, _) => fs[p], fileLauncher: launcher);
        deniedSession.Resize(10);
        await deniedSession.StartAsync(posted.Enqueue, () => redraws++);
        Drain(posted);
        redraws = 0;
        await deniedSession.ExecuteAsync(OpenInRightPane);
        redraws.Should().Be(0);

        launcher.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task FilterDirectMatch_RevealsFileWithoutClearingSourceFilterOrLaunching()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [Root] = new([new("src", true), new("tests", true)]),
            [Path.Combine(Root, "src")] = new([new("Report.cs", false)]),
            [Path.Combine(Root, "tests")] = new([new("Report.cs", false)])
        };
        var launcher = new FakeFileLauncher();
        var posted = new Queue<Action>();

        using var session = new NavigationSession(Root, (p, _) => fs[p], fileLauncher: launcher);
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        await MoveToNameAsync(session, "src");
        await session.ExecuteAsync(Expand);
        Drain(posted);
        await MoveToNameAsync(session, "tests");
        await session.ExecuteAsync(Expand);
        Drain(posted);

        session.AppendFilterText("rep").Should().BeTrue();
        await session.ExecuteAsync(Down); // tests\Report.cs
        session.Left.SelectedEntry!.Value.FullPath.Should().Be(Path.Combine(Root, "tests", "Report.cs"));

        await session.ExecuteAsync(OpenInRightPane);
        Drain(posted);

        session.Left.IsFilterActive.Should().BeTrue();
        session.Left.FilterQuery.Should().Be("rep");
        session.Right.Path.Should().Be(Path.Combine(Root, "tests"));
        session.Right.SelectedEntry!.Value.FullPath.Should().Be(Path.Combine(Root, "tests", "Report.cs"));
        session.Right.HighlightWhenInactive.Should().BeTrue();
        launcher.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("case-variant-only")]
    [InlineData("ambiguous")]
    [InlineData("replaced-by-dir")]
    [InlineData("access-denied")]
    public async Task RevealFile_FailurePreservesPreviousDestinationViewAndAllowsRetry(string failureKind)
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [Root] = new([new("src", true), new("keep.txt", false)]),
            [Path.Combine(Root, "src")] = new([new("Program.cs", false)])
        };
        var posted = new Queue<Action>();
        var failMode = false;

        using var session = new NavigationSession(Root, (path, _) =>
        {
            if (failMode && path == Path.Combine(Root, "src"))
            {
                return failureKind switch
                {
                    "missing" => new DirectoryListing([new("other.cs", false)]),
                    "case-variant-only" => new DirectoryListing([new("program.cs", false)]),
                    "ambiguous" => new DirectoryListing([new("program.cs", false), new("PROGRAM.CS", false)]),
                    "replaced-by-dir" => new DirectoryListing([new("Program.cs", true)]),
                    "access-denied" => DirectoryListing.Failure(DirectoryReadError.AccessDenied),
                    _ => throw new InvalidOperationException()
                };
            }

            return fs[path];
        });
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        // Set up destination pane with a filter and a mark.
        await session.ExecuteAsync(SwitchPane);
        await session.ExecuteAsync(Down); // keep.txt
        await session.ExecuteAsync(ToggleMark);
        session.AppendFilterText("keep").Should().BeTrue();
        var targetBefore = Snapshot(session.Right);
        await session.ExecuteAsync(SwitchPane);

        // Expand src in source and select Program.cs
        await session.ExecuteAsync(Expand);
        Drain(posted);
        await session.ExecuteAsync(Down); // Program.cs

        failMode = true;
        await session.ExecuteAsync(OpenInRightPane);
        Drain(posted);

        var expectedError = failureKind == "access-denied"
            ? DirectoryReadError.AccessDenied
            : DirectoryReadError.ReadFailed;
        session.Right.OpenError.Should().Be(expectedError);
        Snapshot(session.Right).Should().BeEquivalentTo(targetBefore, options => options.Excluding(s => s.ContentVersion).Excluding(s => s.UserNavigationVersion));
        session.Right.IsFilterActive.Should().BeTrue();
        session.Right.MarkCount.Should().Be(1);

        // Retry after recovery succeeds.
        failMode = false;
        await session.ExecuteAsync(OpenInRightPane);
        Drain(posted);

        session.Right.OpenError.Should().BeNull();
        session.Right.Path.Should().Be(Path.Combine(Root, "src"));
        session.Right.SelectedEntry!.Value.FullPath.Should().Be(Path.Combine(Root, "src", "Program.cs"));
        session.Right.IsFilterActive.Should().BeFalse();
        session.Right.MarkCount.Should().Be(0);
    }

    [Theory]
    [InlineData(@"C:\work\Report.cs")]
    [InlineData(@"C:\work")]
    public void RevealFile_DeletionBeforeCompletionRejectsStaleListingAndPreservesDestination(string deletedPath)
    {
        var nav = new DirectoryNavigation(Root);
        var stale = new DirectoryListing([new("Report.cs", false)]);
        nav.InitialRead.Complete(stale);
        nav.Right.ApplyPath(@"D:\keep", new([new("a.txt", false), new("b.txt", false)]), fileIndex: 1);
        nav.Execute(SwitchPane, 10);
        nav.Execute(ToggleMark, 10);
        nav.Right.AppendFilterText("b", 10);
        nav.Execute(SwitchPane, 10);
        var before = Snapshot(nav.Right);

        var request = nav.Execute(OpenInRightPane, 10).ReadRequest!;
        var deletion = new RefreshScope(new([Root], DeletedPath: deletedPath));
        nav.Right.PrepareSilentRefresh(deletion, _ => { });
        nav.Right.PrepareSilentRefresh(new RefreshScope(new([Root])), _ => { });
        request.Complete(stale);

        nav.Right.OpenError.Should().Be(DirectoryReadError.ReadFailed);
        nav.Right.LoadingPath.Should().BeNull();
        nav.Right.HighlightWhenInactive.Should().BeFalse();
        Snapshot(nav.Right).Should().BeEquivalentTo(before, options => options
            .Excluding(s => s.ContentVersion).Excluding(s => s.UserNavigationVersion));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RevealFile_MoveBeforeCompletionPreservesDestinationThroughRefresh(bool duringResort)
    {
        const string destination = @"C:\keep";
        var nav = new DirectoryNavigation(Root);
        var stale = new DirectoryListing([new("a.txt", false), new("b.txt", false)]);
        nav.InitialRead.Complete(stale);
        nav.Right.ApplyPath(destination, new([new("keep.txt", false)]), fileIndex: 0);
        nav.Execute(SwitchPane, 10);
        nav.Execute(ToggleMark, 10);
        nav.Right.AppendFilterText("keep", 10);
        nav.Execute(SwitchPane, 10);
        var refreshes = new Queue<DirectoryReadRequest>();
        var sorts = new Queue<ListingSortRequest>();
        nav.Right.SetBackgroundEnqueuers(refreshes.Enqueue,
            tree => tree.Complete(DirectoryEntrySorter.SortTree(tree.Inputs, tree.Sort)), sorts.Enqueue);
        var request = nav.Execute(OpenInRightPane, 10).ReadRequest!;
        if (duringResort)
        {
            nav.Right.ChangeSort(PaneSortColumn.Name);
            request.Complete(stale);
        }

        var move = new RefreshScope(new([Root, destination],
            RenamedPath: new PathRename(@"C:\work\a.txt", @"C:\keep\a.txt")));
        nav.Right.PrepareSilentRefresh(move, refreshes.Enqueue).Should().BeEmpty();
        if (duringResort)
        {
            var sort = sorts.Dequeue();
            var sorted = DirectoryEntrySorter.SortAndResolve(sort.Listing, sort.Sort, sort.SelectionTarget, out var index);
            sort.Complete(sorted, index);
        }
        else
            request.Complete(stale);

        nav.Right.OpenError.Should().Be(DirectoryReadError.ReadFailed);
        refreshes.Should().ContainSingle().Which.Path.Should().Be(destination);
        refreshes.Dequeue().Complete(new([new("a.txt", false), new("keep.txt", false)]));
        nav.Right.Path.Should().Be(destination);
        nav.Right.FilterQuery.Should().Be("keep");
        (nav.Right.SelectedEntry?.FullPath).Should().Be(@"C:\keep\keep.txt");
        nav.Right.GetMarksSnapshot().Should().ContainSingle().Which.NormalizedPath.Should().Be(@"C:\keep\keep.txt");
        nav.Right.HighlightWhenInactive.Should().BeFalse();
    }

    [Theory]
    [InlineData(@"C:\work\Report.cs")]
    [InlineData(Root)]
    public void RevealFile_DeletionDuringSupersededReadDoesNotRejectFreshRequest(string deletedPath)
    {
        var nav = new DirectoryNavigation(Root);
        var listing = new DirectoryListing([new("Report.cs", false)]);
        nav.InitialRead.Complete(listing);
        var original = nav.Execute(OpenInRightPane, 10).ReadRequest!;
        var deletion = new RefreshScope(new([Root], DeletedPath: deletedPath));
        var refreshes = new Queue<DirectoryReadRequest>();
        nav.Right.PrepareSilentRefresh(deletion, refreshes.Enqueue);

        // The source has refreshed and the user explicitly reveals the recreated file.
        nav.Left.ApplyPath(Root, listing, fileIndex: 0);
        var fresh = nav.Execute(OpenInRightPane, 10).ReadRequest!;
        original.IsCancelled.Should().BeTrue();
        fresh.Complete(listing);
        if (deletedPath != Root)
            refreshes.Dequeue().Complete(listing);

        refreshes.Should().BeEmpty();
        nav.Right.Path.Should().Be(Root);
        nav.Right.OpenError.Should().BeNull();
        nav.Right.SelectedEntry!.Value.FullPath.Should().Be(@"C:\work\Report.cs");
        nav.Right.HighlightWhenInactive.Should().BeTrue();
    }

    [Fact]
    public void RevealFile_FailedRetryTracksEarlierRenameOnRestoredTree()
    {
        var nav = new DirectoryNavigation(Root);
        nav.InitialRead.Complete(new([new("a.txt", false)]));
        nav.Execute(OpenInRightPane, 10);
        var refreshes = new Queue<DirectoryReadRequest>();
        var rename = new PathRename(@"C:\work\a.txt", @"C:\work\new.txt");
        nav.Right.PrepareSilentRefresh(new(new([Root], RenamedPath: rename)), refreshes.Enqueue);

        var retry = nav.Execute(OpenInRightPane, 10).ReadRequest!;
        retry.Complete(DirectoryListing.Failure(DirectoryReadError.AccessDenied));
        refreshes.Dequeue().Complete(new([new("a.txt", false), new("new.txt", false)]));

        refreshes.Should().BeEmpty();
        nav.Right.OpenError.Should().Be(DirectoryReadError.AccessDenied);
        (nav.Right.SelectedEntry?.FullPath).Should().Be(rename.NewPath);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RevealFile_RetrySelectsRecreatedFileWhileOriginalMarkFollowsRename(bool activateBeforeRefresh)
    {
        var nav = new DirectoryNavigation(Root);
        nav.InitialRead.Complete(new([new("a.txt", false)]));
        nav.Execute(SwitchPane, 10);
        nav.Execute(ToggleMark, 10);
        nav.Execute(SwitchPane, 10);
        var original = nav.Execute(OpenInRightPane, 10).ReadRequest!;
        var refreshes = new Queue<DirectoryReadRequest>();
        var rename = new PathRename(@"C:\work\a.txt", @"C:\work\new.txt");
        nav.Right.PrepareSilentRefresh(new(new([Root], RenamedPath: rename)), refreshes.Enqueue);

        var listing = new DirectoryListing([new("a.txt", false), new("new.txt", false)]);
        nav.Left.ApplyPath(Root, listing, fileIndex: 0);
        nav.Execute(OpenInRightPane, 10).ReadRequest!.Complete(listing);
        original.IsCancelled.Should().BeTrue();
        (nav.Right.SelectedEntry?.FullPath).Should().Be(rename.OldPath);
        nav.Right.HighlightWhenInactive.Should().BeTrue();

        if (activateBeforeRefresh)
            nav.Execute(SwitchPane, 10);
        refreshes.Dequeue().Complete(listing);

        refreshes.Should().BeEmpty();
        (nav.Right.SelectedEntry?.FullPath).Should().Be(rename.OldPath);
        nav.Right.HighlightWhenInactive.Should().Be(!activateBeforeRefresh);
        nav.Right.GetMarksSnapshot().Should().ContainSingle().Which.NormalizedPath.Should().Be(rename.NewPath);
        if (!activateBeforeRefresh)
            nav.Execute(SwitchPane, 10);
        (nav.Active.SelectedEntry?.FullPath).Should().Be(rename.OldPath);
        nav.Active.HighlightWhenInactive.Should().BeFalse();
    }

    [Fact]
    public void RevealFile_FailedRetryStillAppliesEarlierDeletionToRestoredTree()
    {
        var nav = new DirectoryNavigation(Root);
        nav.InitialRead.Complete(new([new("Report.cs", false)]));
        nav.Execute(OpenInRightPane, 10);
        var refreshes = new Queue<DirectoryReadRequest>();
        nav.Right.PrepareSilentRefresh(new(new([], DeletedPath: Root)), refreshes.Enqueue);

        var retry = nav.Execute(OpenInRightPane, 10).ReadRequest!;
        retry.Complete(DirectoryListing.Failure(DirectoryReadError.AccessDenied));

        nav.Right.OpenError.Should().Be(DirectoryReadError.AccessDenied);
        refreshes.Should().ContainSingle().Which.Path.Should().Be(@"C:\");
        refreshes.Dequeue().Complete(new([new("other", true)]));
        nav.Right.Path.Should().Be(@"C:\");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RevealFile_RemovingCaseVariantPreservesExactTarget(bool moved)
    {
        var nav = new DirectoryNavigation(Root);
        nav.InitialRead.Complete(new([new("Report.cs", false)]));
        var request = nav.Execute(OpenInRightPane, 10).ReadRequest!;
        const string other = @"C:\work\report.cs";
        var scope = new RefreshScope(moved
            ? new([Root], RenamedPaths: [new PathRename(other, @"C:\keep\report.cs")])
            : new([Root], DeletedPaths: [other]));
        var refreshes = new Queue<DirectoryReadRequest>();
        nav.Right.PrepareSilentRefresh(scope, refreshes.Enqueue);
        request.Complete(new([new("report.cs", false), new("Report.cs", false)]));
        refreshes.Dequeue().Complete(new([new("Report.cs", false)]));

        nav.Right.OpenError.Should().BeNull();
        nav.Right.SelectedEntry!.Value.FullPath.Should().Be(@"C:\work\Report.cs");
        nav.Right.HighlightWhenInactive.Should().BeTrue();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailedOpenDuringFirstTabRead_RestoresOriginalListingAndAllowsRetry(bool initialReadFirst)
    {
        var posted = new Queue<Action>();
        var denied = true;
        using var session = new NavigationSession(Root, (path, _) => path == Root
            ? new DirectoryListing([new("sub", true)])
            : denied ? DirectoryListing.Failure(DirectoryReadError.AccessDenied) : new DirectoryListing([new("ok.txt", false)]));
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);
        await session.ExecuteAsync(SwitchPane);
        await session.ExecuteAsync(PinTab);
        await session.ExecuteAsync(PinTab);
        var finishInitialRead = posted.Dequeue();
        await session.ExecuteAsync(SwitchPane);
        await session.ExecuteAsync(OpenInRightPane);
        if (initialReadFirst)
        {
            finishInitialRead();
            session.Right.LoadingPath.Should().Be(@"C:\work\sub");
        }

        Drain(posted);
        session.Right.Path.Should().Be(Root);
        session.Right.OpenError.Should().Be(DirectoryReadError.AccessDenied);
        if (!initialReadFirst)
        {
            session.Right.LoadingPath.Should().Be(Root);
            finishInitialRead();
        }

        session.Right.LoadingPath.Should().BeNull();
        session.Right.ReadError.Should().BeNull();
        session.Right.OpenError.Should().Be(DirectoryReadError.AccessDenied);
        (session.Right.SelectedEntry?.FullPath).Should().Be(@"C:\work\sub");

        denied = false;
        await session.ExecuteAsync(OpenInRightPane);
        Drain(posted);
        session.Right.OpenError.Should().BeNull();
        session.Right.Path.Should().Be(@"C:\work\sub");
        (session.Right.SelectedEntry?.Entry.Name).Should().Be("ok.txt");
    }

    [Fact]
    public void FailedOpenDuringInitialSort_RestoresAndSortsOriginalListing()
    {
        var nav = new DirectoryNavigation(Root);
        nav.InitialRead.Complete(new([new("sub", true)]));
        nav.Execute(SwitchPane, 10);
        nav.Execute(PinTab, 10);
        var initial = nav.Execute(PinTab, 10).ReadRequest!;
        var listingSorts = new Queue<ListingSortRequest>();
        var treeSorts = new Queue<TreeSortRequest>();
        nav.Right.SetBackgroundEnqueuers(_ => { }, treeSorts.Enqueue, listingSorts.Enqueue);
        nav.Execute(SortByName, 10);
        initial.Complete(new([new("alpha.cs", false), new("beta.cs", false)]));
        var sort = listingSorts.Dequeue();

        nav.Execute(SwitchPane, 10);
        nav.Execute(OpenInRightPane, 10).ReadRequest!.Complete(DirectoryListing.Failure(DirectoryReadError.AccessDenied));
        sort.IsCancelled.Should().BeTrue();
        var restoredSort = treeSorts.Dequeue();
        restoredSort.Complete(DirectoryEntrySorter.SortTree(restoredSort.Inputs, restoredSort.Sort));
        nav.Right.Path.Should().Be(Root);
        nav.Right.OpenError.Should().Be(DirectoryReadError.AccessDenied);
        nav.Right.EntryAt(0).Entry.Name.Should().Be("beta.cs");
    }

    [Fact]
    public void CloseTabDuringOpen_CancelsInitialReadAndReplacement()
    {
        var nav = new DirectoryNavigation(Root);
        nav.InitialRead.Complete(new([new("sub", true)]));
        nav.Execute(SwitchPane, 10);
        nav.Execute(PinTab, 10);
        var initial = nav.Execute(PinTab, 10).ReadRequest!;
        nav.Execute(SwitchPane, 10);
        var replacement = nav.Execute(OpenInRightPane, 10).ReadRequest!;
        nav.Execute(SwitchPane, 10);
        nav.Execute(CloseTab, 10);

        initial.IsCancelled.Should().BeTrue();
        replacement.IsCancelled.Should().BeTrue();
    }

    [Fact]
    public void SuccessfulOpenDuringFirstTabRead_IgnoresBothOlderResponses()
    {
        var nav = new DirectoryNavigation(Root);
        nav.InitialRead.Complete(new([new("first", true), new("second", true)]));
        nav.Execute(SwitchPane, 10);
        nav.Execute(PinTab, 10);
        var initial = nav.Execute(PinTab, 10).ReadRequest!;
        nav.Execute(SwitchPane, 10);
        var first = nav.Execute(OpenInRightPane, 10).ReadRequest!;
        nav.Execute(Down, 10);
        nav.Execute(OpenInRightPane, 10).ReadRequest!.Complete(new([new("ok.txt", false)]));

        first.Complete(DirectoryListing.Failure(DirectoryReadError.AccessDenied));
        initial.Complete(new([new("old.txt", false)]));
        nav.Right.Path.Should().Be(@"C:\work\second");
        (nav.Right.SelectedEntry?.Entry.Name).Should().Be("ok.txt");
        nav.Right.OpenError.Should().BeNull();
    }

    [Theory]
    [InlineData("deleted", "beta.cs", false)]
    [InlineData("empty", null, false)]
    [InlineData("directory", "alpha.cs", false)]
    [InlineData("reordered", "alpha.cs", true)]
    [InlineData("renamed", "gamma.cs", true)]
    public async Task Refresh_HighlightsOnlyTheRevealedFile(string change, string? selectedName, bool highlighted)
    {
        var listing = new DirectoryListing([new("alpha.cs", false), new("beta.cs", false)]);
        var posted = new ConcurrentQueue<Action>();
        using var session = new NavigationSession(Root, (_, _) => listing);
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);
        await session.ExecuteAsync(OpenInRightPane);
        Drain(posted);
        session.Right.HighlightWhenInactive.Should().BeTrue();

        listing = change switch
        {
            "deleted" => new([new("beta.cs", false)]),
            "empty" => new([]),
            "directory" => new([new("alpha.cs", true)]),
            "reordered" => new([new("a.cs", false), new("alpha.cs", false)]),
            "renamed" => new([new("beta.cs", false), new("gamma.cs", false)]),
            _ => throw new ArgumentOutOfRangeException(nameof(change))
        };
        const string original = @"C:\work\alpha.cs";
        await session.RefreshAfterOperationAsync(new([Root],
            RenamedPath: change == "renamed" ? new PathRename(original, @"C:\work\gamma.cs") : null,
            DeletedPath: change is "deleted" or "empty" ? original : null));
        Drain(posted);

        (session.Right.SelectedEntry?.Entry.Name).Should().Be(selectedName);
        session.Right.HighlightWhenInactive.Should().Be(highlighted);
    }

    [Theory]
    [InlineData(PreviousTab)]
    [InlineData(NextTab)]
    [InlineData(CloseTab)]
    public void ActivatingTabAfterHiddenReveal_ClearsHighlight(NavigationCommand activate)
    {
        var nav = new DirectoryNavigation(Root);
        var listing = new DirectoryListing([new("alpha.cs", false), new("beta.cs", false)]);
        nav.InitialRead.Complete(listing);
        nav.Execute(SwitchPane, 10);
        nav.Execute(PinTab, 10);
        nav.Execute(PinTab, 10).ReadRequest!.Complete(listing);
        nav.Execute(SwitchPane, 10);
        nav.Execute(Down, 10);
        var target = nav.Right;
        var reveal = nav.Execute(OpenInRightPane, 10).ReadRequest!;
        nav.Execute(SwitchPane, 10);
        nav.Execute(PreviousTab, 10);
        reveal.Complete(listing);
        target.HighlightWhenInactive.Should().BeTrue();

        nav.Execute(activate, 10);
        nav.Active.Should().BeSameAs(target);
        (target.SelectedEntry?.Entry.Name).Should().Be("beta.cs");
        target.HighlightWhenInactive.Should().BeFalse();
        nav.Execute(Up, 10);
        nav.Execute(SwitchPane, 10);
        (target.SelectedEntry?.Entry.Name).Should().Be("alpha.cs");
        target.HighlightWhenInactive.Should().BeFalse();
    }

    [Fact]
    public void RevealFile_ReverseOrderResponsesAndTabCloseAndFastTabWorkCleanly()
    {
        var nav = new DirectoryNavigation(Root);
        nav.InitialRead.Complete(new DirectoryListing([new("src", true), new("tests", true)]));
        var srcDir = Path.Combine(Root, "src");
        var testsDir = Path.Combine(Root, "tests");

        // Expand src and tests in Left.
        nav.Execute(Expand, 10).ReadRequest!.Complete(new DirectoryListing([new("a.cs", false), new("b.cs", false)]));
        nav.Execute(Down, 10);
        nav.Execute(Down, 10);
        nav.Execute(Down, 10);
        nav.Execute(Expand, 10).ReadRequest!.Complete(new DirectoryListing([new("c.cs", false)]));

        // Pin two tabs on Right so we can verify original tab targeting and close cancellation.
        nav.Execute(SwitchPane, 10);
        nav.Execute(PinTab, 10);
        var originalRightTab = nav.Right;
        nav.Execute(PinTab, 10).ReadRequest!.Complete(new DirectoryListing([new("other.txt", false)]));
        var secondRightTab = nav.Right;
        nav.Execute(PreviousTab, 10);
        nav.Right.Should().BeSameAs(originalRightTab);
        nav.Execute(SwitchPane, 10);

        // Trigger two fast requests on Left toward Right: first src\a.cs, then tests\c.cs.
        nav.Execute(Home, 10);
        nav.Execute(Down, 10); // src
        nav.Execute(Down, 10); // src\a.cs
        var first = nav.Execute(OpenInRightPane, 10).ReadRequest!;
        nav.Execute(Down, 10); // src\b.cs
        nav.Execute(Down, 10); // tests
        nav.Execute(Down, 10); // tests\c.cs
        var second = nav.Execute(OpenInRightPane, 10).ReadRequest!;
        first.IsCancelled.Should().BeTrue();

        // Switch Right to second tab before second completes.
        nav.Execute(SwitchPane, 10);
        nav.Execute(NextTab, 10);
        nav.Right.Should().BeSameAs(secondRightTab);
        nav.Execute(SwitchPane, 10);

        // Complete second, then late error from first.
        second.Complete(new DirectoryListing([new("c.cs", false)]));
        first.Complete(DirectoryListing.Failure(DirectoryReadError.AccessDenied));

        originalRightTab.OpenError.Should().BeNull();
        originalRightTab.Path.Should().Be(testsDir);
        originalRightTab.SelectedEntry!.Value.FullPath.Should().Be(Path.Combine(testsDir, "c.cs"));
        originalRightTab.HighlightWhenInactive.Should().BeTrue();
        secondRightTab.Path.Should().Be(Root);

        // Fast Tab into destination while read is in flight clears inactive highlight on completion.
        nav.Execute(Home, 10);
        nav.Execute(Down, 10); // src
        nav.Execute(Down, 10); // src\a.cs
        var third = nav.Execute(OpenInRightPane, 10).ReadRequest!;
        nav.Execute(SwitchPane, 10); // activates secondRightTab
        nav.Active.Should().BeSameAs(secondRightTab);
        third.Complete(new DirectoryListing([new("a.cs", false)]));
        secondRightTab.Path.Should().Be(srcDir);
        secondRightTab.SelectedEntry!.Value.FullPath.Should().Be(Path.Combine(srcDir, "a.cs"));
        secondRightTab.HighlightWhenInactive.Should().BeFalse();

        // Closing active destination tab cancels its in-flight read.
        nav.Execute(SwitchPane, 10);
        var fourth = nav.Execute(OpenInRightPane, 10).ReadRequest!;
        nav.Execute(SwitchPane, 10);
        nav.Execute(CloseTab, 10);
        fourth.IsCancelled.Should().BeTrue();
    }

    [Fact]
    public void RevealFile_UsesDestinationHeightAtCompletionToScrollToLastFile()
    {
        var nav = new DirectoryNavigation(Root);
        nav.Resize(leftRows: 10, rightRows: 10);
        var files = Enumerable.Range(0, 13).Select(i => new DirectoryEntry($"f-{i:D2}.cs", false));
        var listing = new DirectoryListing([.. files]);
        nav.InitialRead.Complete(listing);
        nav.Execute(End, 10);
        var request = nav.Execute(OpenInRightPane, 10).ReadRequest!;
        nav.Resize(leftRows: 10, rightRows: 3);
        request.Complete(listing);

        var right = nav.Right;
        right.SelectedEntry!.Value.FullPath.Should().Be(@"C:\work\f-12.cs");
        right.Top.Should().BePositive();
        right.Cursor!.Value.Should().BeInRange(right.Top, right.Top + 1); // 3 rows minus [..] = 2 entry rows
    }

    [Fact]
    public async Task RevealFile_RecalculatesIndexWhenDestinationSortChangesDuringLoad()
    {
        var srcDir = Path.Combine(Root, "src");
        var entries = new DirectoryEntry[]
        {
            new("a.cs", false, SizeBytes: 10),
            new("m.cs", false, SizeBytes: 500),
            new("z.cs", false, SizeBytes: 100)
        };
        var posted = Channel.CreateUnbounded<Action>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        async Task ApplyNextAsync()
        {
            var apply = await posted.Reader.ReadAsync(timeout.Token);
            apply();
        }

        using var session = new NavigationSession(Root, (path, _) =>
            path == Root
                ? new DirectoryListing([new("src", true)])
                : new DirectoryListing([.. entries]));
        session.Resize(10);
        await session.StartAsync(action => posted.Writer.TryWrite(action), () => { });
        await ApplyNextAsync();

        await session.ExecuteAsync(Expand);
        await ApplyNextAsync();
        await session.ExecuteAsync(Down); // src\a.cs (small)

        // Change the destination sort before applying the queued listing.
        await session.ExecuteAsync(OpenInRightPane);
        await session.ExecuteAsync(SwitchPane);
        await session.ExecuteAsync(SortBySize); // Size ↓ (a.cs moves to index 2)
        await session.ExecuteAsync(SortBySize); // Size ↑ (a.cs at index 0)
        await session.ExecuteAsync(SortBySize); // Size ↓ again (a.cs moves to index 2)
        await session.ExecuteAsync(SwitchPane);

        await ApplyNextAsync(); // Original listing schedules a background re-sort.
        await ApplyNextAsync(); // Re-sorted listing resolves the file again.

        session.Right.LoadingPath.Should().BeNull();
        session.Right.Sort.Should().Be(new PaneSort(PaneSortColumn.Size, SortDirection.Descending));
        session.Right.Path.Should().Be(srcDir);
        session.Right.Cursor.Should().Be(2);
        session.Right.SelectedEntry!.Value.FullPath.Should().Be(Path.Combine(srcDir, "a.cs"));
        session.Right.HighlightWhenInactive.Should().BeTrue();
    }

    [Fact]
    public void RevealFile_RedirectedByDeferredRefreshDropsStaleFileSelection()
    {
        var nav = new DirectoryNavigation(Root);
        nav.InitialRead.Complete(new DirectoryListing([new("src", true)]));
        var srcDir = Path.Combine(Root, "src");
        var renamedDir = Path.Combine(Root, "src-renamed");

        nav.Execute(Expand, 10).ReadRequest!.Complete(new DirectoryListing([new("Program.cs", false)]));
        nav.Execute(Down, 10); // src\Program.cs

        var request = nav.Execute(OpenInRightPane, 10).ReadRequest!;
        request.SelectionTarget.Should().NotBeNull();

        var scope = new RefreshScope(new([Root], RenamedPath: new PathRename(srcDir, renamedDir)));
        var redirected = nav.Right.PrepareSilentRefresh(scope, _ => { }).Single();
        redirected.Path.Should().Be(renamedDir);
        redirected.SelectionTarget.Should().BeNull();

        // Completing the redirected read with a listing that doesn't even contain Program.cs succeeds cleanly.
        redirected.Complete(new DirectoryListing([new("other.cs", false)]));
        nav.Right.OpenError.Should().BeNull();
        nav.Right.Path.Should().Be(renamedDir);
        nav.Right.SelectedEntry!.Value.Entry.Name.Should().Be("other.cs");
        nav.Right.HighlightWhenInactive.Should().BeFalse();
    }

    [Fact]
    public async Task RevealFile_SameRootClearsHidingFilterAndKeepsMarks()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [Root] = new([new("alpha.cs", false), new("beta.cs", false)])
        };
        var posted = new Queue<Action>();
        using var session = new NavigationSession(Root, (p, _) => fs[p]);
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        // Right pane: mark alpha.cs and filter to hide beta.cs.
        await session.ExecuteAsync(SwitchPane);
        await session.ExecuteAsync(ToggleMark);
        session.AppendFilterText("alp").Should().BeTrue();
        session.Right.FilterMatchCount.Should().Be(1);
        await session.ExecuteAsync(SwitchPane);

        // Left pane: select beta.cs and reveal in Right.
        await session.ExecuteAsync(Down);
        await session.ExecuteAsync(OpenInRightPane);
        Drain(posted);

        session.Right.IsFilterActive.Should().BeFalse();
        session.Right.MarkCount.Should().Be(1);
        session.Right.IsMarked(session.Right.EntryAt(0)).Should().BeTrue();
        session.Right.SelectedEntry!.Value.Entry.Name.Should().Be("beta.cs");
        session.Right.HighlightWhenInactive.Should().BeTrue();
    }

    private static Dictionary<string, DirectoryListing> BuildScrollableTree()
    {
        static DirectoryEntry[] MakeEntries(string prefix) =>
            Enumerable.Range(0, 15).Select(i => new DirectoryEntry($"{prefix}-{i:D2}.txt", false))
                .Append(new DirectoryEntry("Program.cs", false))
                .ToArray();

        return new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [Root] = new([new("src", true), new("tests", true)]),
            [Path.Combine(Root, "src")] = new([.. MakeEntries("z")]),
            [Path.Combine(Root, "tests")] = new([.. MakeEntries("a")])
        };
    }

    private static async Task MoveToNameAsync(NavigationSession session, string name)
    {
        var pane = session.Active;
        await session.ExecuteAsync(Home);
        if (pane.HasParent)
            await session.ExecuteAsync(Down);
        var target = Enumerable.Range(0, pane.EntryCount).First(i => pane.EntryAt(i).Entry.Name == name);
        for (var i = 0; i < target; i++)
            await session.ExecuteAsync(Down);
    }

    private static async Task MoveToFullPathAsync(NavigationSession session, string fullPath)
    {
        var pane = session.Active;
        await session.ExecuteAsync(Home);
        if (pane.HasParent)
            await session.ExecuteAsync(Down);
        var target = Enumerable.Range(0, pane.EntryCount).First(i => pane.EntryAt(i).FullPath == fullPath);
        for (var i = 0; i < target; i++)
            await session.ExecuteAsync(Down);
    }

    private static PaneSnapshot Snapshot(DirectoryPane pane) => new(
        pane.Path,
        pane.Cursor,
        pane.Top,
        pane.IsParentSelected,
        pane.ContentVersion,
        pane.ViewVersion,
        pane.MarkVersion,
        pane.UserNavigationVersion,
        pane.IsFilterActive,
        pane.FilterQuery,
        pane.Sort,
        pane.GetMarksSnapshot().Select(m => m.NormalizedPath).ToArray(),
        Enumerable.Range(0, pane.EntryCount).Select(i => (pane.EntryAt(i).FullPath, pane.EntryAt(i).IsExpanded)).ToArray());

    private static void Drain(ConcurrentQueue<Action> posted)
    {
        while (posted.TryDequeue(out var complete))
            complete();
    }

    private static void Drain(Queue<Action> posted)
    {
        while (posted.Count > 0)
            posted.Dequeue()();
    }

    private sealed record PaneSnapshot(
        string Path,
        int? Cursor,
        int Top,
        bool IsParentSelected,
        long ContentVersion,
        long ViewVersion,
        long MarkVersion,
        long UserNavigationVersion,
        bool IsFilterActive,
        string FilterQuery,
        PaneSort Sort,
        string[] Marks,
        (string Path, bool Expanded)[] Rows);

    private sealed class FakeFileLauncher : IFileLauncher
    {
        public ConcurrentQueue<string> Calls { get; } = new();

        public FileLaunchResult Open(string fullPath)
        {
            Calls.Enqueue(fullPath);
            return FileLaunchResult.Success;
        }
    }
}
