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
        var posted = new Queue<Action>();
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
        session.Left.IsMarked(0).Should().BeTrue();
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
        var posted = new Queue<Action>();
        using var session = new NavigationSession(@"D:\Work", (_, _) =>
        {
            reads++;
            return listing;
        });
        session.Resize(3); // 1 row [..] + 2 visible entries -> c.txt is off-screen
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        // Cursor on [..] -> Space and Insert do nothing
        await session.ExecuteAsync(Home);
        session.Left.IsParentSelected.Should().BeTrue();
        await session.ExecuteAsync(ToggleMark);
        await session.ExecuteAsync(ToggleMarkAndAdvance);
        session.Left.MarkCount.Should().Be(0);
        session.Left.IsParentSelected.Should().BeTrue();

        // MarkAll from [..] marks all rows including off-screen c.txt without disk I/O
        await session.ExecuteAsync(MarkAll);
        reads.Should().Be(1);
        session.Left.MarkCount.Should().Be(3);
        session.Left.HiddenMarkCount.Should().Be(0);
        session.Left.IsMarked(2).Should().BeTrue();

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
        var posted = new Queue<Action>();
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
        session.Left.ApplyPath(@"d:\work", fs[@"D:\Work"], fileIndex: 2);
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
        var posted = new Queue<Action>();
        using var session = new NavigationSession(@"D:\Case", (_, _) => rootListing);
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        // Mark only "A", verify "a" is NOT marked
        await session.ExecuteAsync(ToggleMark);
        session.Left.EntryAt(0).Entry.Name.Should().Be("A");
        session.Left.IsMarked(0).Should().BeTrue();
        session.Left.IsMarked(1).Should().BeFalse();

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
        session.Left.IsMarked(0).Should().BeFalse();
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
        var posted = new Queue<Action>();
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
        var posted = new Queue<Action>();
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
    public async Task Marks_FilterProjectionExcludesContextAncestorsAndPreservesHiddenMarks()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [@"D:\Work"] = new([new("src", true), new("other.txt", false)]),
            [@"D:\Work\src"] = new([new("match1.cs", false), new("match2.cs", false), new("skip.txt", false)])
        };
        var posted = new Queue<Action>();
        using var session = new NavigationSession(@"D:\Work", (p, _) => fs[p]);
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        // Mark other.txt first, then expand src
        await session.ExecuteAsync(Down); // other.txt
        await session.ExecuteAsync(ToggleMark);
        await session.ExecuteAsync(Up); // src
        await session.ExecuteAsync(Expand);
        Drain(posted);

        var srcRow = session.Left.EntryAt(0);
        var match1Row = session.Left.EntryAt(1);
        var match2Row = session.Left.EntryAt(2);

        // Apply simulated filter projection: src is context-only ancestor (IsEligible=false), match1 & match2 are direct matches
        session.Left.SetProjectionOverride(
        [
            new ProjectedPaneRow(srcRow, IsEligible: false),
            new ProjectedPaneRow(match1Row, IsEligible: true),
            new ProjectedPaneRow(match2Row, IsEligible: true)
        ]);

        // other.txt is now hidden by filter!
        session.Left.MarkCount.Should().Be(1);
        session.Left.HiddenMarkCount.Should().Be(1);

        // Cursor on context ancestor (row 0) -> Space and Insert do nothing
        session.Left.Cursor.Should().Be(0);
        await session.ExecuteAsync(ToggleMark);
        await session.ExecuteAsync(ToggleMarkAndAdvance);
        session.Left.MarkCount.Should().Be(1);
        session.Left.Cursor.Should().Be(0);

        // Ctrl+A adds ONLY direct matches (match1, match2) and preserves hidden other.txt
        await session.ExecuteAsync(MarkAll);
        session.Left.MarkCount.Should().Be(3);
        session.Left.HiddenMarkCount.Should().Be(1);
        session.Left.IsMarked(srcRow).Should().BeFalse();
        session.Left.IsMarked(match1Row).Should().BeTrue();
        session.Left.IsMarked(match2Row).Should().BeTrue();

        // Zero-match filter hides all 3 marks
        session.Left.SetProjectionOverride([]);
        session.Left.MarkCount.Should().Be(3);
        session.Left.HiddenMarkCount.Should().Be(3);
        await session.ExecuteAsync(ToggleMark);
        session.Left.MarkCount.Should().Be(3);

        // Clearing filter restores view and preserves all 3 marks
        session.Left.SetProjectionOverride(null);
        session.Left.MarkCount.Should().Be(3);
        session.Left.HiddenMarkCount.Should().Be(0);
    }

    private static void Drain(Queue<Action> posted)
    {
        while (posted.Count > 0)
            posted.Dequeue()();
    }
}
