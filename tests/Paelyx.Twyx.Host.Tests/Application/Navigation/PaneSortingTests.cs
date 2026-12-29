using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Navigation.Refresh;
using Paelyx.Twyx.Application.Navigation.Sorting;
using Paelyx.Twyx.Application.Paths;
using Xunit;
using static Paelyx.Twyx.Application.Navigation.NavigationCommand;

namespace Paelyx.Twyx.Host.Tests.Application.Navigation;

public class PaneSortingTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Start_SortsShuffledListingWithDirectoriesFirstByNameAscending()
    {
        var data = new Builder()
            .WithRootListing(
                FileEntry("alpha.txt", 10, BaseTime),
                DirEntry("zeta", BaseTime),
                FileEntry("Beta.txt", 20, BaseTime),
                DirEntry("Beta", BaseTime),
                DirEntry("beta", BaseTime),
                DirEntry("alpha", BaseTime))
            .WithExpectedNames("alpha", "Beta", "beta", "zeta", "alpha.txt", "Beta.txt");

        using var harness = await PrepareAsync(data);

        harness.Session.Left.Sort.Should().Be(new PaneSort(PaneSortColumn.Name, SortDirection.Ascending));
        harness.Session.Right.Sort.Should().Be(new PaneSort(PaneSortColumn.Name, SortDirection.Ascending));
        harness.Session.Left.VisibleListing.Should().BeSameAs(harness.Session.Right.VisibleListing);
        harness.ReadCalls.Should().Be(1);
        harness.EntryNames(harness.Session.Left).Should().Equal(data.ExpectedNames);
    }

    [Fact]
    public async Task SortCommands_FollowExactTransitionSequenceAndResetDirectionOnColumnSwitch()
    {
        var data = new Builder()
            .WithRootListing(DirEntry("docs", BaseTime), FileEntry("notes.txt", 100, BaseTime));
        using var harness = await PrepareAsync(data);
        var pane = harness.Session.Left;

        // Plan sequence: Ctrl+S, Ctrl+S, Ctrl+N, Ctrl+N, Ctrl+N
        pane.Sort.Should().Be(new PaneSort(PaneSortColumn.Name, SortDirection.Ascending));
        await harness.ExecuteAndDrainAsync(SortBySize);
        pane.Sort.Should().Be(new PaneSort(PaneSortColumn.Size, SortDirection.Descending));
        await harness.ExecuteAndDrainAsync(SortBySize);
        pane.Sort.Should().Be(new PaneSort(PaneSortColumn.Size, SortDirection.Ascending));
        await harness.ExecuteAndDrainAsync(SortByName);
        pane.Sort.Should().Be(new PaneSort(PaneSortColumn.Name, SortDirection.Ascending));
        await harness.ExecuteAndDrainAsync(SortByName);
        pane.Sort.Should().Be(new PaneSort(PaneSortColumn.Name, SortDirection.Descending));
        await harness.ExecuteAndDrainAsync(SortByName);
        pane.Sort.Should().Be(new PaneSort(PaneSortColumn.Name, SortDirection.Ascending));

        // Reset direction when switching column: Size ↑ -> Type ↑ -> Size ↓
        await harness.ExecuteAndDrainAsync(SortBySize);
        await harness.ExecuteAndDrainAsync(SortBySize);
        pane.Sort.Should().Be(new PaneSort(PaneSortColumn.Size, SortDirection.Ascending));
        await harness.ExecuteAndDrainAsync(SortByType);
        pane.Sort.Should().Be(new PaneSort(PaneSortColumn.Type, SortDirection.Ascending));
        await harness.ExecuteAndDrainAsync(SortBySize);
        pane.Sort.Should().Be(new PaneSort(PaneSortColumn.Size, SortDirection.Descending));

        harness.ReadCalls.Should().Be(1);
    }

    [Theory]
    [InlineData(PaneSortColumn.Name, SortDirection.Descending)]
    [InlineData(PaneSortColumn.Type, SortDirection.Ascending)]
    [InlineData(PaneSortColumn.Type, SortDirection.Descending)]
    [InlineData(PaneSortColumn.Date, SortDirection.Descending)]
    [InlineData(PaneSortColumn.Date, SortDirection.Ascending)]
    [InlineData(PaneSortColumn.Size, SortDirection.Descending)]
    [InlineData(PaneSortColumn.Size, SortDirection.Ascending)]
    public async Task SortByName_FromEveryNonDefaultStateReturnsNameAscendingInSinglePress(
        PaneSortColumn startColumn, SortDirection startDirection)
    {
        var data = new Builder()
            .WithRootListing(DirEntry("b", BaseTime), FileEntry("a.txt", 1, BaseTime));
        using var harness = await PrepareAsync(data);
        var pane = harness.Session.Left;

        var command = startColumn switch
        {
            PaneSortColumn.Name => SortByName,
            PaneSortColumn.Type => SortByType,
            PaneSortColumn.Date => SortByDate,
            PaneSortColumn.Size => SortBySize,
            _ => throw new ArgumentOutOfRangeException(nameof(startColumn))
        };

        await harness.ExecuteAndDrainAsync(command);
        if (pane.Sort.Direction != startDirection)
            await harness.ExecuteAndDrainAsync(command);

        pane.Sort.Should().Be(new PaneSort(startColumn, startDirection));

        await harness.ExecuteAndDrainAsync(SortByName);

        pane.Sort.Should().Be(new PaneSort(PaneSortColumn.Name, SortDirection.Ascending));
    }

    [Fact]
    public async Task SortByName_TogglesBothDirectionsKeepingFoldersFirstAndReturnsOnThirdPress()
    {
        var data = new Builder()
            .WithRootListing(
                FileEntry("b.txt", 10, BaseTime),
                FileEntry("a.txt", 20, BaseTime),
                DirEntry("Zed", BaseTime),
                DirEntry("Alpha", BaseTime));
        using var harness = await PrepareAsync(data);
        var pane = harness.Session.Left;

        harness.EntryNames(pane).Should().Equal("Alpha", "Zed", "a.txt", "b.txt");

        await harness.ExecuteAndDrainAsync(SortByName); // Name ↓
        pane.Sort.Should().Be(new PaneSort(PaneSortColumn.Name, SortDirection.Descending));
        harness.EntryNames(pane).Should().Equal("Zed", "Alpha", "b.txt", "a.txt");

        await harness.ExecuteAndDrainAsync(SortByName); // Name ↑
        pane.Sort.Should().Be(new PaneSort(PaneSortColumn.Name, SortDirection.Ascending));
        harness.EntryNames(pane).Should().Equal("Alpha", "Zed", "a.txt", "b.txt");

        harness.ReadCalls.Should().Be(1);
    }

    [Fact]
    public async Task SortByType_HandlesExtensionlessFilesCaseInsensitiveExtensionsTiesAndFoldersAtEnd()
    {
        var data = new Builder()
            .WithRootListing(
                DirEntry("z.dir", BaseTime),
                DirEntry("docs.v2", BaseTime),
                FileEntry("README", 50, BaseTime),
                FileEntry(".gitignore", 20, BaseTime),
                FileEntry("name.", 30, BaseTime),
                FileEntry("archive.tar.gz", 100, BaseTime),
                FileEntry("b.TXT", 10, BaseTime),
                FileEntry("a.txt", 10, BaseTime),
                FileEntry("App.cs", 10, BaseTime));
        using var harness = await PrepareAsync(data);
        var pane = harness.Session.Left;

        // Type ↑: extensionless first (A-Z), then cs, gz, txt (a.txt before b.TXT), then folders A-Z
        await harness.ExecuteAndDrainAsync(SortByType);
        pane.Sort.Should().Be(new PaneSort(PaneSortColumn.Type, SortDirection.Ascending));
        harness.EntryNames(pane).Should().Equal(
            ".gitignore", "name.", "README",
            "App.cs",
            "archive.tar.gz",
            "a.txt", "b.TXT",
            "docs.v2", "z.dir");

        // Type ↓: txt (ties still A-Z: a.txt before b.TXT), gz, cs, extensionless last among files (A-Z), folders at end A-Z
        await harness.ExecuteAndDrainAsync(SortByType);
        pane.Sort.Should().Be(new PaneSort(PaneSortColumn.Type, SortDirection.Descending));
        harness.EntryNames(pane).Should().Equal(
            "a.txt", "b.TXT",
            "archive.tar.gz",
            "App.cs",
            ".gitignore", "name.", "README",
            "docs.v2", "z.dir");

        // Third press returns to Type ↑
        await harness.ExecuteAndDrainAsync(SortByType);
        pane.Sort.Should().Be(new PaneSort(PaneSortColumn.Type, SortDirection.Ascending));
        harness.EntryNames(pane).Should().Equal(
            ".gitignore", "name.", "README",
            "App.cs",
            "archive.tar.gz",
            "a.txt", "b.TXT",
            "docs.v2", "z.dir");

        harness.ReadCalls.Should().Be(1);
    }

    [Fact]
    public async Task SortByDate_MixesFoldersWithFilesByFullUtcTimestampAndBreaksTiesAscending()
    {
        var older = new DateTimeOffset(2026, 12, 26, 9, 0, 0, TimeSpan.Zero);
        var mid = new DateTimeOffset(2026, 12, 26, 12, 30, 15, TimeSpan.Zero);
        var newer = new DateTimeOffset(2026, 12, 26, 12, 30, 16, TimeSpan.Zero); // 1 second later on same day

        var data = new Builder()
            .WithRootListing(
                DirEntry("BFolder", mid),
                FileEntry("a.txt", 10, mid),
                DirEntry("OldDir", older),
                FileEntry("new.txt", 10, newer),
                DirEntry("AFolder", mid));
        using var harness = await PrepareAsync(data);
        var pane = harness.Session.Left;

        // Date ↓: newest first, ties broken A-Z regardless of folder/file
        await harness.ExecuteAndDrainAsync(SortByDate);
        pane.Sort.Should().Be(new PaneSort(PaneSortColumn.Date, SortDirection.Descending));
        harness.EntryNames(pane).Should().Equal("new.txt", "a.txt", "AFolder", "BFolder", "OldDir");

        // Date ↑: oldest first, ties still broken A-Z
        await harness.ExecuteAndDrainAsync(SortByDate);
        pane.Sort.Should().Be(new PaneSort(PaneSortColumn.Date, SortDirection.Ascending));
        harness.EntryNames(pane).Should().Equal("OldDir", "a.txt", "AFolder", "BFolder", "new.txt");

        // Third press returns to Date ↓
        await harness.ExecuteAndDrainAsync(SortByDate);
        pane.Sort.Should().Be(new PaneSort(PaneSortColumn.Date, SortDirection.Descending));
        harness.EntryNames(pane).Should().Equal("new.txt", "a.txt", "AFolder", "BFolder", "OldDir");

        harness.ReadCalls.Should().Be(1);
    }

    [Fact]
    public async Task SortBySize_ComparesRawBytesKeepsFoldersAfterZeroByteFilesAndBreaksTiesAscending()
    {
        var data = new Builder()
            .WithRootListing(
                DirEntry("ZFolder", BaseTime),
                DirEntry("AFolder", BaseTime),
                FileEntry("empty-b.txt", 0, BaseTime),
                FileEntry("empty-a.txt", 0, BaseTime),
                FileEntry("one-kb-exact.bin", 1_000, BaseTime),
                FileEntry("one-kb-plus-one.bin", 1_001, BaseTime),
                FileEntry("large.bin", 5_000_000, BaseTime));
        using var harness = await PrepareAsync(data);
        var pane = harness.Session.Left;

        // Size ↓: largest first, raw bytes distinguish 1001 vs 1000, 0-byte ties A-Z, folders at end A-Z
        await harness.ExecuteAndDrainAsync(SortBySize);
        pane.Sort.Should().Be(new PaneSort(PaneSortColumn.Size, SortDirection.Descending));
        harness.EntryNames(pane).Should().Equal(
            "large.bin", "one-kb-plus-one.bin", "one-kb-exact.bin",
            "empty-a.txt", "empty-b.txt",
            "AFolder", "ZFolder");

        // Size ↑: smallest first (0-byte ties still A-Z), folders STILL at end A-Z
        await harness.ExecuteAndDrainAsync(SortBySize);
        pane.Sort.Should().Be(new PaneSort(PaneSortColumn.Size, SortDirection.Ascending));
        harness.EntryNames(pane).Should().Equal(
            "empty-a.txt", "empty-b.txt",
            "one-kb-exact.bin", "one-kb-plus-one.bin", "large.bin",
            "AFolder", "ZFolder");

        // Third press returns to Size ↓
        await harness.ExecuteAndDrainAsync(SortBySize);
        pane.Sort.Should().Be(new PaneSort(PaneSortColumn.Size, SortDirection.Descending));

        harness.ReadCalls.Should().Be(1);
    }

    [Fact]
    public async Task Sort_PanesAreIndependentAndSortingDoesNotAffectInactivePane()
    {
        var data = new Builder()
            .WithRootListing(
                DirEntry("Docs", BaseTime),
                FileEntry("big.bin", 10_000, BaseTime),
                FileEntry("small.bin", 10, BaseTime));
        using var harness = await PrepareAsync(data);

        await harness.ExecuteAndDrainAsync(SortBySize);

        harness.Session.Left.Sort.Should().Be(new PaneSort(PaneSortColumn.Size, SortDirection.Descending));
        harness.Session.Right.Sort.Should().Be(new PaneSort(PaneSortColumn.Name, SortDirection.Ascending));
        harness.EntryNames(harness.Session.Left).Should().Equal("big.bin", "small.bin", "Docs");
        harness.EntryNames(harness.Session.Right).Should().Equal("Docs", "big.bin", "small.bin");
        harness.ReadCalls.Should().Be(1);
    }

    [Fact]
    public async Task Sort_RapidPressesUseLatestRequestedModeAndIgnoreStaleBackgroundResult()
    {
        var data = new Builder()
            .WithRootListing(
                DirEntry("Docs", BaseTime),
                FileEntry("big.bin", 10_000, BaseTime),
                FileEntry("small.bin", 10, BaseTime));
        using var harness = await PrepareAsync(data);

        // Press Ctrl+S twice before draining UI queue
        var firstSort = harness.Session.ExecuteAsync(SortBySize); // Size ↓
        var secondSort = harness.Session.ExecuteAsync(SortBySize); // Size ↑
        await Task.WhenAll(firstSort, secondSort);

        harness.Session.Left.Sort.Should().Be(new PaneSort(PaneSortColumn.Size, SortDirection.Ascending));
        harness.Drain();

        harness.Session.Left.Sort.Should().Be(new PaneSort(PaneSortColumn.Size, SortDirection.Ascending));
        harness.EntryNames(harness.Session.Left).Should().Equal("small.bin", "big.bin", "Docs");
        harness.ReadCalls.Should().Be(1);
    }

    [Fact]
    public async Task Sort_ChangedDuringInitialReadSortsOnlyChangedPaneWithoutExtraDiskRead()
    {
        var data = new Builder()
            .WithRootListing(
                DirEntry("Docs", BaseTime),
                FileEntry("small.bin", 10, BaseTime),
                FileEntry("big.bin", 10_000, BaseTime));
        using var harness = new Harness(data);
        harness.Session.Resize(10);

        await harness.Session.StartAsync(harness.Post, harness.OnChanged);
        // Before initial read completes on UI, change Left to Size ↓
        await harness.Session.ExecuteAsync(SortBySize);

        await harness.DrainUntilAsync(() =>
            harness.Session.Left.VisibleListing is not null &&
            harness.Session.Right.VisibleListing is not null);

        harness.ReadCalls.Should().Be(1);
        harness.Session.Left.Sort.Should().Be(new PaneSort(PaneSortColumn.Size, SortDirection.Descending));
        harness.EntryNames(harness.Session.Left).Should().Equal("big.bin", "small.bin", "Docs");
        harness.Session.Right.Sort.Should().Be(new PaneSort(PaneSortColumn.Name, SortDirection.Ascending));
        harness.EntryNames(harness.Session.Right).Should().Equal("Docs", "big.bin", "small.bin");
    }

    [Fact]
    public async Task Sort_ExpandedBranchesWithSameNamedFilesPreserveExpansionStateAndSelection()
    {
        var data = new Builder()
            .WithRootListing(
                DirEntry("a", BaseTime),
                DirEntry("b", BaseTime),
                DirEntry("empty", BaseTime),
                DirEntry("locked", BaseTime),
                FileEntry("huge.bin", 5_000, BaseTime))
            .WithListing(Path.Combine(Builder.RootPath, "a"),
                FileEntry("notes.txt", 100, BaseTime),
                FileEntry("big.bin", 9_000, BaseTime))
            .WithListing(Path.Combine(Builder.RootPath, "b"),
                FileEntry("notes.txt", 200, BaseTime),
                FileEntry("tiny.bin", 5, BaseTime))
            .WithListing(Path.Combine(Builder.RootPath, "empty"))
            .WithReadError(Path.Combine(Builder.RootPath, "locked"), DirectoryReadError.AccessDenied)
            .WithViewport(4);

        using var harness = await PrepareAsync(data);
        var pane = harness.Session.Left;

        // Expand a, b, empty, and fail locked
        await harness.ExecuteAndDrainAsync(Expand); // a
        await harness.MoveToNameAsync("b");
        await harness.ExecuteAndDrainAsync(Expand); // b
        await harness.MoveToNameAsync("empty");
        await harness.ExecuteAndDrainAsync(Expand); // empty
        await harness.MoveToNameAsync("locked");
        await harness.ExecuteAndDrainAsync(Expand); // locked -> AccessDenied

        // Select b\notes.txt specifically (same name exists in a\notes.txt)
        await harness.MoveToFullPathAsync(Path.Combine(Builder.RootPath, "b", "notes.txt"));
        var readsBeforeSort = harness.ReadCalls;

        // Switch to Size ↓ without reading disk
        await harness.ExecuteAndDrainAsync(SortBySize);

        harness.ReadCalls.Should().Be(readsBeforeSort);
        pane.SelectedEntry!.Value.FullPath.Should().Be(Path.Combine(Builder.RootPath, "b", "notes.txt"));
        pane.Cursor.Should().NotBeNull();
        pane.Cursor!.Value.Should().BeInRange(pane.Top, pane.Top + 3);

        // Verify order: huge.bin first, then folders A-Z (a, b, empty, locked) with sorted children
        var rows = Enumerable.Range(0, pane.EntryCount).Select(pane.EntryAt).ToArray();
        rows.Select(r => (r.Entry.Name, r.Depth, r.BranchState, r.BranchError)).Should().Equal(
            ("huge.bin", 0, BranchState.Collapsed, null),
            ("a", 0, BranchState.Expanded, null),
            ("big.bin", 1, BranchState.Collapsed, null),
            ("notes.txt", 1, BranchState.Collapsed, null),
            ("b", 0, BranchState.Expanded, null),
            ("notes.txt", 1, BranchState.Collapsed, null),
            ("tiny.bin", 1, BranchState.Collapsed, null),
            ("empty", 0, BranchState.Empty, null),
            ("locked", 0, BranchState.Collapsed, DirectoryReadError.AccessDenied));
    }

    [Fact]
    public async Task Sort_CursorMovedDuringBackgroundSortPreservesUsersNewSelection()
    {
        var data = new Builder()
            .WithRootListing(
                DirEntry("Docs", BaseTime),
                FileEntry("a.bin", 10, BaseTime),
                FileEntry("b.bin", 500, BaseTime),
                FileEntry("c.bin", 100, BaseTime))
            .WithViewport(2);
        using var harness = await PrepareAsync(data);
        var pane = harness.Session.Left;

        // Start sort to Size ↓ (queued in posted, not applied yet)
        await harness.Session.ExecuteAsync(SortBySize);

        // Before sort applies, user moves cursor to c.bin (row 3 in Name ↑)
        await harness.Session.ExecuteAsync(End);
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("c.bin");

        // Now background sort applies -> must keep cursor on c.bin and keep it visible!
        harness.Drain();
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("c.bin");
        pane.Cursor.Should().Be(1); // b.bin (0), c.bin (1), a.bin (2), Docs (3)
        pane.Cursor!.Value.Should().BeInRange(pane.Top, pane.Top + 1);
    }

    [Fact]
    public async Task Sort_PersistsAcrossOpenParentAndRefreshAfterRenameAndDelete()
    {
        var root = @"D:\Work";
        var sub = @"D:\Work\Sub";
        var data = new Builder()
            .WithRootPath(root)
            .WithRootListing(
                DirEntry("Sub", BaseTime),
                DirEntry("Alpha", BaseTime),
                FileEntry("big.bin", 5_000, BaseTime),
                FileEntry("small.bin", 50, BaseTime))
            .WithListing(sub,
                FileEntry("z-small.bin", 10, BaseTime),
                FileEntry("a-large.bin", 9_000, BaseTime));
        using var harness = await PrepareAsync(data);
        var pane = harness.Session.Left;

        await harness.ExecuteAndDrainAsync(SortBySize); // Size ↓
        await harness.MoveToNameAsync("Sub");

        // Open Sub -> keeps Size ↓
        await harness.ExecuteAndDrainAsync(Open);
        pane.Path.Should().Be(sub);
        pane.Sort.Should().Be(new PaneSort(PaneSortColumn.Size, SortDirection.Descending));
        harness.EntryNames(pane).Should().Equal("a-large.bin", "z-small.bin");

        // Parent -> returns to D:\Work in Size ↓ with Sub selected
        await harness.ExecuteAndDrainAsync(Parent);
        pane.Path.Should().Be(root);
        pane.Sort.Should().Be(new PaneSort(PaneSortColumn.Size, SortDirection.Descending));
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("Sub");
        harness.EntryNames(pane).Should().Equal("big.bin", "small.bin", "Alpha", "Sub");

        // Rename small.bin -> mid.bin and delete big.bin -> silent refresh preserves Size ↓
        var anchor = pane.CaptureAnchor();
        data.Listings[root] = new DirectoryListing([
            DirEntry("Sub", BaseTime),
            DirEntry("Alpha", BaseTime),
            FileEntry("mid.bin", 50, BaseTime)
        ]);
        await harness.Session.RefreshAfterOperationAsync(new OperationRefreshPlan(
            [root],
            OriginAnchor: anchor,
            SelectionKind: RefreshSelectionKind.SelectName,
            TargetParentPath: root,
            TargetEntryName: "mid.bin",
            RenamedPath: new PathRename(Path.Combine(root, "small.bin"), Path.Combine(root, "mid.bin"))));
        harness.Drain();

        harness.EntryNames(pane).Should().Equal("mid.bin", "Alpha", "Sub");
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("mid.bin");
    }

    [Fact]
    public async Task Sort_RecomputesOnFreshTreeWhenSilentRefreshCompletesDuringPendingSort()
    {
        var docsPath = Path.Combine(Builder.RootPath, "Docs");
        var data = new Builder()
            .WithRootListing(
                DirEntry("Docs", BaseTime),
                FileEntry("a.bin", 10, BaseTime),
                FileEntry("b.bin", 500, BaseTime))
            .WithListing(docsPath,
                FileEntry("d1.txt", 5, BaseTime));
        using var harness = await PrepareAsync(data);
        var pane = harness.Session.Left;

        // Expand Docs and select d1.txt
        await harness.ExecuteAndDrainAsync(Expand);
        await harness.Session.ExecuteAsync(Down);
        pane.SelectedEntry!.Value.FullPath.Should().Be(Path.Combine(docsPath, "d1.txt"));

        // Start sort to Size ↓ and hold its completion callback before applying it
        await harness.Session.ExecuteAsync(SortBySize);
        var staleSortCallback = harness.DequeuePending();

        // Refresh ONLY Docs (adds d2.txt = 50 B) and apply the refresh BEFORE the stale sort runs.
        // At this point Docs has d2.txt, d1.txt, while root is still in Name ↑ (Docs, a.bin, b.bin).
        data.Listings[docsPath] = new DirectoryListing([
            FileEntry("d1.txt", 5, BaseTime),
            FileEntry("d2.txt", 50, BaseTime)
        ]);
        await harness.Session.RefreshAfterOperationAsync(new OperationRefreshPlan([docsPath]));
        var refreshCallbacks = harness.DequeueAllPending();
        foreach (var callback in refreshCallbacks)
            callback();

        // Root is still unsorted (Docs at row 0), Docs has fresh d2.txt & d1.txt
        pane.EntryAt(0).Entry.Name.Should().Be("Docs");
        pane.EntryAt(1).Entry.Name.Should().Be("d2.txt");

        // Now deliver the stale sort callback: it must NOT apply its old snapshot
        staleSortCallback();
        pane.EntryAt(1).Entry.Name.Should().Be("d2.txt");

        // Wait for the recomputed tree sort to finish and verify fresh order + preserved selection
        await harness.DrainUntilAsync(() =>
            pane.EntryCount == 5 &&
            pane.EntryAt(0).Entry.Name == "b.bin");

        harness.EntryNames(pane).Should().Equal("b.bin", "a.bin", "Docs", "d2.txt", "d1.txt");
        pane.SelectedEntry!.Value.FullPath.Should().Be(Path.Combine(docsPath, "d1.txt"));
    }

    [Fact]
    public async Task Sort_ReturnToNameAscendingResortsBranchLoadedUnderPendingSizeSort()
    {
        var docsPath = Path.Combine(Builder.RootPath, "Docs");
        var data = new Builder()
            .WithRootListing(
                DirEntry("Docs", BaseTime),
                FileEntry("big.bin", 500, BaseTime),
                FileEntry("small.bin", 10, BaseTime))
            .WithListing(docsPath,
                FileEntry("a.txt", 1, BaseTime),
                FileEntry("b.txt", 2, BaseTime));
        using var harness = await PrepareAsync(data);
        var pane = harness.Session.Left;

        // Expand Docs under Name ↑ and hold its single read completion callback
        await harness.Session.ExecuteAsync(Expand);
        var branchRead = harness.DequeuePending();

        // Request Ctrl+S (Size ↓) on root and hold its single tree sort completion callback
        await harness.Session.ExecuteAsync(SortBySize);
        var staleRootSort = harness.DequeuePending();

        // Deliver the branch read while Size ↓ is active: branch re-sorts to Size ↓ (b.txt, a.txt)
        branchRead();
        var branchResort = await harness.DequeuePendingAsync();
        branchResort();

        // Branch is now in Size ↓ while root is still in Name ↑
        harness.EntryNames(pane).Should().Equal("Docs", "b.txt", "a.txt", "big.bin", "small.bin");

        // Press Ctrl+N to return to Name ↑ while root sort is still pending
        await harness.Session.ExecuteAsync(SortByName);
        staleRootSort();
        harness.Drain();

        pane.Sort.Should().Be(new PaneSort(PaneSortColumn.Name, SortDirection.Ascending));
        harness.EntryNames(pane).Should().Equal("Docs", "a.txt", "b.txt", "big.bin", "small.bin");
    }

    [Fact]
    public void Sort_LargeListingSupportsCancellableToken()
    {
        var entries = Enumerable.Range(0, 2_048)
            .Select(i => FileEntry($"file-{2_048 - i:D4}.bin", 2_048 - i, BaseTime.AddSeconds(i)))
            .ToArray();
        var listing = new DirectoryListing([.. entries]);
        var sort = new PaneSort(PaneSortColumn.Size, SortDirection.Ascending);

        using var liveCts = new CancellationTokenSource();
        var sorted = DirectoryEntrySorter.Sort(listing, sort, liveCts.Token);
        sorted.Entries[0].SizeBytes.Should().Be(1);
        sorted.Entries[^1].SizeBytes.Should().Be(2_048);

        using var cancelledCts = new CancellationTokenSource();
        cancelledCts.Cancel();
        var sortAct = () => DirectoryEntrySorter.Sort(listing, sort, cancelledCts.Token);
        sortAct.Should().ThrowExactly<OperationCanceledException>()
            .Which.CancellationToken.Should().Be(cancelledCts.Token);

        // Directly exercise CancellableComparer and InvalidOperationException unwrapping inside Array.Sort
        var arrayCopy = entries.ToArray();
        var arrayAct = () => DirectoryEntrySorter.SortArray(
            arrayCopy,
            DirectoryEntryComparer.For(sort),
            cancelledCts.Token);
        arrayAct.Should().ThrowExactly<OperationCanceledException>()
            .Which.CancellationToken.Should().Be(cancelledCts.Token);
    }

    [Fact]
    public async Task Sort_DuringExpandedFolderRenameKeepsSelectionOnChildFile()
    {
        var docsPath = Path.Combine(Builder.RootPath, "Docs");
        var workPath = Path.Combine(Builder.RootPath, "Work");
        var data = new Builder()
            .WithRootListing(
                DirEntry("Docs", BaseTime),
                FileEntry("root.bin", 5_000, BaseTime))
            .WithListing(docsPath,
                FileEntry("a.txt", 10, BaseTime));
        using var harness = await PrepareAsync(data);
        var pane = harness.Session.Left;

        // Expand Docs in Left pane and select Docs\a.txt
        await harness.ExecuteAndDrainAsync(Expand);
        await harness.Session.ExecuteAsync(Down);
        pane.SelectedEntry!.Value.FullPath.Should().Be(Path.Combine(docsPath, "a.txt"));

        // Another pane renames Docs -> Work: path rewrite runs immediately, parent refresh is still pending
        data.Listings[Builder.RootPath] = new DirectoryListing([
            DirEntry("Work", BaseTime),
            FileEntry("root.bin", 5_000, BaseTime)
        ]);
        data.Listings[workPath] = data.Listings[docsPath];
        var refreshTask = harness.Session.RefreshAfterOperationAsync(new OperationRefreshPlan(
            [Builder.RootPath],
            RenamedPath: new PathRename(docsPath, workPath)));
        await refreshTask;
        var pendingRefreshes = harness.DequeueAllPending();

        // Apply Size ↓ sort in Left pane between path rewrite and parent listing refresh
        await harness.ExecuteAndDrainAsync(SortBySize);
        pane.SelectedEntry!.Value.FullPath.Should().Be(Path.Combine(workPath, "a.txt"));

        // Complete the delayed parent refreshes and verify selection stayed on Work\a.txt
        foreach (var action in pendingRefreshes)
            action();
        await harness.DrainUntilAsync(() =>
            pane.EntryAt(0).Entry.Name == "root.bin" &&
            pane.EntryAt(1).Entry.Name == "Work");

        pane.SelectedEntry!.Value.FullPath.Should().Be(Path.Combine(workPath, "a.txt"));
        harness.EntryNames(pane).Should().Equal("root.bin", "Work", "a.txt");
    }

    private static DirectoryEntry DirEntry(string name, DateTimeOffset createdUtc) =>
        new(name, IsDirectory: true, CreatedUtc: createdUtc, SizeBytes: null);

    private static DirectoryEntry FileEntry(string name, long sizeBytes, DateTimeOffset createdUtc) =>
        new(name, IsDirectory: false, CreatedUtc: createdUtc, SizeBytes: sizeBytes);

    private static async Task<Harness> PrepareAsync(Builder data)
    {
        var harness = new Harness(data);
        harness.Session.Resize(data.ViewportRows);
        await harness.Session.StartAsync(harness.Post, harness.OnChanged);
        harness.Drain();
        return harness;
    }

    private sealed class Harness : IDisposable
    {
        private readonly Queue<Action> _posted = new();
        private readonly Lock _sync = new();
        private TaskCompletionSource? _postedWaiter;

        public Harness(Builder data)
        {
            Session = new NavigationSession(data.Root, (path, _) =>
            {
                ReadCalls++;
                return data.Listings[path];
            });
        }

        public NavigationSession Session { get; }
        public int ReadCalls { get; private set; }
        public int Redraws { get; private set; }

        public void Post(Action action)
        {
            TaskCompletionSource? waiter;
            lock (_sync)
            {
                _posted.Enqueue(action);
                waiter = _postedWaiter;
                _postedWaiter = null;
            }

            waiter?.TrySetResult();
        }

        public void OnChanged() => Redraws++;

        public Action DequeuePending()
        {
            lock (_sync)
                return _posted.Dequeue();
        }

        public async Task<Action> DequeuePendingAsync()
        {
            while (true)
            {
                Task waitTask;
                lock (_sync)
                {
                    if (_posted.Count > 0)
                        return _posted.Dequeue();

                    _postedWaiter ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
                    waitTask = _postedWaiter.Task;
                }

                await waitTask.WaitAsync(TimeSpan.FromSeconds(5));
            }
        }

        public Action[] DequeueAllPending()
        {
            lock (_sync)
            {
                var items = _posted.ToArray();
                _posted.Clear();
                return items;
            }
        }

        public void Drain()
        {
            while (true)
            {
                Action action;
                lock (_sync)
                {
                    if (_posted.Count == 0)
                        return;
                    action = _posted.Dequeue();
                }

                action();
            }
        }

        public async Task DrainUntilAsync(Func<bool> condition)
        {
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline)
            {
                Drain();
                if (condition())
                    return;
                await Task.Delay(5);
            }

            Drain();
            condition().Should().BeTrue();
        }

        public async Task ExecuteAndDrainAsync(NavigationCommand command)
        {
            await Session.ExecuteAsync(command);
            Drain();
        }

        public async Task MoveToNameAsync(string name)
        {
            var pane = Session.Active;
            await Session.ExecuteAsync(Home);
            if (pane.HasParent)
                await Session.ExecuteAsync(Down);
            var target = Enumerable.Range(0, pane.EntryCount).First(i => pane.EntryAt(i).Entry.Name == name);
            for (var i = 0; i < target; i++)
                await Session.ExecuteAsync(Down);
        }

        public async Task MoveToFullPathAsync(string fullPath)
        {
            var pane = Session.Active;
            await Session.ExecuteAsync(Home);
            if (pane.HasParent)
                await Session.ExecuteAsync(Down);
            var target = Enumerable.Range(0, pane.EntryCount).First(i => pane.EntryAt(i).FullPath == fullPath);
            for (var i = 0; i < target; i++)
                await Session.ExecuteAsync(Down);
        }

        public string[] EntryNames(DirectoryPane pane) =>
            Enumerable.Range(0, pane.EntryCount).Select(i => pane.EntryAt(i).Entry.Name).ToArray();

        public void Dispose() => Session.Dispose();
    }

    [Fact]
    public async Task CollapseAll_WithMixedFilesAndFoldersSortedByDateOrSize_SelectsExactRootFolderAndIgnoresStaleSort()
    {
        var data = new Builder()
            .WithRootListing(
                DirEntry("alpha", BaseTime.AddDays(1)),
                FileEntry("big.bin", 500, BaseTime.AddDays(3)),
                DirEntry("beta", BaseTime.AddDays(2)),
                FileEntry("small.bin", 10, BaseTime))
            .WithListing(Path.Combine(Builder.RootPath, "alpha"), FileEntry("a.txt", 5, BaseTime))
            .WithListing(Path.Combine(Builder.RootPath, "beta"), DirEntry("nested", BaseTime))
            .WithListing(Path.Combine(Builder.RootPath, "beta", "nested"), FileEntry("deep.txt", 1, BaseTime));
        using var harness = await PrepareAsync(data);
        var pane = harness.Session.Left;

        // Sort by Date descending -> big.bin, beta, alpha, small.bin (folders mixed with files)
        await harness.ExecuteAndDrainAsync(SortByDate);
        harness.EntryNames(pane).Should().Equal("big.bin", "beta", "alpha", "small.bin");

        await harness.MoveToNameAsync("alpha");
        await harness.ExecuteAndDrainAsync(Expand);
        await harness.MoveToNameAsync("beta");
        await harness.ExecuteAndDrainAsync(Expand);
        await harness.MoveToNameAsync("nested");
        await harness.ExecuteAndDrainAsync(Expand);
        await harness.MoveToNameAsync("deep.txt");

        // Trigger a background sort to Size ↓ without draining, then CollapseAll immediately
        await harness.Session.ExecuteAsync(SortBySize);
        await harness.Session.ExecuteAsync(CollapseAll);
        await harness.DrainUntilAsync(() => harness.EntryNames(pane).SequenceEqual(["big.bin", "small.bin", "alpha", "beta"]));

        // No expanded branches should be resurrected by the stale sort, and final sort is Size ↓
        pane.Sort.Should().Be(new PaneSort(PaneSortColumn.Size, SortDirection.Descending));
        pane.EntryCount.Should().Be(4);
        Enumerable.Range(0, pane.EntryCount).Select(pane.EntryAt).Should().OnlyContain(e => !e.IsExpanded && e.Depth == 0);
        harness.EntryNames(pane).Should().Equal("big.bin", "small.bin", "alpha", "beta");
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("beta");
        harness.ReadCalls.Should().Be(4); // root + alpha + beta + nested
    }

    private sealed class Builder
    {
        public const string RootPath = @"D:\Root";

        public string Root { get; private set; } = RootPath;
        public Dictionary<string, DirectoryListing> Listings { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int ViewportRows { get; private set; } = 20;
        public string[] ExpectedNames { get; private set; } = [];

        public Builder WithRootPath(string path)
        {
            Root = path;
            return this;
        }

        public Builder WithRootListing(params DirectoryEntry[] entries)
        {
            Listings[Root] = new DirectoryListing([.. entries]);
            return this;
        }

        public Builder WithListing(string path, params DirectoryEntry[] entries)
        {
            Listings[path] = new DirectoryListing([.. entries]);
            return this;
        }

        public Builder WithReadError(string path, DirectoryReadError error)
        {
            Listings[path] = DirectoryListing.Failure(error);
            return this;
        }

        public Builder WithViewport(int rows)
        {
            ViewportRows = rows;
            return this;
        }

        public Builder WithExpectedNames(params string[] names)
        {
            ExpectedNames = names;
            return this;
        }
    }
}
