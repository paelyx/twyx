using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Application.Operations.Batch;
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
        BatchOperationPlanner.TryCreateTransferSnapshot(session, FileOperationKind.Copy, out var snapshot)
            .Should().BeTrue();

        snapshot!.TotalMarkCount.Should().Be(3);
        snapshot.HiddenMarkCount.Should().Be(1);
        snapshot.EffectiveTargetCount.Should().Be(2);
        snapshot.CoveredDescendantCount.Should().Be(1);
        snapshot.HasHiddenMarks.Should().BeTrue();
        snapshot.BaseDestinationDirectory.Should().Be(@"C:\work");

        snapshot.EffectiveTargets.Select(t => t.SourcePath).Should().Equal(@"C:\work\src", @"C:\work\src-old");
        snapshot.AllMarks.Select(m => m.NormalizedPath).Should().NotContain(@"C:\work\notes.txt");

        var srcTarget = snapshot.EffectiveTargets[0];
        srcTarget.IsHidden.Should().BeFalse();
        srcTarget.HasHiddenMarks.Should().BeTrue();
        srcTarget.CoveredMarks.Select(m => (m.NormalizedPath, m.IsHidden)).Should().Equal(
            (@"C:\work\src", false),
            (@"C:\work\src\a.cs", true));

        var srcOldTarget = snapshot.EffectiveTargets[1];
        srcOldTarget.IsHidden.Should().BeFalse();
        srcOldTarget.HasHiddenMarks.Should().BeFalse();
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

        BatchOperationPlanner.TryCreateTransferSnapshot(session, FileOperationKind.Move, out var moveSnap)
            .Should().BeTrue();
        moveSnap!.EffectiveTargets.Select(t => t.SourcePath).Should().Equal(@"C:\work\a.txt");

        BatchOperationPlanner.TryCreateDeletionSnapshot(session, FileOperationKind.DeletePermanently, recycleAvailable: true, out var delSnap)
            .Should().BeTrue();
        delSnap!.EffectiveTargets.Select(t => t.SourcePath).Should().Equal(@"C:\work\a.txt");

        // Recycle without recycleBin port returns false
        BatchOperationPlanner.TryCreateDeletionSnapshot(session, FileOperationKind.Recycle, recycleAvailable: false, out _)
            .Should().BeFalse();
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

    private static void Drain(Queue<Action> posted)
    {
        while (posted.Count > 0)
            posted.Dequeue()();
    }
}
