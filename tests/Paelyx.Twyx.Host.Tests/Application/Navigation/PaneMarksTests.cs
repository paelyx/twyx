using System.Collections.Concurrent;
using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Navigation.Refresh;
using Paelyx.Twyx.Application.Paths;
using Xunit;
using static Paelyx.Twyx.Application.Navigation.NavigationCommand;

namespace Paelyx.Twyx.Host.Tests.Application.Navigation;

public class PaneMarksTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Marks_AreIndependentPerPaneEvenOnSameRootAndPreserveAcrossSwitchScrollAndSort()
    {
        var listing = new DirectoryListing(
        [
            new("Docs", true, BaseTime, null),
            new("alpha.txt", false, BaseTime, 100),
            new("beta.txt", false, BaseTime, 500),
            new("hidden.txt", false, BaseTime, 50, IsHidden: true)
        ]);
        var reads = 0;
        var posted = new ConcurrentQueue<Action>();
        using var session = new NavigationSession(@"D:\Work", (_, _) =>
        {
            reads++;
            return listing;
        });
        session.Resize(3);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        // Toggle Docs on Left without moving cursor
        var contentBefore = session.Left.ContentVersion;
        await session.ExecuteAsync(ToggleMark);
        session.Left.Cursor.Should().Be(0);
        session.Left.ContentVersion.Should().Be(contentBefore);
        session.Left.MarkCount.Should().Be(1);
        session.Left.HiddenMarkCount.Should().Be(0);
        session.Left.IsMarked(session.Left.EntryAt(0)).Should().BeTrue();
        session.Right.MarkCount.Should().Be(0);

        // Insert toggles and advances across viewport, including Windows Hidden file (not counted as hidden mark)
        await session.ExecuteAsync(Down); // alpha.txt
        await session.ExecuteAsync(ToggleMarkAndAdvance); // marks alpha.txt -> cursor beta.txt
        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be("beta.txt");
        await session.ExecuteAsync(Down); // hidden.txt (scrolls)
        await session.ExecuteAsync(ToggleMarkAndAdvance); // marks hidden.txt, stays at last row
        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be("hidden.txt");
        session.Left.MarkCount.Should().Be(3);
        session.Left.HiddenMarkCount.Should().Be(0);

        // Switch pane -> Right stays empty, Left keeps marks
        await session.ExecuteAsync(SwitchPane);
        session.Right.MarkCount.Should().Be(0);
        await session.ExecuteAsync(SwitchPane);
        session.Left.MarkCount.Should().Be(3);

        // Sort -> marks preserved with zero disk reads
        await session.ExecuteAsync(SortBySize);
        Drain(posted);
        reads.Should().Be(1);
        session.Left.MarkCount.Should().Be(3);
        session.Left.HiddenMarkCount.Should().Be(0);
        session.Left.IsMarked(new PaneEntry(@"D:\Work", listing.Entries[0])).Should().BeTrue();
        session.Left.IsMarked(new PaneEntry(@"D:\Work", listing.Entries[1])).Should().BeTrue();
        session.Left.IsMarked(new PaneEntry(@"D:\Work", listing.Entries[3])).Should().BeTrue();
        session.Left.IsMarked(new PaneEntry(@"D:\Work", listing.Entries[2])).Should().BeFalse();
    }

    [Fact]
    public async Task Marks_IgnoreParentRowAndEmptyListForSingleToggleWhileMassCommandsWorkRegardlessOfCursor()
    {
        var listing = new DirectoryListing([new("a.txt", false), new("b.txt", false), new("c.txt", false)]);
        var reads = 0;
        var posted = new ConcurrentQueue<Action>();
        using var session = new NavigationSession(@"D:\Work", (_, _) =>
        {
            reads++;
            return listing;
        });
        session.Resize(3); // 1 row [..] + 2 visible entries -> c.txt is off-screen
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        // Cursor on [..] -> Space, Shift+Down, and Shift+Up do nothing
        await session.ExecuteAsync(Home);
        session.Left.IsParentSelected.Should().BeTrue();
        var versionBefore = session.Left.MarkVersion;
        await session.ExecuteAsync(ToggleMark);
        await session.ExecuteAsync(ToggleMarkAndAdvance);
        await session.ExecuteAsync(ToggleMarkAndRetreat);
        session.Left.MarkCount.Should().Be(0);
        session.Left.MarkVersion.Should().Be(versionBefore);
        session.Left.IsParentSelected.Should().BeTrue();

        // MarkAll from [..] marks all rows including off-screen c.txt without disk I/O
        await session.ExecuteAsync(MarkAll);
        reads.Should().Be(1);
        session.Left.MarkCount.Should().Be(3);
        session.Left.HiddenMarkCount.Should().Be(0);
        session.Left.IsMarked(session.Left.EntryAt(2)).Should().BeTrue();

        // ClearMarks from [..] clears all marks
        await session.ExecuteAsync(ClearMarks);
        session.Left.MarkCount.Should().Be(0);

        // Empty directory -> single toggle and MarkAll do nothing
        using var emptySession = new NavigationSession(@"D:\Empty", (_, _) => new DirectoryListing([]));
        emptySession.Resize(5);
        await emptySession.StartAsync(posted.Enqueue, () => { });
        Drain(posted);
        await emptySession.ExecuteAsync(ToggleMark);
        await emptySession.ExecuteAsync(ToggleMarkAndAdvance);
        await emptySession.ExecuteAsync(ToggleMarkAndRetreat);
        await emptySession.ExecuteAsync(MarkAll);
        await emptySession.ExecuteAsync(ClearMarks);
        emptySession.Left.MarkCount.Should().Be(0);
    }

    [Fact]
    public async Task Marks_PreserveAcrossCollapseAndReopenSameRootAndClearOnlyOnSuccessfulRootChange()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [@"D:\Work"] = new([new("Alpha", true), new("Locked", true), new("root.txt", false)]),
            [@"D:\Work\Alpha"] = new([new("child.txt", false)]),
            [@"D:\Work\Locked"] = DirectoryListing.Failure(DirectoryReadError.AccessDenied),
            [@"D:\"] = new([new("Work", true)]),
            [@"E:\"] = new([new("other.txt", false)])
        };
        var drives = new DriveListing([new('D', @"D:\"), new('E', @"E:\")]);
        var posted = new ConcurrentQueue<Action>();
        using var session = new NavigationSession(@"D:\Work", (p, _) => fs[p], _ => drives);
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        // Expand Sub, mark child.txt and root.txt, then collapse Sub -> child.txt becomes hidden mark
        await session.ExecuteAsync(Expand);
        Drain(posted);
        await session.ExecuteAsync(Down); // child.txt
        await session.ExecuteAsync(ToggleMark);
        await session.ExecuteAsync(Down); // Locked
        await session.ExecuteAsync(Down); // root.txt
        await session.ExecuteAsync(ToggleMark);
        await session.ExecuteAsync(Home);
        await session.ExecuteAsync(Down); // Sub
        await session.ExecuteAsync(Collapse);

        session.Left.MarkCount.Should().Be(2);
        session.Left.HiddenMarkCount.Should().Be(1);

        // Failed Open (AccessDenied on Locked) preserves marks
        await session.ExecuteAsync(Down); // Locked
        await session.ExecuteAsync(Open);
        Drain(posted);
        session.Left.OpenError.Should().Be(DirectoryReadError.AccessDenied);
        session.Left.MarkCount.Should().Be(2);
        session.Left.HiddenMarkCount.Should().Be(1);

        // GoToPath to SAME root preserves marks
        session.Left.ApplyPath(@"D:\Work", fs[@"D:\Work"], fileIndex: 2);
        session.Left.MarkCount.Should().Be(2);
        session.Left.HiddenMarkCount.Should().Be(1);

        // ClearMarks clears both visible and hidden marks
        await session.ExecuteAsync(ClearMarks);
        session.Left.MarkCount.Should().Be(0);
        session.Left.HiddenMarkCount.Should().Be(0);

        // Re-mark root.txt, then navigate to Parent (different root) -> clears marks
        await session.ExecuteAsync(ToggleMark);
        session.Left.MarkCount.Should().Be(1);
        await session.ExecuteAsync(Parent);
        Drain(posted);
        session.Left.Path.Should().BeEquivalentTo(@"D:\");
        session.Left.MarkCount.Should().Be(0);

        // Mark Work, then Enter into D:\Work -> clears marks
        await session.ExecuteAsync(ToggleMark);
        session.Left.MarkCount.Should().Be(1);
        await session.ExecuteAsync(Open);
        Drain(posted);
        session.Left.Path.Should().BeEquivalentTo(@"D:\Work");
        session.Left.MarkCount.Should().Be(0);

        // Mark Sub, then switch drive to E:\ -> clears marks
        await session.ExecuteAsync(ToggleMark);
        session.Left.MarkCount.Should().Be(1);
        await session.BeginDriveSelectionAsync(PaneSide.Left);
        Drain(posted);
        await session.ConfirmDriveLetterAsync('E');
        Drain(posted);
        session.Left.Path.Should().Be(@"E:\");
        session.Left.MarkCount.Should().Be(0);

        // Mark other.txt, then ApplyPath to D:\Work -> clears marks
        await session.ExecuteAsync(ToggleMark);
        session.Left.MarkCount.Should().Be(1);
        session.Left.ApplyPath(@"D:\Work", fs[@"D:\Work"], fileIndex: null);
        session.Left.MarkCount.Should().Be(0);

        // Mark Sub, then delete D:\Work so fallback navigates to D:\ -> clears marks
        await session.ExecuteAsync(ToggleMark);
        session.Left.MarkCount.Should().Be(1);
        fs.Remove(@"D:\Work");
        await session.RefreshAfterOperationAsync(new OperationRefreshPlan([@"D:\"], DeletedPath: @"D:\Work"));
        Drain(posted);
        session.Left.Path.Should().Be(@"D:\");
        session.Left.MarkCount.Should().Be(0);
    }

    [Fact]
    public async Task Marks_HandleCaseDistinctSiblingsWithoutTransferringMarkOnDisappearance()
    {
        var rootListing = new DirectoryListing([new("A", false), new("a", false)]);
        var posted = new ConcurrentQueue<Action>();
        using var session = new NavigationSession(@"D:\Case", (_, _) => rootListing);
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        // Mark only "A", verify "a" is NOT marked
        await session.ExecuteAsync(ToggleMark);
        session.Left.EntryAt(0).Entry.Name.Should().Be("A");
        session.Left.IsMarked(session.Left.EntryAt(0)).Should().BeTrue();
        session.Left.IsMarked(session.Left.EntryAt(1)).Should().BeFalse();

        // Mark "a" as well -> both coexist
        await session.ExecuteAsync(Down);
        await session.ExecuteAsync(ToggleMark);
        session.Left.MarkCount.Should().Be(2);

        // Unmark "a", then remove "A" on refresh -> "A" mark MUST disappear and NOT transfer to "a"!
        await session.ExecuteAsync(ToggleMark);
        session.Left.MarkCount.Should().Be(1);
        rootListing = new DirectoryListing([new("a", false)]);
        await session.RefreshAfterOperationAsync(new OperationRefreshPlan([@"D:\Case"]));
        Drain(posted);

        session.Left.MarkCount.Should().Be(0);
        session.Left.IsMarked(session.Left.EntryAt(0)).Should().BeFalse();
    }

    [Fact]
    public async Task Marks_ReconcileMissingTypeChangedAndSubtreesOnRefreshAndReExpandWhilePreservingOnErrors()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [@"D:\Work"] = new([new("Folder", true), new("Keep", true), new("item.txt", false)]),
            [@"D:\Work\Folder"] = new([new("deep.txt", false), new("stay.txt", false)]),
            [@"D:\Work\Keep"] = new([new("inside.txt", false)])
        };
        var failRead = false;
        var posted = new ConcurrentQueue<Action>();
        using var session = new NavigationSession(@"D:\Work", (p, _) =>
            failRead ? DirectoryListing.Failure(DirectoryReadError.AccessDenied) : fs[p]);
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        // Expand Folder & Keep, mark deep.txt, stay.txt, inside.txt, item.txt, then collapse both
        await session.ExecuteAsync(Expand); // Folder
        Drain(posted);
        await session.ExecuteAsync(Down); // deep.txt
        await session.ExecuteAsync(ToggleMark);
        await session.ExecuteAsync(Down); // stay.txt
        await session.ExecuteAsync(ToggleMark);
        await session.ExecuteAsync(Down); // Keep
        await session.ExecuteAsync(Expand);
        Drain(posted);
        await session.ExecuteAsync(Down); // inside.txt
        await session.ExecuteAsync(ToggleMark);
        await session.ExecuteAsync(Down); // item.txt
        await session.ExecuteAsync(ToggleMark);

        // Collapse Keep and Folder
        await session.ExecuteAsync(BranchUp); // Keep
        await session.ExecuteAsync(Collapse);
        await session.ExecuteAsync(Home);
        await session.ExecuteAsync(Down); // Folder
        await session.ExecuteAsync(Collapse);
        session.Left.MarkCount.Should().Be(4);
        session.Left.HiddenMarkCount.Should().Be(3);

        // Failed refresh preserves all marks
        failRead = true;
        await session.RefreshAfterOperationAsync(new OperationRefreshPlan([@"D:\Work"]));
        Drain(posted);
        session.Left.MarkCount.Should().Be(4);
        failRead = false;

        // Known rename of collapsed Keep -> KeepRenamed updates hidden mark prefix
        fs[@"D:\Work"] = new([new("Folder", true), new("KeepRenamed", true), new("item.txt", true)]); // item.txt became a directory!
        fs[@"D:\Work\KeepRenamed"] = fs[@"D:\Work\Keep"];
        await session.RefreshAfterOperationAsync(new OperationRefreshPlan(
            [@"D:\Work"],
            RenamedPath: new PathRename(@"D:\Work\Keep", @"D:\Work\KeepRenamed")));
        Drain(posted);

        // item.txt changed from file to dir -> removed; KeepRenamed\inside.txt rewritten; Folder\* still preserved
        session.Left.GetMarksSnapshot().Select(m => m.NormalizedPath).Should().BeEquivalentTo(
            @"D:\Work\Folder\deep.txt",
            @"D:\Work\Folder\stay.txt",
            @"D:\Work\KeepRenamed\inside.txt");

        // Re-expanding Folder where deep.txt was deleted removes deep.txt and keeps stay.txt
        fs[@"D:\Work\Folder"] = new([new("stay.txt", false)]);
        await session.ExecuteAsync(Home);
        await session.ExecuteAsync(Down); // Folder
        await session.ExecuteAsync(Expand);
        Drain(posted);
        session.Left.GetMarksSnapshot().Select(m => m.NormalizedPath).Should().BeEquivalentTo(
            @"D:\Work\Folder\stay.txt",
            @"D:\Work\KeepRenamed\inside.txt");

        // Collapse Folder, then delete Folder on root refresh -> subtree Folder\stay.txt is removed!
        await session.ExecuteAsync(Collapse);
        fs[@"D:\Work"] = new([new("KeepRenamed", true)]);
        await session.RefreshAfterOperationAsync(new OperationRefreshPlan([@"D:\Work"]));
        Drain(posted);
        session.Left.GetMarksSnapshot().Select(m => m.NormalizedPath).Should().Equal(@"D:\Work\KeepRenamed\inside.txt");
    }

    [Fact]
    public async Task Marks_TogglingDuringBackgroundSortDoesNotInvalidatePendingSort()
    {
        var listing = new DirectoryListing(
        [
            new("small.bin", false, BaseTime, 10),
            new("big.bin", false, BaseTime, 500)
        ]);
        var posted = new ConcurrentQueue<Action>();
        using var session = new NavigationSession(@"D:\Work", (_, _) => listing);
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        // Start sort to Size ↓ without draining background sort completion yet
        await session.ExecuteAsync(SortBySize);
        var sortVersionBeforeMark = session.Left.ContentVersion;

        // Toggle mark on big.bin while sort is pending
        await session.ExecuteAsync(ToggleMark);
        session.Left.ContentVersion.Should().Be(sortVersionBeforeMark);
        session.Left.MarkCount.Should().Be(1);

        // Drain the pending sort -> applies directly without being invalidated!
        Drain(posted);
        session.Left.EntryAt(0).Entry.Name.Should().Be("big.bin");
        session.Left.EntryAt(1).Entry.Name.Should().Be("small.bin");
        session.Left.MarkCount.Should().Be(1);
    }

    [Fact]
    public void Marks_FilterProjectionExcludesContextAncestorsAndPreservesHiddenMarks()
    {
        var marks = new PaneMarks();
        marks.Toggle(@"D:\Work\other.txt", false, out _);
        PaneEntry[] rows =
        [
            new(@"D:\Work", new("src", true)),
            new(@"D:\Work\src", new("match1.cs", false)),
            new(@"D:\Work\src", new("match2.cs", false))
        ];

        marks.AddRange(PaneProjection.EligibleEntries(rows.Length, index => index != 0, index => rows[index]), out _);
        marks.AddRange(PaneProjection.EligibleEntries(0, _ => false, index => rows[index]), out _);

        marks.Snapshot().Select(mark => mark.NormalizedPath).Should().Equal(
            @"D:\Work\other.txt", @"D:\Work\src\match1.cs", @"D:\Work\src\match2.cs");

        // Context ancestor at index 0 is skipped in both directions
        PaneProjection.FindNextEligible(rows.Length, 1, step: 1, index => index != 0).Should().Be(2);
        PaneProjection.FindNextEligible(rows.Length, 2, step: -1, index => index != 0).Should().Be(1);
        PaneProjection.FindNextEligible(rows.Length, 1, step: -1, index => index != 0).Should().BeNull();
        PaneProjection.FindNextEligible(rows.Length, 2, step: 1, index => index != 0).Should().BeNull();

        // Ineligible gap in the middle is skipped in both directions
        PaneProjection.FindNextEligible(4, 0, step: 1, index => index is 0 or 3).Should().Be(3);
        PaneProjection.FindNextEligible(4, 3, step: -1, index => index is 0 or 3).Should().Be(0);
    }

    [Fact]
    public async Task ToggleMark_ShiftArrowsSequenceMatchesAcceptanceExampleAndPreservesOtherPane()
    {
        var listing = new DirectoryListing(
        [
            new("A", false),
            new("B", false),
            new("C", false),
            new("D", false)
        ]);
        var reads = 0;
        var posted = new ConcurrentQueue<Action>();
        using var session = new NavigationSession(@"D:\Work", (_, _) =>
        {
            reads++;
            return listing;
        });
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        await session.ExecuteAsync(Down); // Cursor on B
        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be("B");
        var contentVersion = session.Left.ContentVersion;

        // Step 1: Shift+Down -> B marked, cursor on C; F5 plan contains only B
        await session.ExecuteAsync(ToggleMarkAndAdvance);
        session.Left.GetMarksSnapshot().Select(m => Path.GetFileName(m.NormalizedPath)).Should().Equal("B");
        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be("C");
        var f5Plan = Paelyx.Twyx.Application.Operations.FileOperationWorkflow.PlanTransfer(
            session, Paelyx.Twyx.Application.Operations.FileOperationKind.Copy);
        f5Plan.Batch.Should().NotBeNull();
        f5Plan.Batch!.Prepare(CancellationToken.None).EffectiveTargets.Select(t => t.SourcePath).Should().Equal(@"D:\Work\B");

        // Step 2: Shift+Down -> B, C marked, cursor on D
        await session.ExecuteAsync(ToggleMarkAndAdvance);
        session.Left.GetMarksSnapshot().Select(m => Path.GetFileName(m.NormalizedPath)).Should().Equal("B", "C");
        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be("D");

        // Step 3: Shift+Up -> B, C, D marked, cursor on C
        await session.ExecuteAsync(ToggleMarkAndRetreat);
        session.Left.GetMarksSnapshot().Select(m => Path.GetFileName(m.NormalizedPath)).Should().Equal("B", "C", "D");
        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be("C");

        // Step 4: Shift+Up -> B, D marked, cursor on B
        await session.ExecuteAsync(ToggleMarkAndRetreat);
        session.Left.GetMarksSnapshot().Select(m => Path.GetFileName(m.NormalizedPath)).Should().Equal("B", "D");
        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be("B");

        // Step 5: Up -> B, D marked, cursor on A
        await session.ExecuteAsync(Up);
        session.Left.GetMarksSnapshot().Select(m => Path.GetFileName(m.NormalizedPath)).Should().Equal("B", "D");
        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be("A");

        reads.Should().Be(1);
        session.Left.ContentVersion.Should().Be(contentVersion);
        session.Right.MarkCount.Should().Be(0);
        session.Right.SelectedEntry!.Value.Entry.Name.Should().Be("A");
    }

    [Theory]
    [InlineData(@"D:\Work", true)]
    [InlineData(@"D:\", false)]
    public async Task ToggleMark_EdgesAndSingleItemListToggleMarkWithoutMovingCursor(string rootPath, bool hasParent)
    {
        var posted = new ConcurrentQueue<Action>();
        using var multiSession = new NavigationSession(rootPath, (_, _) => new DirectoryListing([new("A", false), new("B", false)]));
        multiSession.Resize(10);
        await multiSession.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        multiSession.Left.HasParent.Should().Be(hasParent);

        // Top edge: Shift+Up toggles A and stays on A (never moves onto [..])
        await multiSession.ExecuteAsync(ToggleMarkAndRetreat);
        multiSession.Left.IsParentSelected.Should().BeFalse();
        multiSession.Left.Cursor.Should().Be(0);
        multiSession.Left.GetMarksSnapshot().Select(m => Path.GetFileName(m.NormalizedPath)).Should().Equal("A");

        await multiSession.ExecuteAsync(ToggleMarkAndRetreat);
        multiSession.Left.IsParentSelected.Should().BeFalse();
        multiSession.Left.Cursor.Should().Be(0);
        multiSession.Left.MarkCount.Should().Be(0);

        // Bottom edge: Shift+Down toggles B and stays on B
        await multiSession.ExecuteAsync(Down);
        await multiSession.ExecuteAsync(ToggleMarkAndAdvance);
        multiSession.Left.Cursor.Should().Be(1);
        multiSession.Left.GetMarksSnapshot().Select(m => Path.GetFileName(m.NormalizedPath)).Should().Equal("B");

        await multiSession.ExecuteAsync(ToggleMarkAndAdvance);
        multiSession.Left.Cursor.Should().Be(1);
        multiSession.Left.MarkCount.Should().Be(0);

        // Single-element list: both directions toggle and keep cursor at 0
        using var singleSession = new NavigationSession(rootPath, (_, _) => new DirectoryListing([new("Only", false)]));
        singleSession.Resize(10);
        await singleSession.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        await singleSession.ExecuteAsync(ToggleMarkAndAdvance);
        singleSession.Left.Cursor.Should().Be(0);
        singleSession.Left.IsParentSelected.Should().BeFalse();
        singleSession.Left.MarkCount.Should().Be(1);

        await singleSession.ExecuteAsync(ToggleMarkAndRetreat);
        singleSession.Left.Cursor.Should().Be(0);
        singleSession.Left.IsParentSelected.Should().BeFalse();
        singleSession.Left.MarkCount.Should().Be(0);
    }

    [Fact]
    public async Task ToggleMark_ScrollsViewportInBothDirectionsWithoutDiskReads()
    {
        var listing = new DirectoryListing(
        [
            new("a.txt", false),
            new("b.txt", false),
            new("c.txt", false),
            new("d.txt", false),
            new("e.txt", false),
            new("f.txt", false)
        ]);
        var reads = 0;
        var posted = new ConcurrentQueue<Action>();
        using var session = new NavigationSession(@"D:\Work", (_, _) =>
        {
            reads++;
            return listing;
        });
        session.Resize(4); // 1 row [..] + 3 visible entry rows
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        // Advance from 0 through 5 -> scrolls Top from 0 to 3 and marks all 6
        for (var i = 0; i < 6; i++)
            await session.ExecuteAsync(ToggleMarkAndAdvance);

        session.Left.Cursor.Should().Be(5);
        session.Left.Top.Should().Be(3);
        session.Left.MarkCount.Should().Be(6);

        // Retreat from 5 back through 0 -> scrolls Top from 3 back to 0 and unmarks all 6
        for (var i = 0; i < 6; i++)
            await session.ExecuteAsync(ToggleMarkAndRetreat);

        session.Left.Cursor.Should().Be(0);
        session.Left.Top.Should().Be(0);
        session.Left.MarkCount.Should().Be(0);
        reads.Should().Be(1);
    }

    [Fact]
    public async Task ToggleMark_TraversesExpandedBranchesInBothDirectionsAndPreservesHiddenMarks()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [@"D:\Work"] = new([new("BranchA", true), new("BranchB", true), new("root.txt", false)]),
            [@"D:\Work\BranchA"] = new([new("a1.txt", false), new("a2.txt", false)]),
            [@"D:\Work\BranchB"] = new([new("b1.txt", false)])
        };
        var reads = 0;
        var posted = new ConcurrentQueue<Action>();
        using var session = new NavigationSession(@"D:\Work", (p, _) =>
        {
            reads++;
            return fs[p];
        });
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        // Mark hidden item inside BranchB then collapse BranchB
        await session.ExecuteAsync(Down); // BranchB
        await session.ExecuteAsync(Expand);
        Drain(posted);
        await session.ExecuteAsync(Down); // b1.txt
        await session.ExecuteAsync(ToggleMark);
        await session.ExecuteAsync(Up); // BranchB
        await session.ExecuteAsync(Collapse);

        // Expand BranchA: rows are [BranchA, a1.txt, a2.txt, BranchB, root.txt]
        await session.ExecuteAsync(Up); // BranchA
        await session.ExecuteAsync(Expand);
        Drain(posted);
        var readsAfterSetup = reads;

        // Walk down across branch boundary with Shift+Down
        await session.ExecuteAsync(ToggleMarkAndAdvance); // marks BranchA -> a1.txt
        await session.ExecuteAsync(ToggleMarkAndAdvance); // marks a1.txt -> a2.txt
        await session.ExecuteAsync(ToggleMarkAndAdvance); // marks a2.txt -> BranchB
        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be("BranchB");
        session.Left.MarkCount.Should().Be(4);
        session.Left.HiddenMarkCount.Should().Be(1);

        // Walk back up across branch boundary with Shift+Up
        await session.ExecuteAsync(ToggleMarkAndRetreat); // marks BranchB -> a2.txt
        await session.ExecuteAsync(ToggleMarkAndRetreat); // unmarks a2.txt -> a1.txt
        await session.ExecuteAsync(ToggleMarkAndRetreat); // unmarks a1.txt -> BranchA
        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be("BranchA");
        session.Left.MarkCount.Should().Be(3); // BranchA, BranchB, hidden b1.txt
        session.Left.HiddenMarkCount.Should().Be(1);
        session.Left.GetMarksSnapshot().Select(m => m.NormalizedPath).Should().BeEquivalentTo(
            @"D:\Work\BranchA",
            @"D:\Work\BranchB",
            @"D:\Work\BranchB\b1.txt");

        reads.Should().Be(readsAfterSetup);
        session.Right.MarkCount.Should().Be(0);
    }

    [Theory]
    [InlineData(@"D:\Work", 1)]
    [InlineData(@"D:\WORK", 0)]
    public async Task GoToPath_UsesStoredSpellingToDistinguishRoots(string storedPath, int expectedCount)
    {
        var posted = new ConcurrentQueue<Action>();
        using var session = new NavigationSession(@"D:\Work", (_, _) => new DirectoryListing([new("file", false)]),
            probe: (_, _) => new(PathTarget.Directory, storedPath));
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);
        await session.ExecuteAsync(ToggleMark);

        using var navigation = session.TryBeginGoToPath()!;
        await navigation.SubmitAsync(@"d:\WORK", error => error.Should().BeNull());
        Drain(posted);

        session.Active.Path.Should().Be(storedPath);
        session.Active.GetMarksSnapshot().Should().HaveCount(expectedCount);
    }

    [Fact]
    public async Task Move_RedirectedRootKeepsOnlyMarksKnownBeforeTheMove()
    {
        var posted = new ConcurrentQueue<Action>();
        using var session = new NavigationSession(@"D:\Work", (_, _) => new DirectoryListing(
            [new("original", false), new("recent", false)]));
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);
        await session.ExecuteAsync(ToggleMarkAndAdvance);
        var original = session.Left.GetMarksSnapshot().Single();
        var anchor = session.CaptureOperationAnchor();
        await session.ExecuteAsync(ToggleMark);
        session.Left.MarkCount.Should().Be(2);

        await session.RefreshAfterOperationAsync(new OperationRefreshPlan([], anchor, RenamedPath: new(@"D:\Work", @"E:\new")));

        session.Left.GetMarksSnapshot().Should().Equal(original with { NormalizedPath = @"E:\new\original" });
    }

    [Fact]
    public async Task Move_OnlyRetainsMarksInsideFinalPaneRoot()
    {
        var posted = new ConcurrentQueue<Action>();
        using var session = new NavigationSession(@"D:\Work", (_, _) => new DirectoryListing(
            [new("inside", false), new("outside", false), new("stay", false)]));
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);
        await session.ExecuteAsync(SwitchPane);
        await session.ExecuteAsync(MarkAll);
        await session.ExecuteAsync(SwitchPane);

        await session.RefreshAfterOperationAsync(new OperationRefreshPlan([], RenamedPaths:
        [
            new(@"D:\Work\inside", @"D:\Work\sub\inside"),
            new(@"D:\Work\outside", @"D:\Work-old\outside")
        ]));
        await session.RefreshAfterOperationAsync(new OperationRefreshPlan([], RenamedPath: new(@"D:\Work", @"E:\new")));

        session.Right.Path.Should().Be(@"E:\new");
        session.Right.GetMarksSnapshot().Select(mark => mark.NormalizedPath).Should().Equal(
            @"E:\new\sub\inside", @"E:\new\stay");
        session.Left.GetMarksSnapshot().Should().BeEmpty();
    }

    [Fact]
    public async Task CollapseAll_RecomputesHiddenMarksAndKeepsExistingBatchSnapshotImmutable()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [@"D:\Work"] = new([new("src", true), new("README.md", false)]),
            [@"D:\Work\src"] = new([new("Program.cs", false)])
        };
        var posted = new ConcurrentQueue<Action>();
        using var session = new NavigationSession(@"D:\Work", (p, _) => fs[p]);
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        await session.ExecuteAsync(Expand); // src
        Drain(posted);
        await session.ExecuteAsync(Down); // Program.cs
        await session.ExecuteAsync(ToggleMark);
        await session.ExecuteAsync(Down); // README.md
        await session.ExecuteAsync(ToggleMark);

        var markVersionBefore = session.Left.MarkVersion;
        var beforeBatch = Paelyx.Twyx.Application.Operations.FileOperationWorkflow.PlanTransfer(
            session, Paelyx.Twyx.Application.Operations.FileOperationKind.Copy).Batch!;
        beforeBatch.HiddenMarkCount.Should().Be(0);

        await session.ExecuteAsync(CollapseAll);

        session.Left.MarkVersion.Should().Be(markVersionBefore);
        session.Left.MarkCount.Should().Be(2);
        session.Left.HiddenMarkCount.Should().Be(1);
        beforeBatch.Prepare(CancellationToken.None).HiddenMarkCount.Should().Be(0);

        var afterBatch = Paelyx.Twyx.Application.Operations.FileOperationWorkflow.PlanTransfer(
            session, Paelyx.Twyx.Application.Operations.FileOperationKind.Copy).Batch!;
        afterBatch.Prepare(CancellationToken.None).HiddenMarkCount.Should().Be(1);
    }

    [Theory]
    [InlineData(@"C:\")]
    [InlineData(@"\\server\share")]
    [InlineData(@"D:\src")]
    public async Task CollapseAll_FlatTreeHiddenMarks_HandleDriveUncPrefixAndSameNamedChildren(string rootPath)
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [rootPath] = new([new("alpha", true), new("Program.cs", false)]),
            [Path.Combine(rootPath, "alpha")] = new([new("Program.cs", false), new("nested.txt", false)])
        };
        var posted = new ConcurrentQueue<Action>();
        using var session = new NavigationSession(rootPath, (p, _) => fs[p]);
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        await session.ExecuteAsync(Expand); // alpha
        Drain(posted);
        await session.ExecuteAsync(Down); // alpha\nested.txt
        await session.ExecuteAsync(ToggleMark);
        await session.ExecuteAsync(Down); // alpha\Program.cs
        await session.ExecuteAsync(ToggleMark);
        await session.ExecuteAsync(Down); // root Program.cs
        await session.ExecuteAsync(ToggleMark);

        var beforeSnapshot = session.Left.CaptureHiddenMarkIds();
        beforeSnapshot.Should().BeNull();

        await session.ExecuteAsync(CollapseAll);

        session.Left.MarkCount.Should().Be(3);
        session.Left.HiddenMarkCount.Should().Be(2);
        var marksByPath = session.Left.GetMarksSnapshot()
            .ToDictionary(m => m.NormalizedPath, m => m.Id, StringComparer.Ordinal);
        var afterCollapse = session.Left.CaptureHiddenMarkIds()!;
        afterCollapse.Should().BeEquivalentTo(new[]
        {
            marksByPath[Paelyx.Twyx.Application.Paths.PathComparison.Normalize(Path.Combine(rootPath, "alpha", "nested.txt"))],
            marksByPath[Paelyx.Twyx.Application.Paths.PathComparison.Normalize(Path.Combine(rootPath, "alpha", "Program.cs"))]
        });

        // Root Program.cs stays marked, alpha\Program.cs and alpha\nested.txt are hidden
        session.Left.IsMarked(session.Left.EntryAt(1)).Should().BeTrue();
        session.Left.IsMarked(session.Left.EntryAt(0)).Should().BeFalse();

        // Prefix collision check: sibling root mark outside D:\src is counted as hidden with exact IDs
        if (rootPath == @"D:\src")
        {
            var marks = new PaneMarks();
            marks.Toggle(@"D:\src\Program.cs", isDirectory: false, out _);
            marks.Toggle(@"D:\src-old\Program.cs", isDirectory: false, out _);
            marks.Toggle(@"D:\src\alpha\Program.cs", isDirectory: false, out _);
            var idsByPath = marks.Snapshot()
                .ToDictionary(m => m.NormalizedPath, m => m.Id, StringComparer.Ordinal);
            var tree = new Paelyx.Twyx.Application.Navigation.Tree.DirectoryTree(rootPath, fs[rootPath], _ => { });
            var (visible, hidden) = marks.PartitionTreeMarks(tree);
            visible.Should().ContainSingle().Which.Should().Be((idsByPath[@"D:\src\Program.cs"], "Program.cs"));
            hidden.Should().NotBeNull().And.BeEquivalentTo(new[]
            {
                idsByPath[@"D:\src-old\Program.cs"],
                idsByPath[@"D:\src\alpha\Program.cs"]
            });
        }
    }

    private static void Drain(ConcurrentQueue<Action> posted)
    {
        while (posted.TryDequeue(out var callback))
            callback();
    }
}
