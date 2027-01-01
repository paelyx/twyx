using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Application.Operations.Batch;
using Paelyx.Twyx.Application.Operations.Clipboard;
using Paelyx.Twyx.Application.Paths;
using Xunit;
using static Paelyx.Twyx.Application.Navigation.NavigationCommand;

namespace Paelyx.Twyx.Host.Tests.Application.Operations;

public class BatchOperationPlannerTests
{
    [Fact]
    public async Task Snapshot_ControlExampleDeduplicatesAncestorsAvoidsPrefixCollisionAndExcludesCursor()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [@"C:\work"] = new([new("src", true), new("src-old", true), new("notes.txt", false)]),
            [@"C:\work\src"] = new([new("a.cs", false)])
        };
        var posted = new Queue<Action>();
        using var session = new NavigationSession(@"C:\work", (p, _) => fs[p]);
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        // Mark src, expand src, mark a.cs, collapse src, mark src-old, move cursor to notes.txt (unmarked)
        await session.ExecuteAsync(ToggleMark); // src
        await session.ExecuteAsync(Expand);
        Drain(posted);
        await session.ExecuteAsync(Down); // a.cs
        await session.ExecuteAsync(ToggleMark);
        await session.ExecuteAsync(Up); // src
        await session.ExecuteAsync(Collapse);
        await session.ExecuteAsync(Down); // src-old
        await session.ExecuteAsync(ToggleMark);
        await session.ExecuteAsync(Down); // notes.txt (cursor here, unmarked)

        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be("notes.txt");
        var snapshot = FileOperationWorkflow.PlanTransfer(session, FileOperationKind.Copy).Batch!.Prepare();

        snapshot.TotalMarkCount.Should().Be(3);
        snapshot.HiddenMarkCount.Should().Be(1);
        snapshot.EffectiveTargetCount.Should().Be(2);
        snapshot.CoveredDescendantCount.Should().Be(1);
        snapshot.HasHiddenMarks.Should().BeTrue();
        snapshot.BaseDestinationDirectory.Should().Be(@"C:\work");

        snapshot.EffectiveTargets.Select(t => t.SourcePath).Should().Equal(@"C:\work\src", @"C:\work\src-old");
        snapshot.AllMarks.Select(m => m.NormalizedPath).Should().NotContain(@"C:\work\notes.txt");

        var srcTarget = snapshot.EffectiveTargets[0];
        srcTarget.CoveredMarks.Should().Contain(m => m.IsHidden);
        srcTarget.CoveredMarks.Select(m => (m.NormalizedPath, m.IsHidden)).Should().Equal(
            (@"C:\work\src", false),
            (@"C:\work\src\a.cs", true));

        var srcOldTarget = snapshot.EffectiveTargets[1];
        srcOldTarget.CoveredMarks.Should().NotContain(m => m.IsHidden);
        srcOldTarget.CoveredMarks.Select(m => m.NormalizedPath).Should().Equal(@"C:\work\src-old");

        // Snapshot is immutable: clearing marks or navigating afterward does not mutate it
        await session.ExecuteAsync(ClearMarks);
        snapshot.TotalMarkCount.Should().Be(3);
        snapshot.EffectiveTargetCount.Should().Be(2);
    }

    [Fact]
    public async Task Snapshot_WorksWhenCursorIsOnParentRowAndRequiresDirectoryReady()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [@"C:\work"] = new([new("a.txt", false)])
        };
        var posted = new Queue<Action>();
        using var session = new NavigationSession(@"C:\work", (p, _) => fs[p]);
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        await session.ExecuteAsync(ToggleMark); // a.txt
        await session.ExecuteAsync(Home); // [..]
        session.Left.IsParentSelected.Should().BeTrue();
        session.Left.IsReadyForEntryOperation.Should().BeFalse();
        session.Left.IsReadyForDirectoryOperation.Should().BeTrue();

        var moveSnap = FileOperationWorkflow.PlanTransfer(session, FileOperationKind.Move).Batch!.Prepare();
        moveSnap.EffectiveTargets.Select(t => t.SourcePath).Should().Equal(@"C:\work\a.txt");

        var delSnap = FileOperationWorkflow.PlanDeletion(session, FileOperationKind.DeletePermanently, recycleAvailable: true).Batch!.Prepare();
        delSnap.EffectiveTargets.Select(t => t.SourcePath).Should().Equal(@"C:\work\a.txt");

        var unavailable = FileOperationWorkflow.PlanDeletion(session, FileOperationKind.Recycle, recycleAvailable: false);
        unavailable.Single.Should().BeNull();
        unavailable.Batch.Should().BeNull();
    }

    [Fact]
    public async Task Workflow_PrioritizesMarksOnParentRowAndNeverFallsBackWhenDestinationIsLoading()
    {
        var posted = new Queue<Action>();
        using var session = new NavigationSession(@"X:\root", (_, _) => new DirectoryListing([new("d", true), new("a", false)]));
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);
        await session.ExecuteAsync(Down);
        await session.ExecuteAsync(ToggleMark);
        await session.ExecuteAsync(Home);

        var transfer = FileOperationWorkflow.PlanTransfer(session, FileOperationKind.Move);
        transfer.Single.Should().BeNull();
        transfer.Batch!.Prepare().EffectiveTargets.Single().SourcePath.Should().Be(@"X:\root\a");
        var deletion = FileOperationWorkflow.PlanDeletion(session, FileOperationKind.Recycle, true);
        deletion.Single.Should().BeNull();
        deletion.Batch!.Prepare().EffectiveTargets.Single().SourcePath.Should().Be(@"X:\root\a");

        await session.ExecuteAsync(Down);
        await session.ExecuteAsync(SwitchPane);
        await session.ExecuteAsync(Open);
        await session.ExecuteAsync(SwitchPane);
        session.Active.IsReadyForEntryOperation.Should().BeTrue();
        session.Inactive.IsReadyForDirectoryOperation.Should().BeFalse();
        var blocked = FileOperationWorkflow.PlanTransfer(session, FileOperationKind.Copy);
        blocked.Single.Should().BeNull();
        blocked.Batch.Should().BeNull();
        var copy = FileOperationWorkflow.PlanClipboard(session, FileOperationKind.Copy)!.Prepare();
        copy.EffectiveTargets.Should().ContainSingle().Which.SourcePath.Should().Be(@"X:\root\a");
        await session.ExecuteAsync(ClearMarks);
        var cut = FileOperationWorkflow.PlanClipboard(session, FileOperationKind.Move)!.Prepare();
        cut.EffectiveTargets.Should().ContainSingle().Which.SourcePath.Should().Be(@"X:\root\d");
        cut.AllMarks.Should().BeEmpty();
        await session.ExecuteAsync(Home);
        FileOperationWorkflow.PlanClipboard(session, FileOperationKind.Move).Should().BeNull();
        Drain(posted);
    }

    [Fact]
    public async Task Clipboard_EmptyDirectoryAllowsPasteButFailedRootDoesNot()
    {
        foreach (var failed in new[] { false, true })
        {
            using var session = new NavigationSession(@"X:\empty", (_, _) =>
                failed ? DirectoryListing.Failure(DirectoryReadError.AccessDenied) : new DirectoryListing([]));
            var posted = new Queue<Action>();
            await session.StartAsync(posted.Enqueue, () => { });
            Drain(posted);
            FileOperationWorkflow.PlanClipboard(session, FileOperationKind.Copy).Should().BeNull();
            (PasteDestination.Capture(session)?.Path).Should().Be(failed ? null : @"X:\empty");
        }
    }

    [Fact]
    public async Task Clipboard_TargetStaysAtRootThroughFilteringAndRejectsLateTabResults()
    {
        var posted = new Queue<Action>();
        using var session = new NavigationSession(@"X:\root", (_, _) => new DirectoryListing([new("folder", true)]));
        PasteDestination.Capture(session).Should().BeNull();
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);
        await session.ExecuteAsync(PinTab);
        await session.ExecuteAsync(Expand);
        Drain(posted);
        await session.ExecuteAsync(Down);
        await session.ExecuteAsync(ToggleMark);
        session.AppendFilterText("absent");
        var selection = FileOperationWorkflow.PlanClipboard(session, FileOperationKind.Move)!.Prepare();
        selection.HasHiddenMarks.Should().BeTrue();
        selection.EffectiveTargets.Should().ContainSingle().Which.SourcePath.Should().Be(@"X:\root\folder\folder");
        session.Active.MarkCount.Should().Be(1);

        var destination = PasteDestination.Capture(session)!;
        destination.Path.Should().Be(@"X:\root");
        session.ClearFilter();
        destination.IsCurrent(session).Should().BeTrue();
        await session.ExecuteAsync(PinTab);
        destination.IsCurrent(session).Should().BeFalse();
        Drain(posted);
        await session.ExecuteAsync(PreviousTab);
        destination.IsCurrent(session).Should().BeFalse();
    }

    [Theory]
    [InlineData(SwitchPane, SwitchPane)]
    [InlineData(Open, Parent)]
    public async Task Clipboard_ReturningToTheSameDestinationDoesNotRevivePendingPaste(
        NavigationCommand leave, NavigationCommand back)
    {
        var posted = new Queue<Action>();
        using var session = new NavigationSession(@"X:\root", (_, _) => new DirectoryListing([new("folder", true)]));
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);
        var destination = PasteDestination.Capture(session)!;

        await session.ExecuteAsync(leave);
        Drain(posted);
        destination.IsCurrent(session).Should().BeFalse();
        await session.ExecuteAsync(back);
        Drain(posted);

        session.Active.Path.Should().Be(destination.Path);
        destination.IsCurrent(session).Should().BeFalse();
    }

    [Fact]
    public void DeduplicateTargets_CollapsesMultiLevelAncestorsIntoOutermostDirectoryInDeterministicOrder()
    {
        var items = new[]
        {
            new BatchMarkedItem(new PaneMark(1, @"C:\work\a", true), IsHidden: false),
            new BatchMarkedItem(new PaneMark(2, @"C:\work\a\b", true), IsHidden: false),
            new BatchMarkedItem(new PaneMark(3, @"C:\work\a\b\c.txt", false), IsHidden: true),
            new BatchMarkedItem(new PaneMark(4, @"C:\work\ab\file.txt", false), IsHidden: false)
        };

        var targets = BatchOperationPlanner.DeduplicateTargets(items);
        targets.Should().HaveCount(2);
        targets[0].SourcePath.Should().Be(@"C:\work\a");
        targets[0].CoveredMarks.Select(m => m.MarkId).Should().Equal(1, 2, 3);
        targets[1].SourcePath.Should().Be(@"C:\work\ab\file.txt");
        targets[1].CoveredMarks.Select(m => m.MarkId).Should().Equal(4);
    }

    [Fact]
    public async Task ReopeningBranch_DoesNotIncludeSurvivingCaseVariantInDeletion()
    {
        var children = new DirectoryListing([new("A", false), new("a", false)]);
        var posted = new Queue<Action>();
        using var session = new NavigationSession(@"X:\root", (path, _) =>
            path == @"X:\root" ? new DirectoryListing([new("dir", true), new("keep", false)]) : children);
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);
        await session.ExecuteAsync(Expand);
        Drain(posted);
        await session.ExecuteAsync(Down);
        session.Active.SelectedEntry!.Value.Entry.Name.Should().Be("A");
        await session.ExecuteAsync(ToggleMark);
        await session.ExecuteAsync(Up);
        await session.ExecuteAsync(Collapse);
        await session.ExecuteAsync(Down);
        await session.ExecuteAsync(ToggleMark);
        await session.ExecuteAsync(Up);
        children = new DirectoryListing([new("a", false)]);
        await session.ExecuteAsync(Expand);
        Drain(posted);

        var snapshot = FileOperationWorkflow.PlanDeletion(session, FileOperationKind.DeletePermanently, true).Batch!.Prepare();
        snapshot.EffectiveTargets.Should().ContainSingle().Which.SourcePath.Should().Be(@"X:\root\keep");
    }

    [Fact]
    public async Task CaseDistinctDirectory_DoesNotCoverItemsOfAnUnmarkedSibling()
    {
        var posted = new Queue<Action>();
        using var session = new NavigationSession(@"X:\root", (path, _) => path == @"X:\root"
            ? new DirectoryListing([new("A", true), new("a", true)])
            : new DirectoryListing([new("data", false)]));
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);
        await session.ExecuteAsync(ToggleMarkAndAdvance);
        await session.ExecuteAsync(Expand);
        Drain(posted);
        await session.ExecuteAsync(Down);
        await session.ExecuteAsync(ToggleMark);
        var snapshot = FileOperationWorkflow.PlanTransfer(session, FileOperationKind.Copy).Batch!.Prepare();

        var targets = snapshot.EffectiveTargets;
        targets.Select(target => target.SourcePath).Should().Equal(@"X:\root\A", @"X:\root\a\data");
        session.ApplyBatchMarkReconciliation(new BatchExecutionResult(snapshot.Kind, snapshot,
            [new(targets[0], null, BatchItemStatus.Succeeded), new(targets[1], null, BatchItemStatus.Failed)],
            Cancelled: false));
        session.Active.GetMarksSnapshot().Should().ContainSingle().Which.NormalizedPath.Should().Be(@"X:\root\a\data");
    }

    [Fact]
    public async Task VisibilitySnapshot_PreservesHiddenChildThroughVisibleChangesAndReopening()
    {
        using var session = new NavigationSession(@"X:\root", (path, _) => path == @"X:\root"
            ? new DirectoryListing([new("folder", true), new("z", false)])
            : new DirectoryListing([new("child", false)]));
        session.Resize(10);
        await session.StartAsync(action => action(), () => { });
        await session.ExecuteAsync(Expand);
        await session.ExecuteAsync(MarkAll);
        await session.ExecuteAsync(Collapse);
        session.Left.HiddenMarkCount.Should().Be(1);
        var first = FileOperationWorkflow.PlanTransfer(session, FileOperationKind.Copy).Batch!;
        await session.ExecuteAsync(ToggleMark);
        var second = FileOperationWorkflow.PlanTransfer(session, FileOperationKind.Move).Batch!;
        await session.ExecuteAsync(MarkAll);
        var third = FileOperationWorkflow.PlanDeletion(session, FileOperationKind.Recycle, true).Batch!;
        await session.ExecuteAsync(Expand);

        FileOperationWorkflow.PlanTransfer(session, FileOperationKind.Copy).Batch!.HasHiddenMarks.Should().BeFalse();
        foreach (var selection in new[] { first, second, third })
        {
            selection.HiddenMarkCount.Should().Be(1);
            selection.Prepare().AllMarks.Should().ContainSingle(mark => mark.IsHidden)
                .Which.NormalizedPath.Should().Be(@"X:\root\folder\child");
        }
        second.TotalMarkCount.Should().Be(2);
        third.TotalMarkCount.Should().Be(3);
    }

    [Fact]
    public async Task Preparation_UsesCapturedMarksAndVisibilityAfterCancellationAndPaneChanges()
    {
        using var session = new NavigationSession(@"X:\root", (path, _) => path == @"X:\root"
            ? new DirectoryListing([new("folder", true), new("z", false)])
            : new DirectoryListing([new("child", false)]));
        session.Resize(10);
        await session.StartAsync(action => action(), () => { });
        await session.ExecuteAsync(Expand);
        await session.ExecuteAsync(MarkAll);
        await session.ExecuteAsync(Collapse);
        var selection = FileOperationWorkflow.PlanTransfer(session, FileOperationKind.Copy).Batch!;
        await session.ExecuteAsync(ClearMarks);
        await session.ExecuteAsync(Expand);
        await session.ExecuteAsync(SwitchPane);

        var cancelled = () => selection.Prepare(new CancellationToken(canceled: true));
        cancelled.Should().Throw<OperationCanceledException>();
        var snapshot = await Task.Run(() => selection.Prepare());

        snapshot.SourcePane.Should().BeSameAs(session.Left);
        snapshot.HiddenMarkCount.Should().Be(1);
        snapshot.AllMarks.Single(mark => mark.IsHidden).NormalizedPath.Should().Be(@"X:\root\folder\child");
        snapshot.EffectiveTargets.Select(target => target.SourcePath).Should().Equal(@"X:\root\folder", @"X:\root\z");
    }

    [Fact]
    public async Task InvalidPreview_RemovesOldDescendantsButPreservesNewMarksInBothPanes()
    {
        using var session = new NavigationSession(@"X:\root", (path, _) => path == @"X:\root"
            ? new DirectoryListing([new("folder", true)])
            : new DirectoryListing([new("child", false)]));
        session.Resize(10);
        await session.StartAsync(action => action(), () => { });
        await session.ExecuteAsync(ToggleMark);
        await session.ExecuteAsync(SwitchPane);
        await session.ExecuteAsync(Expand);
        await session.ExecuteAsync(MarkAll);
        await session.ExecuteAsync(SwitchPane);
        var snapshot = FileOperationWorkflow.PlanTransfer(session, FileOperationKind.Copy).Batch!.Prepare();

        for (var pane = 0; pane < 2; pane++)
        {
            await session.ExecuteAsync(ToggleMark);
            await session.ExecuteAsync(ToggleMark);
            await session.ExecuteAsync(SwitchPane);
        }

        session.ReconcileInvalidatedMarks(snapshot, new HashSet<long> { snapshot.EffectiveTargets[0].CoveredMarks[0].Mark.Id });

        foreach (var pane in new[] { session.Left, session.Right })
            pane.GetMarksSnapshot().Should().ContainSingle().Which.NormalizedPath.Should().Be(@"X:\root\folder");
    }

    [Fact]
    public void PathRewriteIndex_NormalizesOnlyDriveLetterAndPreservesSegmentCasing()
    {
        var index = new PathRewriteIndex([new PathRename(@"c:\src\folder", @"C:\out\folder")]);

        index.TryRewrite(@"C:\src\folder", out var exact).Should().BeTrue();
        exact.Should().Be(@"C:\out\folder");

        index.TryRewrite(@"C:\src\folder\nested", out var nested).Should().BeTrue();
        nested.Should().Be(@"C:\out\folder\nested");

        index.TryRewrite(@"C:\src\Folder", out var differentCase).Should().BeFalse();
        differentCase.Should().Be(@"C:\src\Folder");

        index.TryRewrite(@"C:\src\folder-other", out var sibling).Should().BeFalse();
        sibling.Should().Be(@"C:\src\folder-other");

        index.Renames.Should().ContainSingle().Which.OldPath.Should().Be(@"c:\src\folder");
        index.TryGetDestination(@"C:\src\folder", out var dest).Should().BeTrue();
        dest.Should().Be(@"C:\out\folder");
        index.TryGetDestination(@"C:\src\Folder", out _).Should().BeFalse();
    }

    private static void Drain(Queue<Action> posted)
    {
        while (posted.Count > 0)
            posted.Dequeue()();
    }
}
