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

public class SilentRefreshTests
{
    private static void SetFollowUpEnqueuer(DirectoryPane pane, List<DirectoryReadRequest> followUps) =>
        pane.SetBackgroundEnqueuers(followUps.Add, _ => throw new InvalidOperationException(), _ => throw new InvalidOperationException());

    [Theory]
    [InlineData(ToggleMark)]
    [InlineData(ToggleMarkAndAdvance)]
    [InlineData(ToggleMarkAndRetreat)]
    [InlineData(MarkAll)]
    public void Refresh_MarkingReplacementBeforeFollowUpReplacesHiddenId(NavigationCommand command)
    {
        var nav = new DirectoryNavigation(@"X:\");
        nav.InitialRead.Complete(new([new("item", false), new("other", false)]));
        var pane = nav.Active;
        nav.Execute(MarkAll, 10);
        var original = pane.GetMarksSnapshot()[0];
        var pending = pane.OpenPath(pane.Path);
        var followUps = new List<DirectoryReadRequest>();
        pane.PrepareSilentRefresh(new RefreshScope(new([pane.Path])), followUps.Add).Should().BeEmpty();
        var changed = new DirectoryListing([new("item", true), new("other", false)]);
        pending.Complete(changed);
        var before = new BatchSelection(FileOperationKind.Copy, pane.CaptureAnchor(), @"D:\");
        before.HiddenMarkCount.Should().Be(1);
        pane.IsMarked(pane.EntryAt(0)).Should().BeFalse();

        nav.Execute(command, 10);

        pane.IsMarked(pane.EntryAt(0)).Should().BeTrue();
        pane.GetMarksSnapshot().Should().HaveCount(2).And.NotContain(mark => mark.Id == original.Id);
        pane.HiddenMarkCount.Should().Be(0);
        var after = new BatchSelection(FileOperationKind.Copy, pane.CaptureAnchor(), @"D:\");
        after.HiddenMarkCount.Should().Be(0);
        after.Prepare().HiddenMarkCount.Should().Be(0);
        before.Prepare().HiddenMarkCount.Should().Be(1);
        followUps.Single().Complete(changed);
        pane.MarkCount.Should().Be(2);
    }

    [Fact]
    public void Refresh_FailedExpansionDiscardsDeferredRefresh()
    {
        var nav = new DirectoryNavigation(@"D:\root");
        nav.InitialRead.Complete(new([new("sub", true)]));
        var read = nav.Execute(Expand, 10).ReadRequest!;
        var followUps = new List<DirectoryReadRequest>();
        var scope = new RefreshScope(new([read.Path]));
        nav.Active.PrepareSilentRefresh(scope, followUps.Add).Should().BeEmpty();

        read.Complete(DirectoryListing.Failure(DirectoryReadError.AccessDenied));

        followUps.Should().BeEmpty();
        nav.Active.EntryAt(0).IsExpanded.Should().BeFalse();
        nav.Active.EntryAt(0).BranchError.Should().Be(DirectoryReadError.AccessDenied);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Refresh_MoveAcrossBranchesKeepsNeighbourRegardlessOfReadOrder(bool destinationFirst)
    {
        var nav = new DirectoryNavigation(@"D:\root");
        nav.InitialRead.Complete(new([new("dst", true), new("src", true)]));
        var pane = nav.Active;
        nav.Execute(Expand, 10).ReadRequest!.Complete(new([]));
        nav.Execute(Down, 10);
        nav.Execute(Expand, 10).ReadRequest!.Complete(new([new("item", false), new("next", false)]));
        nav.Execute(Down, 10);
        var rename = new PathRename(@"D:\root\src\item", @"D:\root\dst\item");
        var scope = new RefreshScope(new([@"D:\root\src", @"D:\root\dst"], pane.CaptureAnchor(),
            RefreshSelectionKind.KeepPositionAfterRemoval, RenamedPath: rename));
        pane.ApplyPathRewrites(new PathRewriteIndex([rename]));
        var reads = pane.PrepareSilentRefresh(scope, _ => { });
        var source = reads.Single(r => r.Path == @"D:\root\src");
        var destination = reads.Single(r => r.Path == @"D:\root\dst");

        if (destinationFirst)
            destination.Complete(new([new("item", false)]));
        source.Complete(new([new("next", false)]));
        if (!destinationFirst)
            destination.Complete(new([new("item", false)]));

        pane.SelectedEntry!.Value.FullPath.Should().Be(@"D:\root\src\next");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Refresh_FilteredMoveAcrossBranchesKeepsSourceNeighbourAndExpandsSameFolder(bool destinationFirst)
    {
        var nav = new DirectoryNavigation(@"D:\root");
        nav.InitialRead.Complete(new([new("dst", true), new("src", true)]));
        var pane = nav.Active;
        nav.Execute(Expand, 10).ReadRequest!.Complete(new([]));
        nav.Execute(Down, 10);
        nav.Execute(Expand, 10).ReadRequest!.Complete(new([new("rep1", true), new("rep2", true)]));

        pane.AppendFilterText("rep", 10).Should().BeTrue();
        pane.SelectedEntry!.Value.FullPath.Should().Be(@"D:\root\src\rep1");

        var rename = new PathRename(@"D:\root\src\rep1", @"D:\root\dst\rep1");
        var scope = new RefreshScope(new([@"D:\root\src", @"D:\root\dst"], pane.CaptureAnchor(),
            RefreshSelectionKind.KeepPositionAfterRemoval, RenamedPath: rename));
        pane.ApplyPathRewrites(new PathRewriteIndex([rename]));
        var reads = pane.PrepareSilentRefresh(scope, _ => { });
        var source = reads.Single(r => r.Path == @"D:\root\src");
        var destination = reads.Single(r => r.Path == @"D:\root\dst");

        if (destinationFirst)
            destination.Complete(new([new("rep1", true)]));
        source.Complete(new([new("rep2", true)]));
        if (!destinationFirst)
            destination.Complete(new([new("rep1", true)]));

        pane.SelectedEntry!.Value.FullPath.Should().Be(@"D:\root\src\rep2");
        var expandRequest = nav.Execute(Expand, 10).ReadRequest;
        pane.IsFilterActive.Should().BeFalse();
        expandRequest.Should().NotBeNull();
        expandRequest!.Path.Should().Be(@"D:\root\src\rep2");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Refresh_FilteredMoveTracksRenameAfterFilterQueryChangesBeforeResponses(bool destinationFirst)
    {
        var nav = new DirectoryNavigation(@"D:\root");
        nav.InitialRead.Complete(new([new("dst", true), new("src", true)]));
        var pane = nav.Active;
        nav.Execute(Expand, 10).ReadRequest!.Complete(new([]));
        nav.Execute(Down, 10);
        nav.Execute(Expand, 10).ReadRequest!.Complete(new([new("rep1", true), new("rep2", true)]));

        pane.AppendFilterText("r", 10).Should().BeTrue();
        pane.SelectedEntry!.Value.FullPath.Should().Be(@"D:\root\src\rep1");

        var rename = new PathRename(@"D:\root\src\rep1", @"D:\root\dst\rep1");
        var scope = new RefreshScope(new([@"D:\root\src", @"D:\root\dst"], pane.CaptureAnchor(),
            RefreshSelectionKind.KeepPositionAfterRemoval, RenamedPath: rename));
        pane.ApplyPathRewrites(new PathRewriteIndex([rename]));
        var reads = pane.PrepareSilentRefresh(scope, _ => { });
        var source = reads.Single(r => r.Path == @"D:\root\src");
        var destination = reads.Single(r => r.Path == @"D:\root\dst");

        // User changes filter query before refresh replies arrive (OriginAnchor becomes stale).
        pane.AppendFilterText("e", 10).Should().BeTrue();
        if (destinationFirst)
            destination.Complete(new([new("rep1", true)]));
        source.Complete(new([new("rep2", true)]));
        if (!destinationFirst)
            destination.Complete(new([new("rep1", true)]));

        pane.SelectedEntry!.Value.FullPath.Should().Be(@"D:\root\dst\rep1");
        var expandRequest = nav.Execute(Expand, 10).ReadRequest;
        pane.IsFilterActive.Should().BeFalse();
        expandRequest.Should().NotBeNull();
        expandRequest!.Path.Should().Be(@"D:\root\dst\rep1");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Refresh_MovingAllMatchesExpandsTheSelectedFolderInEitherReadOrder(bool destinationFirst)
    {
        var nav = new DirectoryNavigation(@"D:\root");
        nav.InitialRead.Complete(new([new("dst", true), new("src", true)]));
        var pane = nav.Active;
        var folders = new DirectoryListing([new("rep1", true), new("rep2", true)]);
        nav.Execute(Expand, 10).ReadRequest!.Complete(new([]));
        nav.Execute(Down, 10);
        nav.Execute(Expand, 10).ReadRequest!.Complete(folders);
        pane.AppendFilterText("r", 10);
        nav.Execute(MarkAll, 10);
        nav.Execute(Down, 10);
        pane.SelectedEntry!.Value.FullPath.Should().Be(@"D:\root\src\rep2");

        var scope = new RefreshScope(new([@"D:\root\src", @"D:\root\dst"], pane.CaptureAnchor(),
            RefreshSelectionKind.KeepPositionAfterRemoval, RenamedPaths:
            [
                new(@"D:\root\src\rep1", @"D:\root\dst\rep1"),
                new(@"D:\root\src\rep2", @"D:\root\dst\rep2")
            ]));
        pane.ApplyPathRewrites(scope.Rewrites!);
        var reads = pane.PrepareSilentRefresh(scope, _ => { });
        var source = reads.Single(r => r.Path == @"D:\root\src");
        var destination = reads.Single(r => r.Path == @"D:\root\dst");
        pane.AppendFilterText("e", 10);

        if (destinationFirst)
            destination.Complete(folders);
        source.Complete(new([]));
        if (!destinationFirst)
        {
            pane.SelectedEntry.Should().BeNull();
            nav.Execute(Expand, 10).ReadRequest.Should().BeNull();
            destination.Complete(folders);
        }

        pane.SelectedEntry!.Value.FullPath.Should().Be(@"D:\root\dst\rep2");
        nav.Execute(Expand, 10).ReadRequest!.Path.Should().Be(@"D:\root\dst\rep2");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Refresh_FilteredMoveFromTwoSourcesDoesNotTrackTheTemporaryNeighbour(bool selectedSourceFirst)
    {
        var nav = new DirectoryNavigation(@"D:\root");
        nav.InitialRead.Complete(new([new("a", true), new("b", true), new("dst", true)]));
        var pane = nav.Active;
        var first = nav.Execute(Expand, 10).ReadRequest!;
        nav.Execute(Down, 10);
        var second = nav.Execute(Expand, 10).ReadRequest!;
        nav.Execute(Down, 10);
        nav.Execute(Expand, 10).ReadRequest!.Complete(new([]));
        first.Complete(new([new("rep1", true)]));
        second.Complete(new([new("rep2", true)]));
        pane.AppendFilterText("r", 10);
        nav.Execute(MarkAll, 10);
        nav.Execute(Down, 10);
        pane.SelectedEntry!.Value.FullPath.Should().Be(@"D:\root\b\rep2");
        var scope = new RefreshScope(new([first.Path, second.Path, @"D:\root\dst"], pane.CaptureAnchor(),
            RefreshSelectionKind.KeepPositionAfterRemoval, RenamedPaths:
            [
                new(@"D:\root\a\rep1", @"D:\root\dst\rep1"),
                new(@"D:\root\b\rep2", @"D:\root\dst\rep2")
            ]));
        pane.ApplyPathRewrites(scope.Rewrites!);
        var reads = pane.PrepareSilentRefresh(scope, _ => { }).ToDictionary(r => r.Path);
        pane.AppendFilterText("e", 10);

        reads[selectedSourceFirst ? second.Path : first.Path].Complete(new([]));
        reads[selectedSourceFirst ? first.Path : second.Path].Complete(new([]));
        reads[@"D:\root\dst"].Complete(new([new("rep1", true), new("rep2", true)]));

        nav.Execute(Expand, 10).ReadRequest!.Path.Should().Be(@"D:\root\dst\rep2");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Refresh_FailedOrSupersededDestinationDoesNotRedirectLaterRefresh(bool failDestination)
    {
        var nav = new DirectoryNavigation(@"D:\root");
        nav.InitialRead.Complete(new([new("src", true)]));
        var pane = nav.Active;
        nav.Execute(Expand, 10).ReadRequest!.Complete(new([new("rep1", true), new("rep2", true)]));
        pane.AppendFilterText("r", 10);
        var scope = new RefreshScope(new([@"D:\root\src", pane.Path], pane.CaptureAnchor(),
            RefreshSelectionKind.KeepPositionAfterRemoval, RenamedPath: new(@"D:\root\src\rep1", @"D:\root\rep1")));
        pane.ApplyPathRewrites(scope.Rewrites!);
        var reads = pane.PrepareSilentRefresh(scope, _ => { });
        var destination = reads.Single(r => r.Path == pane.Path);
        pane.AppendFilterText("e", 10);
        var remaining = new DirectoryListing([new("rep2", true)]);
        reads.Single(r => r.Path == @"D:\root\src").Complete(remaining);
        pane.SelectedEntry!.Value.FullPath.Should().Be(@"D:\root\src\rep2");
        if (failDestination)
        {
            destination.Complete(DirectoryListing.Failure(DirectoryReadError.AccessDenied));
            pane.RefreshError.Should().Be(DirectoryReadError.AccessDenied);
        }

        var retry = pane.PrepareFullRefresh();
        if (!failDestination)
            destination.IsCancelled.Should().BeTrue();
        retry.Single(r => r.Path == pane.Path).Complete(new([new("rep1", true), new("src", true)]));
        retry.Single(r => r.Path == @"D:\root\src").Complete(remaining);

        pane.RefreshError.Should().BeNull();
        pane.SelectedEntry!.Value.FullPath.Should().Be(@"D:\root\src\rep2");
    }

    [Fact]
    public void Refresh_FilteredMoveRespectsUserCursorMovementBetweenResponses()
    {
        var nav = new DirectoryNavigation(@"D:\root");
        nav.InitialRead.Complete(new([new("dst", true), new("src", true)]));
        var pane = nav.Active;
        nav.Execute(Expand, 10).ReadRequest!.Complete(new([]));
        nav.Execute(Down, 10);
        nav.Execute(Expand, 10).ReadRequest!.Complete(new([new("rep1", true), new("rep2", true), new("rep3", true)]));

        pane.AppendFilterText("r", 10).Should().BeTrue();
        pane.SelectedEntry!.Value.FullPath.Should().Be(@"D:\root\src\rep1");

        var rename = new PathRename(@"D:\root\src\rep1", @"D:\root\dst\rep1");
        var scope = new RefreshScope(new([@"D:\root\src", @"D:\root\dst"], pane.CaptureAnchor(),
            RefreshSelectionKind.KeepPositionAfterRemoval, RenamedPath: rename));
        pane.ApplyPathRewrites(new PathRewriteIndex([rename]));
        var reads = pane.PrepareSilentRefresh(scope, _ => { });
        var source = reads.Single(r => r.Path == @"D:\root\src");
        var destination = reads.Single(r => r.Path == @"D:\root\dst");

        pane.AppendFilterText("e", 10).Should().BeTrue();
        source.Complete(new([new("rep2", true), new("rep3", true)]));
        pane.SelectedEntry!.Value.FullPath.Should().Be(@"D:\root\src\rep2");

        // User explicitly moves cursor to rep3 before destination refreshes -> must stay on rep3
        nav.Execute(Down, 10);
        pane.SelectedEntry!.Value.FullPath.Should().Be(@"D:\root\src\rep3");

        destination.Complete(new([new("rep1", true)]));
        pane.SelectedEntry!.Value.FullPath.Should().Be(@"D:\root\src\rep3");
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    public void Refresh_MoveWhileReopeningReconcilesHiddenMarkBeforeListing(bool pending, bool failed, bool otherRoot)
    {
        var nav = new DirectoryNavigation(@"X:\");
        var listing = new DirectoryListing([new("dst", true), new("src", true)]);
        nav.InitialRead.Complete(listing);
        var pane = nav.Active;
        nav.Execute(Down, 10);
        nav.Execute(Expand, 10).ReadRequest!.Complete(new([new("item", false)]));
        nav.Execute(Down, 10);
        nav.Execute(ToggleMark, 10);
        nav.Execute(Up, 10);
        nav.Execute(Collapse, 10);
        var mark = pane.GetMarksSnapshot().Single();
        var rename = new PathRename(mark.NormalizedPath, @"X:\dst\item");
        var scope = new RefreshScope(new([@"X:\src", @"X:\dst"], pane.CaptureAnchor(), RenamedPath: rename));
        var read = pane.OpenPath(otherRoot ? @"Y:\" : pane.Path);
        if (!pending)
            read.Complete(listing);

        pane.ApplyPathRewrites(scope.Rewrites!);
        pane.PrepareSilentRefresh(scope, _ => { }).Should().BeEmpty();
        if (pending)
            read.Complete(failed ? DirectoryListing.Failure(DirectoryReadError.AccessDenied) : listing);

        if (otherRoot)
            pane.HasMarks.Should().BeFalse();
        else
            pane.GetMarksSnapshot().Should().Equal(mark with { NormalizedPath = rename.NewPath });
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Refresh_MoveIntoReopeningRootKeepsMarkUntilFreshListing(bool alreadyVisible, bool refreshFails)
    {
        var nav = new DirectoryNavigation(@"X:\");
        var before = new DirectoryListing([new("src", true)]);
        var after = new DirectoryListing([new("src", true), new("item", false)]);
        nav.InitialRead.Complete(before);
        nav.Execute(Expand, 10).ReadRequest!.Complete(new([new("item", false)]));
        nav.Execute(Down, 10);
        nav.Execute(ToggleMark, 10);
        nav.Execute(Up, 10);
        nav.Execute(Collapse, 10);
        var pane = nav.Active;
        var mark = pane.GetMarksSnapshot().Single();
        var rename = new PathRename(mark.NormalizedPath, @"X:\item");
        var scope = new RefreshScope(new([@"X:\src", pane.Path], pane.CaptureAnchor(), RenamedPath: rename));
        var followUps = new List<DirectoryReadRequest>();
        var pending = pane.OpenPath(pane.Path);
        pane.PrepareSilentRefresh(scope, followUps.Add).Should().BeEmpty();

        pending.Complete(alreadyVisible ? after : before);

        var moved = mark with { NormalizedPath = rename.NewPath };
        pane.GetMarksSnapshot().Should().Equal(moved);
        var refresh = followUps.Single();
        refresh.Path.Should().Be(pane.Path);
        refresh.Complete(refreshFails ? DirectoryListing.Failure(DirectoryReadError.AccessDenied) : after);

        pane.GetMarksSnapshot().Should().Equal(moved);
        if (refreshFails)
            pane.RefreshError.Should().Be(DirectoryReadError.AccessDenied);
        else
            pane.IsMarked(pane.EntryAt(1)).Should().BeTrue();
    }

    [Fact]
    public void Refresh_ReopeningRootDoesNotRedirectMarkAddedAfterMoveStarted()
    {
        var nav = new DirectoryNavigation(@"X:\");
        var listing = new DirectoryListing([new("folder", true), new("item", false)]);
        nav.InitialRead.Complete(listing);
        var pane = nav.Active;
        nav.Execute(Down, 10);
        nav.Execute(ToggleMark, 10);
        var scope = new RefreshScope(new([pane.Path], pane.CaptureAnchor(),
            RenamedPath: new PathRename(@"X:\item", @"X:\folder\item")));
        nav.Execute(ToggleMark, 10);
        nav.Execute(ToggleMark, 10);
        var replacement = pane.GetMarksSnapshot().Single();
        var pending = pane.OpenPath(pane.Path);
        var followUps = new List<DirectoryReadRequest>();

        pane.PrepareSilentRefresh(scope, followUps.Add);
        pending.Complete(listing);
        followUps.Single().Complete(listing);

        pane.GetMarksSnapshot().Should().Equal(replacement);
        pane.HiddenMarkCount.Should().Be(0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Refresh_MoveIntoCaseDistinctDirectoryMarksOnlyExactDestination(bool destinationFirst)
    {
        var nav = new DirectoryNavigation(@"X:\");
        nav.InitialRead.Complete(new([new("DST", true), new("dst", true), new("src", true)]));
        var pane = nav.Active;
        for (var i = 0; i < 2; i++)
        {
            nav.Execute(Expand, 10).ReadRequest!.Complete(new([new("item", false)]));
            nav.Execute(Down, 10);
            nav.Execute(Down, 10);
        }
        nav.Execute(Expand, 10).ReadRequest!.Complete(new([new("other", false)]));
        nav.Execute(Down, 10);
        nav.Execute(ToggleMark, 10);
        var scope = new RefreshScope(new([@"X:\src", @"X:\dst"],
            RenamedPath: new PathRename(@"X:\src\other", @"X:\dst\item2")));
        pane.ApplyPathRewrites(scope.Rewrites!);
        var reads = pane.PrepareSilentRefresh(scope, _ => { });
        foreach (var read in reads.OrderBy(r => (r.Path == @"X:\src") == destinationFirst))
            read.Complete(read.Path == @"X:\src" ? new([]) : new([new("item", false), new("item2", false)]));

        pane.HiddenMarkCount.Should().Be(0);
        pane.IsMarked(pane.EntryAt(2)).Should().BeFalse();
        pane.IsMarked(pane.EntryAt(5)).Should().BeTrue();
        nav.Execute(Home, 10);
        for (var row = 0; row < 5; row++)
            nav.Execute(Down, 10);
        nav.Execute(ToggleMark, 10);
        pane.HasMarks.Should().BeFalse();
    }

    [Fact]
    public void Refresh_StaleDestinationExpansionDoesNotDiscardMovedMark()
    {
        var nav = new DirectoryNavigation(@"D:\root");
        nav.InitialRead.Complete(new([new("d", true), new("a", false)]));
        var pending = nav.Execute(Expand, 10).ReadRequest!;
        nav.Execute(Down, 10);
        nav.Execute(ToggleMark, 10);
        var pane = nav.Active;
        var mark = pane.GetMarksSnapshot().Single();
        var rename = new PathRename(mark.NormalizedPath, @"D:\root\d\a");
        var scope = new RefreshScope(new([pane.Path, pending.Path], RenamedPath: rename));
        var followUps = new List<DirectoryReadRequest>();
        pane.ApplyPathRewrites(scope.Rewrites!);
        var refresh = pane.PrepareSilentRefresh(scope, followUps.Add).Single();

        pending.Complete(new([]));
        var moved = mark with { NormalizedPath = rename.NewPath };
        pane.GetMarksSnapshot().Should().Equal(moved);
        refresh.Complete(new([new("d", true)]));
        followUps.Single().Complete(new([new("a", false)]));

        pane.GetMarksSnapshot().Should().Equal(moved);
        pane.IsMarked(pane.EntryAt(1)).Should().BeTrue();
    }

    [Fact]
    public void Refresh_DeleteUsesCursorShiftedByDelayedExpansion()
    {
        var nav = new DirectoryNavigation(@"D:\root");
        nav.InitialRead.Complete(new([new("sub", true), new("item", false), new("next", false)]));
        var pending = nav.Execute(Expand, 10).ReadRequest!;
        nav.Execute(Down, 10);
        var pane = nav.Active;
        var scope = new RefreshScope(new([pane.Path], pane.CaptureAnchor(), RefreshSelectionKind.KeepPositionAfterRemoval));
        var refresh = pane.PrepareSilentRefresh(scope, _ => { }).Single();

        pending.Complete(new([new("child", false)]));
        refresh.Complete(new([new("sub", true), new("next", false)]));

        pane.SelectedEntry!.Value.FullPath.Should().Be(@"D:\root\next");
    }

    [Fact]
    public void PathComparison_RespectsSegmentBoundaries()
    {
        PathComparison.IsSameOrDescendant(@"D:\Work", @"D:\Work").Should().BeTrue();
        PathComparison.IsSameOrDescendant(@"D:\Work\Sub", @"D:\Work").Should().BeTrue();
        PathComparison.IsSameOrDescendant(@"D:\Work2", @"D:\Work").Should().BeFalse();

        PathComparison.TryRewritePrefix(@"D:\Work\Sub\Deep", @"D:\Work", @"D:\Projects", out var rewritten)
            .Should().BeTrue();
        rewritten.Should().Be(@"D:\Projects\Sub\Deep");

        PathComparison.TryRewritePrefix(@"D:\Work2\Sub", @"D:\Work", @"D:\Projects", out var untouched)
            .Should().BeFalse();
        untouched.Should().Be(@"D:\Work2\Sub");
    }

    [Fact]
    public async Task Refresh_InsertionAndDeletionBeforeExpandedBranchPreservesExpansionAndKeepsOldFrameUntilDataArrives()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [@"D:\Work"] = new([new("Beta", true), new("Folder", true), new("z.txt", false)]),
            [@"D:\Work\Folder"] = new([new("child1.txt", false), new("child2.txt", false)])
        };
        var posted = new Queue<Action>();
        var changes = 0;
        using var session = new NavigationSession(@"D:\Work", (p, _) => fs[p]);
        session.Resize(20);
        await session.StartAsync(posted.Enqueue, () => changes++);
        Drain(posted);

        // Expand Folder in Left pane
        await session.ExecuteAsync(Down); // Folder
        await session.ExecuteAsync(Expand);
        Drain(posted);
        session.Left.EntryCount.Should().Be(5); // Beta, ▾ Folder, child1, child2, z.txt

        // Insert Alpha before Folder on disk and start silent refresh
        fs[@"D:\Work"] = new([new("Alpha", true), new("Beta", true), new("Folder", true), new("z.txt", false)]);
        var anchor = session.Left.CaptureAnchor();
        var changesBefore = changes;

        var refreshTask = session.RefreshAfterOperationAsync(new OperationRefreshPlan(
            [@"D:\Work"],
            OriginAnchor: anchor,
            SelectionKind: RefreshSelectionKind.SelectName,
            TargetParentPath: @"D:\Work",
            TargetEntryName: "Alpha"));
        await refreshTask;

        // Before UI drains posted callback, old frame is completely untouched!
        session.Left.LoadingPath.Should().BeNull();
        session.Left.VisibleListing.Should().NotBeNull();
        session.Left.EntryCount.Should().Be(5);
        changes.Should().Be(changesBefore);

        // Drain UI callbacks -> both panes updated, Folder still expanded at new index, Left selects Alpha!
        Drain(posted);
        session.Left.EntryCount.Should().Be(6);
        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be("Alpha");
        session.Left.EntryAt(2).Entry.Name.Should().Be("Folder");
        session.Left.EntryAt(2).IsExpanded.Should().BeTrue();
        session.Left.EntryAt(3).Entry.Name.Should().Be("child1.txt");
        session.Right.EntryCount.Should().Be(4);
        session.Active.Should().BeSameAs(session.Left);

        // Delete Alpha and Beta before Folder -> Folder shifts back to index 0, still expanded!
        fs[@"D:\Work"] = new([new("Folder", true), new("z.txt", false)]);
        var removeAnchor = session.Left.CaptureAnchor();
        await session.RefreshAfterOperationAsync(new OperationRefreshPlan(
            [@"D:\Work"],
            OriginAnchor: removeAnchor,
            SelectionKind: RefreshSelectionKind.KeepPositionAfterRemoval));
        Drain(posted);

        session.Left.EntryCount.Should().Be(4); // ▾ Folder, child1, child2, z.txt
        session.Left.EntryAt(0).Entry.Name.Should().Be("Folder");
        session.Left.EntryAt(0).IsExpanded.Should().BeTrue();
        session.Left.EntryAt(1).Entry.Name.Should().Be("child1.txt");
    }

    [Fact]
    public async Task Refresh_RenamingAncestorRewritesChildPanePathWithoutAffectingSiblingPrefix()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [@"D:\"] = new([new("Work", true), new("Work2", true)]),
            [@"D:\Work"] = new([new("Sub", true)]),
            [@"D:\Work\Sub"] = new([new("doc.txt", false)]),
            [@"D:\Work2"] = new([new("other.txt", false)])
        };
        var posted = new Queue<Action>();
        using var session = new NavigationSession(@"D:\", (p, _) => fs[p]);
        session.Resize(20);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        // Left pane -> D:\Work\Sub; Right pane -> D:\Work2
        await session.ExecuteAsync(Open); // D:\Work
        Drain(posted);
        await session.ExecuteAsync(Open); // D:\Work\Sub
        Drain(posted);
        await session.ExecuteAsync(SwitchPane);
        await session.ExecuteAsync(Down); // Work2
        await session.ExecuteAsync(Open); // D:\Work2
        Drain(posted);

        fs[@"D:\Projects\Sub"] = fs[@"D:\Work\Sub"];
        await session.RefreshAfterOperationAsync(new OperationRefreshPlan(
            [@"D:\"],
            RenamedPath: new PathRename(@"D:\Work", @"D:\Projects")));
        Drain(posted);

        session.Left.Path.Should().Be(@"D:\Projects\Sub");
        session.Left.EntryAt(0).ParentPath.Should().Be(@"D:\Projects\Sub");
        session.Right.Path.Should().Be(@"D:\Work2");
    }

    [Fact]
    public async Task Refresh_DeletingAncestorNavigatesAffectedPaneToNearestSurvivingParent()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [@"D:\"] = new([new("Work", true), new("Keep", true)]),
            [@"D:\Work"] = new([new("Sub", true)]),
            [@"D:\Work\Sub"] = new([new("file.txt", false)])
        };
        var posted = new Queue<Action>();
        using var session = new NavigationSession(@"D:\", (p, _) => fs.TryGetValue(p, out var l) ? l : DirectoryListing.Failure(DirectoryReadError.ReadFailed));
        session.Resize(20);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        // Right pane enters D:\Work\Sub
        await session.ExecuteAsync(SwitchPane);
        await session.ExecuteAsync(Open);
        Drain(posted);
        await session.ExecuteAsync(Open);
        Drain(posted);
        await session.ExecuteAsync(SwitchPane);

        // Delete D:\Work
        fs.Remove(@"D:\Work\Sub");
        fs.Remove(@"D:\Work");
        fs[@"D:\"] = new([new("Keep", true)]);

        await session.RefreshAfterOperationAsync(new OperationRefreshPlan(
            [@"D:\"],
            DeletedPath: @"D:\Work"));
        Drain(posted);

        session.Right.Path.Should().Be(@"D:\");
        session.Right.EntryCount.Should().Be(1);
        session.Right.EntryAt(0).Entry.Name.Should().Be("Keep");
        session.Active.Should().BeSameAs(session.Left);
    }

    [Fact]
    public async Task Refresh_IgnoresStaleResponsesWhenBranchCollapsedOrPaneNavigatedAway()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [@"D:\Root"] = new([new("A", true), new("B", true)]),
            [@"D:\Root\A"] = new([new("a1.txt", false)]),
            [@"D:\Root\B"] = new([new("b1.txt", false)])
        };
        var posted = new Queue<Action>();
        using var session = new NavigationSession(@"D:\Root", (p, _) => fs[p]);
        session.Resize(20);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        // Expand A in Left pane
        await session.ExecuteAsync(Expand);
        Drain(posted);

        // Start refresh of D:\Root\A, but before its callback runs on UI, collapse A!
        fs[@"D:\Root\A"] = new([new("a1.txt", false), new("a2.txt", false)]);
        await session.RefreshAfterOperationAsync(new OperationRefreshPlan([@"D:\Root\A"]));
        await session.ExecuteAsync(Collapse);
        Drain(posted);

        session.Left.EntryCount.Should().Be(2); // Stale refresh did NOT re-expand A!

        // Start refresh of D:\Root, but before callback runs, navigate into B!
        fs[@"D:\Root"] = new([new("A", true), new("B", true), new("C", false)]);
        var staleRefresh = session.RefreshAfterOperationAsync(new OperationRefreshPlan([@"D:\Root"]));
        await staleRefresh;

        await session.ExecuteAsync(Down); // B
        await session.ExecuteAsync(Open); // navigates into D:\Root\B
        Drain(posted);

        session.Left.Path.Should().Be(@"D:\Root\B");
        session.Left.EntryCount.Should().Be(1);
        session.Left.EntryAt(0).Entry.Name.Should().Be("b1.txt");
    }

    [Fact]
    public async Task Refresh_PreservesUsersNewSelectionWhenUserMovedDuringOperation()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [@"D:\Root"] = new([new("a.txt", false), new("b.txt", false), new("c.txt", false)])
        };
        var posted = new Queue<Action>();
        using var session = new NavigationSession(@"D:\Root", (p, _) => fs[p]);
        session.Resize(20);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        // Anchor captured on a.txt
        var anchor = session.Left.CaptureAnchor();

        // User moves cursor to c.txt while operation is running
        await session.ExecuteAsync(Down);
        await session.ExecuteAsync(Down);
        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be("c.txt");

        // Operation adds new.txt and completes with SelectName("new.txt")
        fs[@"D:\Root"] = new([new("a.txt", false), new("b.txt", false), new("c.txt", false), new("new.txt", false)]);
        await session.RefreshAfterOperationAsync(new OperationRefreshPlan(
            [@"D:\Root"],
            OriginAnchor: anchor,
            SelectionKind: RefreshSelectionKind.SelectName,
            TargetParentPath: @"D:\Root",
            TargetEntryName: "new.txt"));
        Drain(posted);

        // Because user moved, their new selection c.txt is preserved!
        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be("c.txt");
    }

    [Fact]
    public async Task Refresh_ErrorKeepsExistingListVisibleAndAllowsRetry()
    {
        var fail = false;
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [@"D:\Root"] = new([new("a.txt", false), new("b.txt", false)])
        };
        var posted = new Queue<Action>();
        using var session = new NavigationSession(@"D:\Root", (p, _) =>
            fail ? DirectoryListing.Failure(DirectoryReadError.AccessDenied) : fs[p]);
        session.Resize(20);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        fail = true;
        await session.RefreshAfterOperationAsync(new OperationRefreshPlan([@"D:\Root"]));
        Drain(posted);

        session.Left.RefreshError.Should().Be(DirectoryReadError.AccessDenied);
        session.Left.EntryCount.Should().Be(2); // List remained visible!

        // Local cursor movement does NOT hide RefreshError!
        await session.ExecuteAsync(Down);
        session.Left.RefreshError.Should().Be(DirectoryReadError.AccessDenied);

        fail = false;
        fs[@"D:\Root"] = new([new("a.txt", false), new("b.txt", false), new("c.txt", false)]);
        await session.ExecuteAsync(Refresh);
        Drain(posted);

        session.Left.RefreshError.Should().BeNull();
        session.Left.EntryCount.Should().Be(3);
    }

    [Fact]
    public async Task Refresh_MovingExpandedBranchToAnotherParentDoesNotCorruptSiblingWithSameName()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [@"D:\A"] = new([new("old", true), new("other", true)]),
            [@"D:\A\old"] = new([new("from-old.txt", false)]),
            [@"D:\A\other"] = new([new("from-other.txt", false)]),
            [@"D:\B"] = new([])
        };
        var posted = new Queue<Action>();
        using var session = new NavigationSession(@"D:\A", (p, _) => fs[p]);
        session.Resize(20);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        // Expand BOTH 'old' and 'other' in Left pane
        await session.ExecuteAsync(Expand); // expand old
        Drain(posted);
        await session.ExecuteAsync(Down); // from-old.txt
        await session.ExecuteAsync(Down); // other
        await session.ExecuteAsync(Expand); // expand other
        Drain(posted);

        // Move D:\A\old -> D:\B\other (cross-parent move whose new name collides with sibling 'other'!)
        fs[@"D:\A"] = new([new("other", true)]);
        fs[@"D:\B"] = new([new("other", true)]);
        fs[@"D:\B\other"] = fs[@"D:\A\old"];

        await session.RefreshAfterOperationAsync(new OperationRefreshPlan(
            [@"D:\A", @"D:\B"],
            RenamedPath: new PathRename(@"D:\A\old", @"D:\B\other")));
        Drain(posted);

        // D:\A\other MUST retain 'from-other.txt' and NEVER show 'from-old.txt'!
        session.Left.EntryCount.Should().Be(2);
        session.Left.EntryAt(0).Entry.Name.Should().Be("other");
        session.Left.EntryAt(1).Entry.Name.Should().Be("from-other.txt");
        session.Left.EntryAt(1).FullPath.Should().Be(@"D:\A\other\from-other.txt");
    }

    [Fact]
    public async Task Refresh_DefersAndReplaysWhenOperationCompletesDuringPendingReadOrBranchLoad()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [@"D:\Root"] = new([new("Sub", true)]),
            [@"D:\Root\Sub"] = new([new("stale.txt", false)])
        };
        var posted = new Queue<Action>();
        using var session = new NavigationSession(@"D:\Root", (p, _) => fs[p]);
        session.Resize(20);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        // Start navigating into D:\Root\Sub (read already produced stale.txt, queued in posted!)
        await session.ExecuteAsync(Open);

        // Before Open completes on UI, an operation deletes stale.txt and adds fresh.txt!
        fs[@"D:\Root\Sub"] = new([new("fresh.txt", false)]);
        await session.RefreshAfterOperationAsync(new OperationRefreshPlan([@"D:\Root\Sub"]));

        // Drain UI queue: Open completes with stale.txt AND immediately schedules deferred refresh -> fresh.txt!
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            Drain(posted);
            if (session.Left.EntryCount == 1 && session.Left.EntryAt(0).Entry.Name == "fresh.txt")
                break;
            await Task.Delay(10);
        }

        session.Left.Path.Should().Be(@"D:\Root\Sub");
        session.Left.EntryAt(0).Entry.Name.Should().Be("fresh.txt");
    }

    [Fact]
    public async Task Refresh_PartialDeletionOfNestedSubtreeMovesOpenPaneToSurvivingParent()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [@"D:\"] = new([new("A", true)]),
            [@"D:\A"] = new([new("B", true), new("keep.txt", false)]),
            [@"D:\A\B"] = new([new("gone.txt", false)])
        };
        var posted = new Queue<Action>();
        using var session = new NavigationSession(@"D:\", (p, _) => fs.TryGetValue(p, out var l) ? l : DirectoryListing.Failure(DirectoryReadError.ReadFailed));
        session.Resize(20);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        // Right pane enters D:\A\B
        await session.ExecuteAsync(SwitchPane);
        await session.ExecuteAsync(Open);
        Drain(posted);
        await session.ExecuteAsync(Open);
        Drain(posted);
        await session.ExecuteAsync(SwitchPane);

        // Partial delete of D:\A deleted D:\A\B before stopping!
        fs.Remove(@"D:\A\B");
        fs[@"D:\A"] = new([new("keep.txt", false)]);

        await session.RefreshAfterOperationAsync(new OperationRefreshPlan(
            [@"D:\", @"D:\A"],
            DeletedPaths: [@"D:\A\B"]));
        Drain(posted);

        session.Right.Path.Should().Be(@"D:\A");
        session.Right.EntryCount.Should().Be(1);
        session.Right.EntryAt(0).Entry.Name.Should().Be("keep.txt");
    }

    [Fact]
    public async Task Refresh_MoveAboveCursorPreservesNewSelectionAndScreenRowInBothPanes()
    {
        var root = new DirectoryListing([new("alpha", true), new("old", true), new("keep.txt", false),
            new("second.txt", false), new("third.txt", false), new("zlast.txt", false)]);
        var posted = new Queue<Action>();
        using var session = new NavigationSession(@"D:\A", (path, _) => path == @"D:\A" ? root
            : new DirectoryListing([new("a", false), new("b", false), new("c", false)]));
        session.Resize(3); // 1 row for [..] + 2 visible entry rows
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);
        await session.ExecuteAsync(Down);
        await session.ExecuteAsync(Expand);
        Drain(posted);
        var anchor = session.Left.CaptureAnchor();

        for (var i = 0; i < 2; i++)
        {
            if (i == 1)
            {
                await session.ExecuteAsync(Down);
                await session.ExecuteAsync(Expand);
                Drain(posted);
            }
            for (var j = 0; j < 4; j++)
                await session.ExecuteAsync(Down);
            await session.ExecuteAsync(SwitchPane);
        }

        root = new DirectoryListing(root.Entries.RemoveAt(1));
        await session.RefreshAfterOperationAsync(new OperationRefreshPlan([@"D:\A", @"D:\B"], anchor,
            RefreshSelectionKind.KeepPositionAfterRemoval, RenamedPath: new PathRename(@"D:\A\old", @"D:\B\old")));
        Drain(posted);

        foreach (var pane in new[] { session.Left, session.Right })
        {
            pane.SelectedEntry!.Value.FullPath.Should().Be(@"D:\A\keep.txt");
            (pane.Cursor - pane.Top).Should().Be(1);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Refresh_RereadsExpandedChildAndIgnoresSupersededResponses(bool stillLoading)
    {
        var name = "before.txt";
        var posted = new Queue<Action>();
        using var session = new NavigationSession(@"D:\Root", (path, _) => path == @"D:\Root"
            ? new DirectoryListing([new("sub", true)]) : new DirectoryListing([new(name, false)]));
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);
        await session.ExecuteAsync(Expand);
        if (!stillLoading)
        {
            Drain(posted);
            await session.ExecuteAsync(Refresh);
        }
        var stale = posted.ToArray();
        posted.Clear();
        name = "after.txt";
        await session.ExecuteAsync(Refresh);
        Drain(posted);
        foreach (var action in stale) action();

        session.Left.EntryAt(1).FullPath.Should().Be(@"D:\Root\sub\after.txt");
        session.Right.EntryCount.Should().Be(1);
    }

    [Fact]
    public void RefreshScope_IndexesSurvivingParentsAndFindsHighestDeletedAncestor()
    {
        var deleted = Enumerable.Range(0, 5000).Select(i => $@"D:\work\gone\child{i}").Append(@"D:\work\gone").ToArray();
        var scope = new RefreshScope(new OperationRefreshPlan([.. deleted, @"E:\other\"], DeletedPaths: deleted));

        scope.Affects(@"d:\WORK").Should().BeTrue();
        scope.Affects(@"D:\work\gone").Should().BeFalse();
        scope.Affects(@"E:\other").Should().BeTrue();
        scope.FindDeletedAncestor(@"D:\work\gone\child77\nested").Should().Be(@"D:\work\gone");
        scope.FindDeletedAncestor(@"D:\work\gone2").Should().BeNull();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Refresh_FailedOpenKeepsNewFolderAndUserSelection(bool openCompletesFirst)
    {
        var nav = new DirectoryNavigation(@"D:\root");
        nav.InitialRead.Complete(new([new("locked", true)]));
        var pane = nav.Active;
        var scope = new RefreshScope(new([pane.Path], pane.CaptureAnchor(), RefreshSelectionKind.SelectName,
            pane.Path, "added"));
        var refresh = pane.PrepareSilentRefresh(scope, _ => throw new InvalidOperationException()).Single();
        var open = nav.Execute(Open, 10).ReadRequest!;
        var updated = new DirectoryListing([new("added", true), new("locked", true)]);

        if (openCompletesFirst)
            open.Complete(DirectoryListing.Failure(DirectoryReadError.AccessDenied));
        refresh.Complete(updated);
        if (!openCompletesFirst)
            open.Complete(DirectoryListing.Failure(DirectoryReadError.AccessDenied));

        pane.OpenError.Should().Be(DirectoryReadError.AccessDenied);
        pane.VisibleListing.Should().BeSameAs(updated);
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("locked");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Rename_RestartsPendingExpansionOrRefreshAndRejectsLateOldResult(bool loading)
    {
        var nav = new DirectoryNavigation(@"D:\root");
        nav.InitialRead.Complete(new([new("old", true)]));
        var pane = nav.Active;
        var followUps = new List<DirectoryReadRequest>();
        SetFollowUpEnqueuer(pane, followUps);
        var old = nav.Execute(Expand, 10).ReadRequest!;
        if (!loading)
        {
            old.Complete(new([new("initial", false)]));
            old = pane.PrepareSilentRefresh(new(new([old.Path])), followUps.Add).Single();
        }

        var rename = new PathRename(old.Path, @"D:\root\renamed");
        pane.ApplyPathRewrites(new PathRewriteIndex([rename]));
        var parent = pane.PrepareSilentRefresh(new(new([pane.Path], RenamedPath: rename)), followUps.Add).Single();
        parent.Complete(new([new("renamed", true)]));
        old.Complete(new([new("stale", false)])).Should().BeFalse();
        old.IsCancelled.Should().BeTrue();
        var restarted = followUps.Single();
        restarted.Path.Should().Be(rename.NewPath);
        restarted.Complete(new([new("fresh", false)]));
        pane.EntryAt(1).FullPath.Should().Be(@"D:\root\renamed\fresh");
    }

    [Fact]
    public void Rename_RejectsOldBranchResultDeferredDuringFailedOpen()
    {
        var nav = new DirectoryNavigation(@"D:\root");
        nav.InitialRead.Complete(new([new("old", true)]));
        var pane = nav.Active;
        var followUps = new List<DirectoryReadRequest>();
        var old = nav.Execute(Expand, 10).ReadRequest!;
        var open = nav.Execute(Open, 10).ReadRequest!;
        var rename = new PathRename(old.Path, @"D:\root\renamed");
        var redirected = pane.PrepareSilentRefresh(new(new([pane.Path], RenamedPath: rename)), followUps.Add).Single();
        old.Complete(new([new("stale", false)]));

        open.IsCancelled.Should().BeTrue();
        redirected.Complete(DirectoryListing.Failure(DirectoryReadError.AccessDenied));
        pane.OpenError.Should().Be(DirectoryReadError.AccessDenied);

        old.IsCancelled.Should().BeTrue();
        followUps.Single(r => r.Path == pane.Path).Complete(new([new("renamed", true)]));
        followUps.Single(r => r.Path == rename.NewPath).Complete(new([new("fresh", false)]));
        pane.EntryAt(1).FullPath.Should().Be(@"D:\root\renamed\fresh");
    }

    [Theory]
    [InlineData("DIR", "upper")]
    [InlineData("dir", "lower")]
    [InlineData("Dir", null)]
    public void Refresh_NeverRebindsTwoBranchesToSameSurvivingDirectory(string survivor, string? expectedChild)
    {
        var nav = new DirectoryNavigation(@"D:\root");
        nav.InitialRead.Complete(new([new("DIR", true), new("dir", true)]));
        nav.Execute(Expand, 10).ReadRequest!.Complete(new([new("upper", false)]));
        nav.Execute(Down, 10);
        nav.Execute(Down, 10);
        nav.Execute(Expand, 10).ReadRequest!.Complete(new([new("lower", false)]));

        var root = nav.Active.PrepareFullRefresh().Single(request => request.Path == nav.Active.Path);
        root.Complete(new([new(survivor, true)]));

        nav.Active.EntryCount.Should().Be(expectedChild is null ? 1 : 2);
        if (expectedChild is not null)
            nav.Active.EntryAt(1).FullPath.Should().Be(Path.Combine(nav.Active.Path, survivor, expectedChild));
    }

    [Fact]
    public void Rename_AncestorRestartsPendingGrandchildReadAtItsNewPath()
    {
        var nav = new DirectoryNavigation(@"D:\root");
        nav.InitialRead.Complete(new([new("old", true)]));
        var followUps = new List<DirectoryReadRequest>();
        SetFollowUpEnqueuer(nav.Active, followUps);
        nav.Execute(Expand, 10).ReadRequest!.Complete(new([new("child", true)]));
        nav.Execute(Down, 10);
        var old = nav.Execute(Expand, 10).ReadRequest!;

        nav.Active.ApplyPathRewrites(new PathRewriteIndex([new(@"D:\root\old", @"D:\root\new")]));

        old.IsCancelled.Should().BeTrue();
        var restarted = followUps.Single();
        restarted.Path.Should().Be(@"D:\root\new\child");
        restarted.Complete(new([new("fresh", false)]));
        nav.Active.EntryAt(2).FullPath.Should().Be(@"D:\root\new\child\fresh");
    }

    [Fact]
    public void Refresh_RenameAndCreateKeepCaseDistinctBranchesAndSelectionSeparate()
    {
        var nav = new DirectoryNavigation(@"D:\root");
        var root = new DirectoryListing([new("DIR", true), new("dir", true)]);
        nav.InitialRead.Complete(root);
        var pane = nav.Active;
        var children = new DirectoryListing([new("file", false)]);
        nav.Execute(Expand, 10).ReadRequest!.Complete(children);
        nav.Execute(Down, 10);
        nav.Execute(Down, 10);
        nav.Execute(Expand, 10).ReadRequest!.Complete(children);
        nav.Execute(Down, 10);
        foreach (var request in pane.PrepareFullRefresh())
            request.Complete(request.Path == pane.Path ? root : children);

        pane.EntryAt(1).FullPath.Should().Be(@"D:\root\DIR\file");
        pane.SelectedEntry!.Value.FullPath.Should().Be(@"D:\root\dir\file");

        var create = new RefreshScope(new([@"D:\root\dir"], pane.CaptureAnchor(), RefreshSelectionKind.SelectName,
            @"D:\root\dir", "NEW"));
        foreach (var request in pane.PrepareSilentRefresh(create, _ => { }))
            request.Complete(request.Path == @"D:\root\dir" ? new([new("new", true), new("NEW", true)]) : children);
        pane.SelectedEntry!.Value.FullPath.Should().Be(@"D:\root\dir\NEW");

        var rename = new PathRename(@"D:\root\dir", @"D:\root\renamed");
        pane.ApplyPathRewrites(new PathRewriteIndex([rename]));
        var parent = pane.PrepareSilentRefresh(new(new([pane.Path], RenamedPath: rename)), _ => { }).Single();
        parent.Complete(new([new("renamed", true), new("DIR", true)]));
        pane.SelectedEntry!.Value.FullPath.Should().Be(@"D:\root\renamed\NEW");
        pane.EntryAt(1).FullPath.Should().Be(@"D:\root\DIR\file");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Rename_RedirectsPendingTransitionAndIgnoresReusedOldName(bool parent)
    {
        var nav = new DirectoryNavigation(parent ? @"D:\root\old\child" : @"D:\root");
        nav.InitialRead.Complete(new([new("old", true)]));
        var pane = nav.Active;
        var stale = nav.Execute(parent ? Parent : Open, 10).ReadRequest!;
        var rename = new PathRename(@"D:\root\old", @"D:\root\new");
        var redirected = pane.PrepareSilentRefresh(new(new([@"D:\root"], RenamedPath: rename)), _ => { }).Single();

        stale.Complete(new([new("other", false)])).Should().BeFalse();
        pane.LoadingPath.Should().Be(rename.NewPath);
        redirected.Path.Should().Be(rename.NewPath);
        redirected.Complete(new([new("alpha", true), new("child", true)]));

        pane.Path.Should().Be(rename.NewPath);
        pane.EntryAt(0).FullPath.Should().Be(@"D:\root\new\alpha");
        pane.SelectedEntry!.Value.Entry.Name.Should().Be(parent ? "child" : "alpha");
    }

    [Fact]
    public void Refresh_CaseDistinctRootKeepsExpandedChildAfterRenameAndDeletion()
    {
        var nav = new DirectoryNavigation(@"D:\root\DIR");
        var listing = new DirectoryListing([new("sub", true)]);
        nav.InitialRead.Complete(listing);
        nav.Execute(Expand, 10).ReadRequest!.Complete(new([new("other", false)]));
        var pane = nav.Active;
        var rename = new PathRename(@"D:\root\dir\sub", @"D:\root\dir\new");

        pane.ApplyPathRewrites(new PathRewriteIndex([rename])).Should().BeFalse();
        var refresh = pane.PrepareSilentRefresh(new(new([@"D:\root\dir"], RenamedPath: rename)), _ => { });
        pane.EntryAt(1).FullPath.Should().Be(@"D:\root\DIR\sub\other");
        foreach (var request in refresh)
            request.Complete(listing);
        pane.EntryAt(1).FullPath.Should().Be(@"D:\root\DIR\sub\other");

        pane.PrepareSilentRefresh(new(new([@"D:\root"], DeletedPath: @"D:\root\dir")), _ => { })
            .Should().BeEmpty();
        pane.Path.Should().Be(@"D:\root\DIR");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Refresh_UpdatesPendingFallbackWhenParentChanges(bool renameParent)
    {
        var nav = new DirectoryNavigation(@"D:\root\old");
        nav.InitialRead.Complete(new([]));
        var pane = nav.Active;
        var stale = pane.PrepareSilentRefresh(new(new([@"D:\root"], DeletedPath: pane.Path)), _ => { }).Single();
        var rename = renameParent ? new PathRename(@"D:\root", @"D:\other") : null;
        if (rename is not null)
            pane.ApplyPathRewrites(new PathRewriteIndex([rename]));
        var current = pane.PrepareSilentRefresh(
            new(new([renameParent ? @"D:\" : @"D:\root"], RenamedPath: rename)), _ => { }).Single();

        stale.Complete(new([new("sibling", true)])).Should().BeFalse();
        current.Path.Should().Be(renameParent ? @"D:\other" : @"D:\root");
        current.Complete(new([new("new", true), new("sibling", true)]));
        pane.Path.Should().Be(current.Path);
        pane.EntryAt(0).Entry.Name.Should().Be("new");
    }

    [Fact]
    public void CollapseAll_CancelsDescendantRefreshWhileKeepingRootRefreshActive()
    {
        var nav = new DirectoryNavigation(@"D:\root");
        nav.InitialRead.Complete(new([new("src", true), new("README.md", false)]));
        var pane = nav.Active;
        nav.Execute(Expand, 10).ReadRequest!.Complete(new([new("App", true)]));
        nav.Execute(Down, 10);
        nav.Execute(Expand, 10).ReadRequest!.Complete(new([new("Program.cs", false)]));
        nav.Execute(Down, 10); // Program.cs

        var refreshes = pane.PrepareSilentRefresh(
            new RefreshScope(new([@"D:\root", @"D:\root\src", @"D:\root\src\App"])),
            _ => { });
        var rootRefresh = refreshes.Single(r => r.Path == @"D:\root");
        var srcRefresh = refreshes.Single(r => r.Path == @"D:\root\src");
        var appRefresh = refreshes.Single(r => r.Path == @"D:\root\src\App");

        nav.Execute(CollapseAll, 10);

        rootRefresh.IsCancelled.Should().BeFalse();
        srcRefresh.IsCancelled.Should().BeTrue();
        appRefresh.IsCancelled.Should().BeTrue();
        srcRefresh.Complete(new([new("App", true), new("late.cs", false)])).Should().BeFalse();
        appRefresh.Complete(new([new("late2.cs", false)])).Should().BeFalse();

        rootRefresh.Complete(new([new("src", true), new("new.txt", false), new("README.md", false)])).Should().BeTrue();
        pane.EntryCount.Should().Be(3);
        pane.EntryAt(0).IsExpanded.Should().BeFalse();
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("src");
    }

    private static void Drain(Queue<Action> posted)
    {
        while (posted.Count > 0)
            posted.Dequeue()();
    }
}
