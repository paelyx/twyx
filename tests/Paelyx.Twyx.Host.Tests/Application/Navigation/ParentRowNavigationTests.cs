using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Navigation.Refresh;
using Paelyx.Twyx.Application.Paths;
using Xunit;
using static Paelyx.Twyx.Application.Navigation.NavigationCommand;

namespace Paelyx.Twyx.Host.Tests.Application.Navigation;

public sealed class ParentRowNavigationTests
{
    [Theory]
    [InlineData(@"C:\", null, false)]
    [InlineData(@"C:\Work", @"C:\", true)]
    [InlineData(@"C:\Work\Sub", @"C:\Work", true)]
    [InlineData(@"\\server\share", null, false)]
    [InlineData(@"\\server\share\dir", @"\\server\share", true)]
    public void PathComparison_GetParentPath_DistinguishesRootsAndSubfolders(string path, string? expectedParent, bool hasParent)
    {
        var parent = PathComparison.GetParentPath(path);
        parent.Should().Be(expectedParent);
        (!string.IsNullOrEmpty(parent)).Should().Be(hasParent);
    }

    [Fact]
    public async Task EnterOnParentRow_MatchesBackspaceAndSelectsPreviousFolder()
    {
        var reads = new List<string>();
        var posted = new Queue<Action>();
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [@"C:\"] = new([new("Alpha", true), new("Work", true), new("file.txt", false)]),
            [@"C:\Work"] = new([new("Sub", true), new("notes.txt", false)])
        };
        using var session = new NavigationSession(
            @"C:\Work",
            (path, _) =>
            {
                reads.Add(path);
                return fs[path];
            });
        session.Resize(10);

        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);
        reads.Clear();

        var pane = session.Left;
        pane.HasParent.Should().BeTrue();
        pane.IsParentSelected.Should().BeFalse();
        pane.Cursor.Should().Be(0);
        pane.EntryCount.Should().Be(2); // [..] is not in EntryCount

        // Up from entry 0 selects [..] and bumps UserNavigationVersion
        var versionBefore = pane.UserNavigationVersion;
        await session.ExecuteAsync(Up);
        pane.IsParentSelected.Should().BeTrue();
        pane.Cursor.Should().BeNull();
        pane.SelectedEntry.Should().BeNull();
        pane.IsReadyForEntryOperation.Should().BeFalse();
        pane.IsReadyForDirectoryOperation.Should().BeTrue();
        pane.UserNavigationVersion.Should().BeGreaterThan(versionBefore);

        // Expand / Collapse on [..] do nothing
        await session.ExecuteAsync(Expand);
        await session.ExecuteAsync(Collapse);
        pane.IsParentSelected.Should().BeTrue();
        reads.Should().BeEmpty();

        // Enter on [..] performs single parent read and selects Work\
        await session.ExecuteAsync(Open);
        Drain(posted);
        reads.Should().Equal(@"C:\");
        pane.Path.Should().Be(@"C:\");
        pane.HasParent.Should().BeFalse();
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("Work");
        pane.SelectedEntry!.Value.Entry.IsDirectory.Should().BeTrue();
    }

    [Fact]
    public async Task ParentRow_FailedOpenRestoresDirectoryAndKeepsCursorOnParent()
    {
        var posted = new Queue<Action>();
        using var session = new NavigationSession(
            @"C:\Work",
            (path, _) => path == @"C:\"
                ? DirectoryListing.Failure(DirectoryReadError.AccessDenied)
                : new DirectoryListing([new("notes.txt", false)]));
        session.Resize(10);

        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        await session.ExecuteAsync(Home);
        session.Left.IsParentSelected.Should().BeTrue();

        await session.ExecuteAsync(Open);
        Drain(posted);

        session.Left.Path.Should().Be(@"C:\Work");
        session.Left.OpenError.Should().Be(DirectoryReadError.AccessDenied);
        session.Left.IsParentSelected.Should().BeTrue();
        session.Left.Cursor.Should().BeNull();
    }

    [Fact]
    public async Task EmptySubfolderAndEmptyRoot_InitializeSelectionDifferently()
    {
        var posted = new Queue<Action>();
        using var subSession = new NavigationSession(@"C:\Empty", (_, _) => new DirectoryListing([]));
        subSession.Resize(10);
        await subSession.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        subSession.Left.HasParent.Should().BeTrue();
        subSession.Left.IsParentSelected.Should().BeTrue();
        subSession.Left.Cursor.Should().BeNull();
        subSession.Left.EntryCount.Should().Be(0);

        using var rootSession = new NavigationSession(@"C:\", (_, _) => new DirectoryListing([]));
        rootSession.Resize(10);
        await rootSession.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        rootSession.Left.HasParent.Should().BeFalse();
        rootSession.Left.IsParentSelected.Should().BeFalse();
        rootSession.Left.Cursor.Should().BeNull();
        rootSession.Left.EntryCount.Should().Be(0);
    }

    [Fact]
    public async Task ParentRow_PreservedAcrossSortTabRefreshAndBackgroundUpdate_SelectsCreatedItem()
    {
        var posted = new Queue<Action>();
        var listing = new DirectoryListing([new("b.txt", false), new("a.txt", false)]);
        using var session = new NavigationSession(@"C:\Work", (_, _) => listing);
        session.Resize(10);

        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        await session.ExecuteAsync(Home);
        session.Left.IsParentSelected.Should().BeTrue();

        await session.ExecuteAsync(SortBySize);
        Drain(posted);
        session.Left.IsParentSelected.Should().BeTrue();

        await session.ExecuteAsync(SwitchPane);
        await session.ExecuteAsync(SwitchPane);
        session.Left.IsParentSelected.Should().BeTrue();

        await session.ExecuteAsync(Refresh);
        Drain(posted);
        session.Left.IsParentSelected.Should().BeTrue();

        // Background silent refresh preserves [..]
        listing = new DirectoryListing([new("b.txt", false), new("a.txt", false), new("c.txt", false)]);
        await session.RefreshAfterOperationAsync(new OperationRefreshPlan([@"C:\Work"]));
        Drain(posted);
        session.Left.IsParentSelected.Should().BeTrue();

        // Creating a new item (F7 / Alt+N) selects the created entry even when cursor was on [..]
        var anchor = session.Left.CaptureAnchor();
        listing = new DirectoryListing([new("b.txt", false), new("a.txt", false), new("c.txt", false), new("new.txt", false)]);
        await session.RefreshAfterOperationAsync(new OperationRefreshPlan(
            [@"C:\Work"],
            OriginAnchor: anchor,
            SelectionKind: RefreshSelectionKind.SelectName,
            TargetParentPath: @"C:\Work",
            TargetEntryName: "new.txt"));
        Drain(posted);
        session.Left.IsParentSelected.Should().BeFalse();
        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be("new.txt");
    }

    [Fact]
    public async Task SingleContentRow_TransitionsBetweenParentRowAndEntries()
    {
        var posted = new Queue<Action>();
        using var session = new NavigationSession(
            @"C:\Work",
            (_, _) => new DirectoryListing([new("a.txt", false), new("b.txt", false), new("c.txt", false)]));
        session.Resize(1);

        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);
        var pane = session.Left;

        pane.Cursor.Should().Be(0);
        pane.IsParentSelected.Should().BeFalse();

        await session.ExecuteAsync(Up);
        pane.IsParentSelected.Should().BeTrue();
        pane.Cursor.Should().BeNull();
        pane.Top.Should().Be(0);

        await session.ExecuteAsync(Down);
        pane.IsParentSelected.Should().BeFalse();
        pane.Cursor.Should().Be(0);

        await session.ExecuteAsync(Down);
        pane.Cursor.Should().Be(1);
        pane.Top.Should().Be(1);

        await session.ExecuteAsync(Home);
        pane.IsParentSelected.Should().BeTrue();
        pane.Top.Should().Be(0);

        await session.ExecuteAsync(End);
        pane.IsParentSelected.Should().BeFalse();
        pane.Cursor.Should().Be(2);
        pane.Top.Should().Be(2);

        await session.ExecuteAsync(PageUp);
        pane.Cursor.Should().Be(1);
        await session.ExecuteAsync(PageUp);
        pane.Cursor.Should().Be(0);
        await session.ExecuteAsync(PageUp);
        pane.IsParentSelected.Should().BeTrue();

        await session.ExecuteAsync(PageDown);
        pane.IsParentSelected.Should().BeFalse();
        pane.Cursor.Should().Be(0);
    }

    [Fact]
    public async Task PageDownAndHome_UpdateScrollTopCorrectlyWithParentRow()
    {
        var posted = new Queue<Action>();
        var entries = Enumerable.Range(0, 30).Select(i => new DirectoryEntry($"f-{i:00}.txt", false)).ToArray();
        using var session = new NavigationSession(@"C:\Work", (_, _) => new DirectoryListing([.. entries]));
        session.Resize(10); // 1 [..] + 9 entries

        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        await session.ExecuteAsync(End);
        session.Left.Cursor.Should().Be(29);
        session.Left.Top.Should().Be(21); // 30 - 9

        await session.ExecuteAsync(Home);
        session.Left.IsParentSelected.Should().BeTrue();
        session.Left.Top.Should().Be(0);

        await session.ExecuteAsync(PageDown);
        session.Left.IsParentSelected.Should().BeFalse();
        session.Left.Cursor.Should().Be(8);
        session.Left.Top.Should().Be(0);
    }

    [Fact]
    public async Task BranchDownFromParentRow_JumpsToFirstExpandedBranchOrFallsBackToFirstEntry()
    {
        var posted = new Queue<Action>();
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [@"C:\Work"] = new([
                new("a", true),
                new("b", true),
                new("c", true),
                new("d", true),
                new("e", true),
                new("f", true)
            ]),
            [@"C:\Work\f"] = new([new("child.txt", false)]),
            [@"C:\Work\a"] = new([new("first.txt", false)])
        };
        using var session = new NavigationSession(@"C:\Work", (path, _) => fs[path]);
        session.Resize(4); // 1 [..] + 3 entry rows

        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        // No expanded branches: Ctrl+Up stays on [..], Ctrl+Down falls back to entry 0
        await session.ExecuteAsync(Home);
        session.Left.IsParentSelected.Should().BeTrue();
        await session.ExecuteAsync(BranchUp);
        session.Left.IsParentSelected.Should().BeTrue();
        await session.ExecuteAsync(BranchDown);
        session.Left.IsParentSelected.Should().BeFalse();
        session.Left.Cursor.Should().Be(0);

        // Expand f (index 5), return to [..], then Ctrl+Down jumps directly to f and scrolls it into view
        await session.ExecuteAsync(End);
        await session.ExecuteAsync(Expand);
        Drain(posted);
        await session.ExecuteAsync(Home);
        session.Left.IsParentSelected.Should().BeTrue();
        session.Left.Top.Should().Be(0);

        await session.ExecuteAsync(BranchDown);
        session.Left.IsParentSelected.Should().BeFalse();
        session.Left.Cursor.Should().Be(5);
        session.Left.Top.Should().Be(3); // EffectiveEntryRows(4, true) == 3 -> first visible is 5 - 3 + 1 = 3
        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be("f");

        // Expand a (index 0) as well: Ctrl+Down from [..] jumps to the first expanded branch (index 0)
        await session.ExecuteAsync(Home);
        await session.ExecuteAsync(Down);
        await session.ExecuteAsync(Expand);
        Drain(posted);
        await session.ExecuteAsync(Home);

        await session.ExecuteAsync(BranchDown);
        session.Left.IsParentSelected.Should().BeFalse();
        session.Left.Cursor.Should().Be(0);
        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be("a");
    }

    [Fact]
    public async Task NestedFolderExit_EnterOnParentRowMatchesBackspaceWithChangedSortAndScroll()
    {
        var entries = Enumerable.Range(0, 11)
            .Select(i => new DirectoryEntry($"dir-{i:00}", true))
            .Append(new DirectoryEntry("a-sub", true))
            .ToArray();
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [@"C:\Work"] = new([.. entries]),
            [@"C:\Work\a-sub"] = new([new("inside.txt", false)])
        };

        async Task<DirectoryPane> RunExitAsync(bool useEnterOnParentRow)
        {
            var posted = new Queue<Action>();
            var session = new NavigationSession(@"C:\Work\a-sub", (path, _) => fs[path]);
            session.Resize(6); // In C:\Work, HasParent == true -> EffectiveEntryRows(6, true) == 5

            await session.StartAsync(posted.Enqueue, () => { });
            Drain(posted);

            // Switch to Name Descending so "a-sub" sorts last (index 11) and requires scrolling
            await session.ExecuteAsync(SortByName);
            Drain(posted);
            session.Left.Sort.Should().Be(new PaneSort(PaneSortColumn.Name, SortDirection.Descending));

            if (useEnterOnParentRow)
            {
                await session.ExecuteAsync(Home);
                session.Left.IsParentSelected.Should().BeTrue();
                await session.ExecuteAsync(Open);
            }
            else
            {
                await session.ExecuteAsync(Parent);
            }

            Drain(posted);
            return session.Left;
        }

        var viaEnter = await RunExitAsync(useEnterOnParentRow: true);
        var viaBackspace = await RunExitAsync(useEnterOnParentRow: false);

        foreach (var pane in new[] { viaEnter, viaBackspace })
        {
            pane.Path.Should().Be(@"C:\Work");
            pane.HasParent.Should().BeTrue();
            pane.IsParentSelected.Should().BeFalse();
            pane.Sort.Should().Be(new PaneSort(PaneSortColumn.Name, SortDirection.Descending));
            pane.Cursor.Should().Be(11);
            pane.Top.Should().Be(7); // 12 entries - 5 effective entry rows = 7
            pane.SelectedEntry!.Value.Entry.Name.Should().Be("a-sub");
        }

        (viaEnter.Path, viaEnter.HasParent, viaEnter.IsParentSelected, viaEnter.Cursor, viaEnter.Top, viaEnter.Sort, viaEnter.SelectedEntry)
            .Should().Be((viaBackspace.Path, viaBackspace.HasParent, viaBackspace.IsParentSelected, viaBackspace.Cursor, viaBackspace.Top, viaBackspace.Sort, viaBackspace.SelectedEntry));
    }

    private static void Drain(Queue<Action> posted)
    {
        while (posted.Count > 0)
            posted.Dequeue()();
    }
}
