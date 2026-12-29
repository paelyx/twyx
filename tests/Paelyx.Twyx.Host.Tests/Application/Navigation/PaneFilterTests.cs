using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Navigation.Refresh;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Application.Paths;
using Paelyx.Twyx.Host.Tests.Infrastructure;
using Paelyx.Twyx.Terminal;
using Paelyx.Twyx.Terminal.Input;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Xunit;
using static Paelyx.Twyx.Application.Navigation.NavigationCommand;

namespace Paelyx.Twyx.Host.Tests.Application.Navigation;

public sealed class PaneFilterTests
{
    private const string RootPath = @"C:\Work";

    [Fact]
    public async Task AcceptanceScenario_FiltersExpandedBranchesPreservesOriginAndOpensMatchingFolder()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [RootPath] = new([
                new("archive", true),
                new("docs", true),
                new("src", true),
                new("tests", true),
                new("Report.md", false)
            ]),
            [Path.Combine(RootPath, "archive")] = new([new("Report.old", false)]),
            [Path.Combine(RootPath, "docs")] = new([new("readme.md", false)]),
            [Path.Combine(RootPath, "src")] = new([new("MyReport.cs", false), new("Report.cs", false)]),
            [Path.Combine(RootPath, "tests")] = new([new("Report.cs", false)])
        };

        var readCalls = 0;
        var probeCalls = 0;
        var posted = new Queue<Action>();
        using var session = new NavigationSession(
            RootPath,
            (path, _) =>
            {
                readCalls++;
                return fs[path];
            },
            probe: (path, _) =>
            {
                probeCalls++;
                return new PathProbeResult(PathTarget.Directory, path);
            });
        session.Resize(4); // 1 [..]/filter row + 3 entries so src\MyReport.cs scrolls Top > 0

        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        var pane = session.Left;

        // Expand archive and collapse it again (must stay excluded!)
        await session.ExecuteAsync(Expand);
        Drain(posted);
        await session.ExecuteAsync(Collapse);

        // Expand src and tests
        await MoveToPathAsync(session, Path.Combine(RootPath, "src"));
        await session.ExecuteAsync(Expand);
        Drain(posted);
        await MoveToPathAsync(session, Path.Combine(RootPath, "tests"));
        await session.ExecuteAsync(Expand);
        Drain(posted);

        // Position cursor on src\MyReport.cs and remember Top
        await MoveToPathAsync(session, Path.Combine(RootPath, "src", "MyReport.cs"));
        var savedTop = pane.Top;
        savedTop.Should().BePositive();
        pane.SelectedEntry!.Value.FullPath.Should().Be(Path.Combine(RootPath, "src", "MyReport.cs"));

        readCalls = 0;
        probeCalls = 0;

        // Type "rep" character by character
        session.AppendFilterText("r").Should().BeTrue();
        session.AppendFilterText("e").Should().BeTrue();
        session.AppendFilterText("p").Should().BeTrue();

        pane.IsFilterActive.Should().BeTrue();
        pane.FilterQuery.Should().Be("rep");
        pane.FilterMatchCount.Should().Be(3);
        pane.HasParent.Should().BeFalse();
        pane.IsParentSelected.Should().BeFalse();

        // Rows: src (context), src/Report.cs, tests (context), tests/Report.cs, Report.md
        var rows = Enumerable.Range(0, pane.EntryCount)
            .Select(i => (pane.EntryAt(i).FullPath, Eligible: pane.IsEntryEligible(i), Context: pane.IsContextEntry(i)))
            .ToArray();
        rows.Should().Equal(
            (Path.Combine(RootPath, "src"), false, true),
            (Path.Combine(RootPath, "src", "Report.cs"), true, false),
            (Path.Combine(RootPath, "tests"), false, true),
            (Path.Combine(RootPath, "tests", "Report.cs"), true, false),
            (Path.Combine(RootPath, "Report.md"), true, false));

        // Cursor starts on first eligible match (src/Report.cs), move down to second Report.cs (tests/Report.cs)
        pane.SelectedEntry!.Value.FullPath.Should().Be(Path.Combine(RootPath, "src", "Report.cs"));
        await session.ExecuteAsync(Down);
        pane.SelectedEntry!.Value.FullPath.Should().Be(Path.Combine(RootPath, "tests", "Report.cs"));

        // Verify copy preview targets second Report.cs when no marks exist
        var (singlePlan, batchPlan) = FileOperationWorkflow.PlanTransfer(session, FileOperationKind.Copy);
        batchPlan.Should().BeNull();
        singlePlan.Should().NotBeNull();
        singlePlan!.SourcePath.Should().Be(Path.Combine(RootPath, "tests", "Report.cs"));

        // Clear filter: returns to src/MyReport.cs with exact previous Top
        session.ClearFilter().Should().BeTrue();
        pane.IsFilterActive.Should().BeFalse();
        pane.SelectedEntry!.Value.FullPath.Should().Be(Path.Combine(RootPath, "src", "MyReport.cs"));
        pane.Top.Should().Be(savedTop);

        // Zero I/O during filtering, movement, and clearing
        readCalls.Should().Be(0);
        probeCalls.Should().Be(0);

        // Separately type directory prefix and open it with Enter (clears filter on success)
        session.AppendFilterText("doc").Should().BeTrue();
        pane.FilterMatchCount.Should().Be(1);
        pane.SelectedEntry!.Value.FullPath.Should().Be(Path.Combine(RootPath, "docs"));
        await session.ExecuteAsync(Open);
        Drain(posted);

        pane.Path.Should().Be(Path.Combine(RootPath, "docs"));
        pane.IsFilterActive.Should().BeFalse();
        pane.FilterQuery.Should().BeEmpty();
        readCalls.Should().Be(1);
    }

    [Fact]
    public async Task Filter_SharedMultiLevelAncestorsAndMatchingParentHideNonMatchingChildren()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [RootPath] = new([new("reports", true), new("root", true)]),
            [Path.Combine(RootPath, "reports")] = new([new("notes.txt", false), new("sub", true)]),
            [Path.Combine(RootPath, "reports", "sub")] = new([new("report-final.txt", false), new("other.txt", false)]),
            [Path.Combine(RootPath, "root")] = new([new("a", true)]),
            [Path.Combine(RootPath, "root", "a")] = new([new("rep1.txt", false), new("rep2.txt", false), new("b", true)]),
            [Path.Combine(RootPath, "root", "a", "b")] = new([new("rep3.txt", false)])
        };
        var posted = new Queue<Action>();
        using var session = new NavigationSession(RootPath, (path, _) => fs[path]);
        session.Resize(20);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        foreach (var path in new[]
        {
            Path.Combine(RootPath, "reports"),
            Path.Combine(RootPath, "reports", "sub"),
            Path.Combine(RootPath, "root"),
            Path.Combine(RootPath, "root", "a"),
            Path.Combine(RootPath, "root", "a", "b")
        })
        {
            await MoveToPathAsync(session, path);
            await session.ExecuteAsync(Expand);
            Drain(posted);
        }

        session.AppendFilterText("rep");
        var pane = session.Left;
        pane.FilterMatchCount.Should().Be(5);

        var rows = Enumerable.Range(0, pane.EntryCount)
            .Select(i => (pane.EntryAt(i).Entry.Name, pane.EntryAt(i).Depth, Eligible: pane.IsEntryEligible(i)))
            .ToArray();
        rows.Should().Equal(
            ("reports", 0, true),          // matching parent stays eligible
            ("sub", 1, false),             // intermediate context ancestor
            ("report-final.txt", 2, true), // matching grandchild (no duplicate reports!)
            ("root", 0, false),            // shared ancestor emitted once
            ("a", 1, false),               // shared ancestor emitted once
            ("b", 2, false),               // folder b sorts before files rep1.txt/rep2.txt
            ("rep3.txt", 3, true),
            ("rep1.txt", 2, true),
            ("rep2.txt", 2, true));
    }

    [Fact]
    public async Task Filter_MatchesLiteralPrefixWithSpacesPunctuationAndExtensionOnly()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [RootPath] = new([
                new("my file.txt", false),
                new("my_file.txt", false),
                new("a*.txt", false),
                new("ab.txt", false),
                new("Report.md", false),
                new("MyReport.md", false),
                new("src", true)
            ]),
            [Path.Combine(RootPath, "src")] = new([new("item.cs", false)])
        };
        var posted = new Queue<Action>();
        using var session = new NavigationSession(RootPath, (path, _) => fs[path]);
        session.Resize(20);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);
        await MoveToPathAsync(session, Path.Combine(RootPath, "src"));
        await session.ExecuteAsync(Expand);
        Drain(posted);

        var pane = session.Left;

        // Literal space
        session.AppendFilterText("my ");
        Names(pane).Should().Equal("my file.txt");

        // Literal wildcard asterisk
        session.ClearFilter();
        session.AppendFilterText("a*");
        Names(pane).Should().Equal("a*.txt");

        // Prefix including extension, case-insensitive
        session.ClearFilter();
        session.AppendFilterText("REPORT.M");
        Names(pane).Should().Equal("Report.md");

        // Path query does NOT match child name
        session.ClearFilter();
        session.AppendFilterText(@"src\");
        pane.FilterMatchCount.Should().Be(0);
    }

    [Fact]
    public async Task Filter_IsIndependentPerPaneAcrossTabAndHandlesNavigationAndResize()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [RootPath] = new([
                new("alpha-1.txt", false),
                new("alpha-2.txt", false),
                new("beta-1.txt", false),
                new("beta-2.txt", false),
                new("beta-3.txt", false),
                new("beta-4.txt", false),
                new("gamma.txt", false)
            ])
        };
        var posted = new Queue<Action>();
        using var session = new NavigationSession(RootPath, (path, _) => fs[path]);
        session.Resize(3); // 1 filter row + 2 visible entries
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        session.AppendFilterText("alpha");
        await session.ExecuteAsync(Down);
        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be("alpha-2.txt");

        await session.ExecuteAsync(SwitchPane);
        session.Right.IsFilterActive.Should().BeFalse();
        session.AppendFilterText("beta");
        await session.ExecuteAsync(End);
        session.Right.SelectedEntry!.Value.Entry.Name.Should().Be("beta-4.txt");

        await session.ExecuteAsync(Home);
        session.Right.SelectedEntry!.Value.Entry.Name.Should().Be("beta-1.txt");

        await session.ExecuteAsync(PageDown);
        session.Right.SelectedEntry!.Value.Entry.Name.Should().Be("beta-3.txt");

        await session.ExecuteAsync(PageUp);
        session.Right.SelectedEntry!.Value.Entry.Name.Should().Be("beta-1.txt");

        session.Resize(2); // 1 filter row + 1 visible entry
        session.Right.Cursor.Should().Be(0);

        // Switching back preserves left pane's independent filter and selection
        await session.ExecuteAsync(SwitchPane);
        session.Left.FilterQuery.Should().Be("alpha");
        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be("alpha-2.txt");
        session.Right.FilterQuery.Should().Be("beta");
    }

    [Fact]
    public async Task Filter_ZeroMatchesDisablesCursorAndSingleOperationsAndBackspaceDeletesGraphemes()
    {
        var posted = new Queue<Action>();
        using var session = new NavigationSession(
            RootPath,
            (_, _) => new DirectoryListing([new("notes.txt", false), new("todo.txt", false)]));
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        var pane = session.Left;
        await session.ExecuteAsync(Down); // todo.txt
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("todo.txt");

        // Append grapheme cluster (e + combining acute) and emoji surrogate pair
        session.AppendFilterText("e\u0301");
        session.AppendFilterText("😀");
        pane.FilterQuery.Should().Be("e\u0301😀");
        pane.FilterMatchCount.Should().Be(0);
        pane.Cursor.Should().BeNull();
        pane.SelectedEntry.Should().BeNull();
        pane.IsParentSelected.Should().BeFalse();
        pane.IsReadyForEntryOperation.Should().BeFalse();
        FileOperationWorkflow.PlanTransfer(session, FileOperationKind.Copy).Single.Should().BeNull();
        FileOperationWorkflow.PlanDeletion(session, FileOperationKind.DeletePermanently, recycleAvailable: true).Single.Should().BeNull();

        // First Backspace removes entire emoji surrogate pair
        session.DeleteFilterGrapheme().Should().BeTrue();
        pane.FilterQuery.Should().Be("e\u0301");

        // Second Backspace removes entire combining grapheme cluster and restores todo.txt without navigating up
        session.DeleteFilterGrapheme().Should().BeTrue();
        pane.IsFilterActive.Should().BeFalse();
        pane.Path.Should().Be(RootPath);
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("todo.txt");
    }

    [Fact]
    public async Task Filter_KeepsTreeExpansionUnchangedAndJumpsOnlyToDirectMatchBranches()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [RootPath] = new([new("alpha", true), new("ctx", true), new("repDir", true)]),
            [Path.Combine(RootPath, "alpha")] = new([new("rep-a.txt", false)]),
            [Path.Combine(RootPath, "ctx")] = new([new("rep-c.txt", false)]),
            [Path.Combine(RootPath, "repDir")] = new([new("rep-d.txt", false)])
        };
        var posted = new Queue<Action>();
        using var session = new NavigationSession(RootPath, (path, _) => fs[path]);
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        foreach (var name in new[] { "alpha", "ctx", "repDir" })
        {
            await MoveToPathAsync(session, Path.Combine(RootPath, name));
            await session.ExecuteAsync(Expand);
            Drain(posted);
        }

        await MoveToPathAsync(session, Path.Combine(RootPath, "alpha", "rep-a.txt"));
        session.AppendFilterText("rep");
        var pane = session.Left;
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("rep-a.txt");

        // Collapse is a no-op while filtering; Expand on a file keeps the filter active without reading disk
        var contentVersionBefore = pane.ContentVersion;
        var viewVersionBefore = pane.ViewVersion;
        await session.ExecuteAsync(Collapse);
        await session.ExecuteAsync(Expand);
        pane.ContentVersion.Should().Be(contentVersionBefore);
        pane.ViewVersion.Should().Be(viewVersionBefore);
        pane.IsFilterActive.Should().BeTrue();
        pane.FilterQuery.Should().Be("rep");
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("rep-a.txt");
        pane.FilterMatchCount.Should().Be(4);

        // BranchDown skips non-matching context branch "ctx" and jumps straight to direct-match expanded branch "repDir"
        await session.ExecuteAsync(BranchDown);
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("repDir");
    }

    [Fact]
    public async Task Filter_MarksExcludeContextAncestorsCountHiddenMarksAndDoNotMutateBatchSnapshot()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [RootPath] = new([new("src", true), new("Report.md", false), new("other.txt", false)]),
            [Path.Combine(RootPath, "src")] = new([new("Report.cs", false), new("hidden.cs", false)])
        };
        var posted = new Queue<Action>();
        using var session = new NavigationSession(RootPath, (path, _) => fs[path]);
        session.Resize(2); // small viewport to prove off-screen matches are marked by Ctrl+A
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        var pane = session.Left;
        await session.ExecuteAsync(Expand); // expand src
        Drain(posted);

        // Mark context ancestor "src" BEFORE filtering
        await session.ExecuteAsync(ToggleMark);
        pane.MarkCount.Should().Be(1);
        pane.HiddenMarkCount.Should().Be(0);

        // Filter to "rep": "src" becomes a context ancestor, so its mark is now hidden!
        session.AppendFilterText("rep");
        pane.FilterMatchCount.Should().Be(2); // src/Report.cs and Report.md
        pane.HiddenMarkCount.Should().Be(1);

        var snapshotBefore = pane.CaptureHiddenMarkIds()!;
        snapshotBefore.Should().ContainSingle();

        // Ctrl+A marks ALL direct matches (including off-screen Report.md) while keeping hidden mark on src
        await session.ExecuteAsync(MarkAll);
        pane.MarkCount.Should().Be(3); // src + src/Report.cs + Report.md
        pane.HiddenMarkCount.Should().Be(1);

        // Shift+Down toggles current match and advances to next direct match; stays on edge
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("Report.cs");
        await session.ExecuteAsync(ToggleMarkAndAdvance);
        pane.IsMarked(pane.EntryAt(1)).Should().BeFalse(); // src/Report.cs unmarked
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("Report.md");
        await session.ExecuteAsync(ToggleMarkAndRetreat);
        pane.IsMarked(pane.EntryAt(2)).Should().BeFalse(); // Report.md unmarked
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("Report.cs");

        // Verify previously captured set instance was NOT mutated when marks changed
        snapshotBefore.Should().ContainSingle();

        // At zero matches with marks remaining, batch planning still succeeds with hidden mark count
        session.AppendFilterText("zzzz");
        pane.FilterMatchCount.Should().Be(0);
        pane.HiddenMarkCount.Should().Be(1);
        var (single, batch) = FileOperationWorkflow.PlanTransfer(session, FileOperationKind.Copy);
        single.Should().BeNull();
        batch.Should().NotBeNull();

        // Clear filter restores visibility of the previously marked "src" directory
        session.ClearFilter();
        pane.HiddenMarkCount.Should().Be(0);
        pane.MarkCount.Should().Be(1);

        // Ctrl+Shift+A clears all marks including hidden ones
        session.AppendFilterText("zzz");
        pane.HiddenMarkCount.Should().Be(1);
        await session.ExecuteAsync(ClearMarks);
        pane.MarkCount.Should().Be(0);
        pane.HiddenMarkCount.Should().Be(0);
    }

    [Fact]
    public async Task Filter_DoesNotInvalidateBackgroundSortAndTracksRenamesRefreshesAndFailedOpen()
    {
        var listing = new DirectoryListing([
            new("folder", true),
            new("alpha.txt", false, SizeBytes: 100),
            new("beta.txt", false, SizeBytes: 500),
            new("gamma.txt", false, SizeBytes: 200)
        ]);
        var failOpen = true;
        var posted = new Queue<Action>();
        using var session = new NavigationSession(
            RootPath,
            (path, _) => path == Path.Combine(RootPath, "folder")
                ? failOpen
                    ? DirectoryListing.Failure(DirectoryReadError.AccessDenied)
                    : new DirectoryListing([new("inside.txt", false)])
                : listing);
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        var pane = session.Left;

        // Start a background sort, then type into filter before sort applies!
        var contentVersionBeforeFilter = pane.ContentVersion;
        var sortTask = session.ExecuteAsync(SortBySize);
        session.AppendFilterText("a"); // should bump ViewVersion & UserNavigationVersion, NOT ContentVersion!
        pane.ContentVersion.Should().Be(contentVersionBeforeFilter);

        await sortTask;
        Drain(posted);
        pane.Sort.Should().Be(new PaneSort(PaneSortColumn.Size, SortDirection.Descending));
        pane.IsFilterActive.Should().BeTrue();
        pane.FilterQuery.Should().Be("a");

        // Failed Open keeps filter query and selected match intact
        session.ClearFilter();
        session.AppendFilterText("fol");
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("folder");
        await session.ExecuteAsync(Open);
        Drain(posted);
        pane.OpenError.Should().Be(DirectoryReadError.AccessDenied);
        pane.IsFilterActive.Should().BeTrue();
        pane.FilterQuery.Should().Be("fol");
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("folder");

        // Rewrite saved origin path during filtering and remove it to verify fallback on clear
        session.ClearFilter();
        await MoveToPathAsync(session, Path.Combine(RootPath, "alpha.txt"));
        session.AppendFilterText("gam");
        var rewrites = new PathRewriteIndex([new PathRename(Path.Combine(RootPath, "alpha.txt"), Path.Combine(RootPath, "alpha2.txt"))]);
        listing = new DirectoryListing([
            new("folder", true),
            new("alpha2.txt", false, SizeBytes: 100),
            new("beta.txt", false, SizeBytes: 500),
            new("gamma.txt", false, SizeBytes: 200)
        ]);
        await session.RefreshAfterOperationAsync(new OperationRefreshPlan([RootPath], RenamedPath: rewrites.Renames[0]));
        Drain(posted);
        session.ClearFilter();
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("alpha2.txt");

        // Deleting saved origin while filtered falls back to nearest surviving entry
        await MoveToPathAsync(session, Path.Combine(RootPath, "beta.txt"));
        session.AppendFilterText("gam");
        listing = new DirectoryListing([
            new("folder", true),
            new("gamma.txt", false, SizeBytes: 200)
        ]);
        await session.RefreshAfterOperationAsync(new OperationRefreshPlan([RootPath]));
        Drain(posted);
        pane.IsFilterActive.Should().BeTrue();
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("gamma.txt");
        session.ClearFilter();
        pane.SelectedEntry.Should().NotBeNull();
    }

    [Fact]
    public async Task Filter_EscDuringPendingOpenClearsFilterFirstThenCancelsOperationForBothOutcomes()
    {
        foreach (var failOpen in new[] { true, false })
        {
            var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
            {
                [RootPath] = new([new("alpha.txt", false), new("folder", true)]),
                [Path.Combine(RootPath, "folder")] = failOpen
                    ? DirectoryListing.Failure(DirectoryReadError.AccessDenied)
                    : new DirectoryListing([new("inside.txt", false)])
            };
            var posted = new Queue<Action>();
            using var session = new NavigationSession(RootPath, (path, _) => fs[path]);
            session.Resize(10);
            await session.StartAsync(posted.Enqueue, () => { });
            Drain(posted);

            var pane = session.Left;
            pane.SelectedEntry!.Value.Entry.Name.Should().Be("folder");

            // Start filtering from alpha.txt, then match folder and start opening it
            await session.ExecuteAsync(Down);
            pane.SelectedEntry!.Value.Entry.Name.Should().Be("alpha.txt");
            session.AppendFilterText("f");
            pane.SelectedEntry!.Value.Entry.Name.Should().Be("folder");

            var openTask = session.ExecuteAsync(Open);
            pane.LoadingPath.Should().Be(Path.Combine(RootPath, "folder"));
            pane.IsFilterActive.Should().BeTrue();

            var bindings = TestSettings.DefaultBindings;
            var commands = new HashSet<FileCommand>
            {
                FileCommand.CancelOperation
            };
            var dispatched = new List<FileCommand>();

            void PressEsc() => TerminalApp.HandleMainWindowKeyDown(
                new Key(KeyCode.Esc),
                bindings,
                commands,
                hasCoordinator: true,
                onQuit: () => throw new InvalidOperationException(),
                onNavigation: _ => throw new InvalidOperationException(),
                onFileCommand: dispatched.Add,
                isFilterActive: pane.IsFilterActive,
                typeToFilter: true,
                onFilterClear: () => session.ClearFilter());

            // 1st Esc clears filter immediately without cancelling open or operation
            PressEsc();
            pane.IsFilterActive.Should().BeFalse();
            pane.LoadingPath.Should().Be(Path.Combine(RootPath, "folder"));
            dispatched.Should().BeEmpty();

            // 2nd Esc cancels the background operation
            PressEsc();
            dispatched.Should().Equal(FileCommand.CancelOperation);

            // Finish pending open
            await openTask;
            Drain(posted);
            if (failOpen)
            {
                pane.Path.Should().Be(RootPath);
                pane.OpenError.Should().Be(DirectoryReadError.AccessDenied);
                pane.IsFilterActive.Should().BeFalse();
                pane.SelectedEntry!.Value.Entry.Name.Should().Be("alpha.txt");
            }
            else
            {
                pane.Path.Should().Be(Path.Combine(RootPath, "folder"));
                pane.IsFilterActive.Should().BeFalse();
                pane.SelectedEntry!.Value.Entry.Name.Should().Be("inside.txt");
            }
        }
    }

    [Fact]
    public async Task Filter_PageUpAndPageDownRespectContextAncestorsAndBranchJumpsStayOnDirectMatchBranches()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [RootPath] = new([new("outer", true)]),
            [Path.Combine(RootPath, "outer")] = new([new("folder", true)]),
            [Path.Combine(RootPath, "outer", "folder")] = new(
                [.. Enumerable.Range(1, 9).Select(i => new DirectoryEntry($"rep{i}.txt", false))])
        };
        var posted = new Queue<Action>();
        using var session = new NavigationSession(RootPath, (path, _) => fs[path]);
        session.Resize(8); // 1 filter row + 7 visible rows
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        await session.ExecuteAsync(Expand); // outer
        Drain(posted);
        await MoveToPathAsync(session, Path.Combine(RootPath, "outer", "folder"));
        await session.ExecuteAsync(Expand); // folder
        Drain(posted);

        session.AppendFilterText("rep");
        var pane = session.Left;
        pane.FilterMatchCount.Should().Be(9);
        // Rows: 0=outer (ctx), 1=folder (ctx), 2=rep1 .. 10=rep9
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("rep1.txt");

        // Move to rep5 (row 6)
        for (var i = 0; i < 4; i++)
            await session.ExecuteAsync(Down);
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("rep5.txt");

        // BranchDown/BranchUp with only context branches must NOT step onto ordinary files
        await session.ExecuteAsync(BranchDown);
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("rep5.txt");
        await session.ExecuteAsync(BranchUp);
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("rep5.txt");

        // PageUp from rep5 hits context rows at top -> jumps straight to first direct match rep1.txt and pulls context into view
        await session.ExecuteAsync(PageUp);
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("rep1.txt");
        pane.Top.Should().Be(0);

        // PageDown advances to rep8.txt, next PageDown reaches rep9.txt
        await session.ExecuteAsync(PageDown);
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("rep8.txt");
        await session.ExecuteAsync(PageDown);
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("rep9.txt");
    }

    [Fact]
    public async Task Filter_HiddenMarkCountAvoidsPerMatchPathAllocationsOnLargeDirectory()
    {
        var entries = new DirectoryEntry[10_000];
        for (var i = 0; i < entries.Length - 1; i++)
            entries[i] = new($"report-{i:D6}.txt", false);
        entries[^1] = new("z.txt", false);

        var posted = new Queue<Action>();
        using var session = new NavigationSession(RootPath, (_, _) => new DirectoryListing([.. entries]));
        session.Resize(20);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        var pane = session.Left;
        await session.ExecuteAsync(End);
        await session.ExecuteAsync(ToggleMark); // mark z.txt
        pane.MarkCount.Should().Be(1);

        // Warm up once before measuring per-thread allocation
        session.AppendFilterText("r");
        pane.HiddenMarkCount.Should().Be(1);

        var before = GC.GetAllocatedBytesForCurrentThread();
        session.AppendFilterText("e");
        var hidden = pane.HiddenMarkCount;
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        hidden.Should().Be(1);
        allocated.Should().BeLessThan(200_000);
    }

    [Fact]
    public async Task Filter_HiddenMarkCountAfterMarkAllReusesTreeVisibilityAndKeepsSnapshotsImmutable()
    {
        var entries = new DirectoryEntry[10_000];
        for (var i = 0; i < entries.Length - 1; i++)
            entries[i] = new($"report-{i:D6}.txt", false);
        entries[^1] = new("z.txt", false);

        var posted = new Queue<Action>();
        using var session = new NavigationSession(RootPath, (_, _) => new DirectoryListing([.. entries]));
        session.Resize(20);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        var pane = session.Left;
        await session.ExecuteAsync(MarkAll);
        pane.MarkCount.Should().Be(entries.Length);
        pane.HiddenMarkCount.Should().Be(0);

        // Warm up tree visibility cache and filter cache
        session.AppendFilterText("r");
        pane.HiddenMarkCount.Should().Be(1);
        var snapshotBefore = pane.CaptureHiddenMarkIds()!;
        snapshotBefore.Should().ContainSingle();

        // Typing another character must NOT rebuild tree mark dictionaries or allocate per mark
        var before = GC.GetAllocatedBytesForCurrentThread();
        session.AppendFilterText("e");
        var hidden = pane.HiddenMarkCount;
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        hidden.Should().Be(1);
        allocated.Should().BeLessThan(50_000);

        // Narrowing query hides all marks without mutating the previously captured BatchSelection set
        session.AppendFilterText("zzz");
        pane.HiddenMarkCount.Should().Be(entries.Length);
        snapshotBefore.Should().ContainSingle();
        pane.CaptureHiddenMarkIds()!.Should().HaveCount(entries.Length);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Filter_EscFromParentDuringPendingOpenRestoresParentOnFailure(bool failOpen)
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [RootPath] = new([new("folder", true), new("a.txt", false)]),
            [Path.Combine(RootPath, "folder")] = failOpen
                ? DirectoryListing.Failure(DirectoryReadError.AccessDenied)
                : new DirectoryListing([new("inside.txt", false)])
        };
        var posted = new Queue<Action>();
        using var session = new NavigationSession(RootPath, (path, _) => fs[path]);
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        var pane = session.Left;
        await session.ExecuteAsync(Home);
        pane.IsParentSelected.Should().BeTrue();
        pane.Cursor.Should().BeNull();

        session.AppendFilterText("f");
        pane.SelectedEntry!.Value.Entry.Name.Should().Be("folder");

        var openTask = session.ExecuteAsync(Open);
        pane.LoadingPath.Should().Be(Path.Combine(RootPath, "folder"));

        var bindings = TestSettings.DefaultBindings;
        var commands = new HashSet<FileCommand> { FileCommand.CancelOperation };
        var dispatched = new List<FileCommand>();

        void PressEsc() => TerminalApp.HandleMainWindowKeyDown(
            new Key(KeyCode.Esc),
            bindings,
            commands,
            hasCoordinator: true,
            onQuit: () => throw new InvalidOperationException(),
            onNavigation: _ => throw new InvalidOperationException(),
            onFileCommand: dispatched.Add,
            isFilterActive: pane.IsFilterActive,
            typeToFilter: true,
            onFilterClear: () => session.ClearFilter());

        // 1st Esc clears filter immediately; 2nd Esc cancels operation
        PressEsc();
        pane.IsFilterActive.Should().BeFalse();
        dispatched.Should().BeEmpty();
        PressEsc();
        dispatched.Should().Equal(FileCommand.CancelOperation);

        await openTask;
        Drain(posted);

        if (failOpen)
        {
            pane.Path.Should().Be(RootPath);
            pane.OpenError.Should().Be(DirectoryReadError.AccessDenied);
            pane.IsParentSelected.Should().BeTrue();
            pane.Cursor.Should().BeNull();
        }
        else
        {
            pane.Path.Should().Be(Path.Combine(RootPath, "folder"));
            pane.IsParentSelected.Should().BeFalse();
            pane.SelectedEntry!.Value.Entry.Name.Should().Be("inside.txt");
        }
    }

    [Fact]
    public async Task Filter_ExpandOnCollapsedFolderClearsFilterExpandsInFullTreeAndPreservesState()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [RootPath] = new([
                new("archive", true),
                new("docs", true),
                new("src", true),
                new("tests", true),
                new("Report.md", false)
            ]),
            [Path.Combine(RootPath, "archive")] = new([new("Report.old", false)]),
            [Path.Combine(RootPath, "docs")] = new([new("readme.md", false)]),
            [Path.Combine(RootPath, "src")] = new([new("MyReport.cs", false), new("Report.cs", false)]),
            [Path.Combine(RootPath, "tests")] = new([new("Report.cs", false)])
        };

        var readCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var posted = new Queue<Action>();
        using var session = new NavigationSession(
            RootPath,
            (path, _) =>
            {
                readCounts[path] = readCounts.GetValueOrDefault(path) + 1;
                return fs[path];
            });
        session.Resize(6);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        // Configure sibling pane state independently
        await session.ExecuteAsync(SwitchPane);
        session.AppendFilterText("doc");
        session.Right.FilterQuery.Should().Be("doc");
        await session.ExecuteAsync(SwitchPane);

        var pane = session.Left;

        // Apply non-default sort (Name descending), wait for completion, mark Report.md, expand src and tests
        await session.ExecuteAsync(SortByName);
        Drain(posted);
        var expectedSort = new PaneSort(PaneSortColumn.Name, SortDirection.Descending);
        pane.Sort.Should().Be(expectedSort);

        await MoveToPathAsync(session, Path.Combine(RootPath, "Report.md"));
        await session.ExecuteAsync(ToggleMark);
        await MoveToPathAsync(session, Path.Combine(RootPath, "src"));
        await session.ExecuteAsync(Expand);
        Drain(posted);
        await MoveToPathAsync(session, Path.Combine(RootPath, "tests"));
        await session.ExecuteAsync(Expand);
        Drain(posted);
        await MoveToPathAsync(session, Path.Combine(RootPath, "src", "MyReport.cs"));

        var viewBefore = pane.ViewVersion;
        var navBefore = pane.UserNavigationVersion;
        session.AppendFilterText("arc");
        pane.FilterMatchCount.Should().Be(1);
        pane.SelectedEntry!.Value.FullPath.Should().Be(Path.Combine(RootPath, "archive"));

        // Press Right (Expand) once: clears filter, keeps cursor on archive, expands archive in full tree
        await session.ExecuteAsync(Expand);
        Drain(posted);

        pane.IsFilterActive.Should().BeFalse();
        pane.FilterQuery.Should().BeEmpty();
        pane.HasParent.Should().BeTrue();
        pane.Path.Should().Be(RootPath);
        pane.SelectedEntry!.Value.FullPath.Should().Be(Path.Combine(RootPath, "archive"));
        pane.SelectedEntry!.Value.BranchState.Should().Be(BranchState.Expanded);
        pane.ViewVersion.Should().BeGreaterThan(viewBefore);
        pane.UserNavigationVersion.Should().BeGreaterThan(navBefore);
        pane.Sort.Should().Be(expectedSort);
        pane.MarkCount.Should().Be(1);
        pane.HiddenMarkCount.Should().Be(0);

        // archive/Report.old is visible even though it does not start with "arc"; src and tests stay expanded
        var allPaths = Enumerable.Range(0, pane.EntryCount).Select(i => pane.EntryAt(i).FullPath).ToArray();
        allPaths.Should().Contain(Path.Combine(RootPath, "archive", "Report.old"));
        allPaths.Should().Contain(Path.Combine(RootPath, "src", "MyReport.cs"));
        allPaths.Should().Contain(Path.Combine(RootPath, "tests", "Report.cs"));
        var topLevelDirs = Enumerable.Range(0, pane.EntryCount)
            .Select(pane.EntryAt)
            .Where(e => e.Depth == 0 && e.Entry.IsDirectory)
            .Select(e => e.Entry.Name)
            .ToArray();
        topLevelDirs.Should().Equal("tests", "src", "docs", "archive");
        readCounts[Path.Combine(RootPath, "archive")].Should().Be(1);

        // Sibling pane state is untouched
        session.Right.IsFilterActive.Should().BeTrue();
        session.Right.FilterQuery.Should().Be("doc");
    }

    [Fact]
    public async Task Filter_ExpandOnDuplicateNamedNestedFoldersExpandsOnlySelectedBranch()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [RootPath] = new([new("alpha", true), new("beta", true)]),
            [Path.Combine(RootPath, "alpha")] = new([new("sub", true)]),
            [Path.Combine(RootPath, "beta")] = new([new("sub", true)]),
            [Path.Combine(RootPath, "alpha", "sub")] = new([new("from-alpha.txt", false)]),
            [Path.Combine(RootPath, "beta", "sub")] = new([new("from-beta.txt", false)])
        };
        var readCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var posted = new Queue<Action>();
        using var session = new NavigationSession(
            RootPath,
            (path, _) =>
            {
                readCounts[path] = readCounts.GetValueOrDefault(path) + 1;
                return fs[path];
            });
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        await MoveToPathAsync(session, Path.Combine(RootPath, "alpha"));
        await session.ExecuteAsync(Expand);
        Drain(posted);
        await MoveToPathAsync(session, Path.Combine(RootPath, "beta"));
        await session.ExecuteAsync(Expand);
        Drain(posted);

        var pane = session.Left;
        session.AppendFilterText("sub");
        pane.FilterMatchCount.Should().Be(2);
        await session.ExecuteAsync(Down);
        pane.SelectedEntry!.Value.FullPath.Should().Be(Path.Combine(RootPath, "beta", "sub"));

        await session.ExecuteAsync(Expand);
        Drain(posted);

        pane.IsFilterActive.Should().BeFalse();
        pane.SelectedEntry!.Value.FullPath.Should().Be(Path.Combine(RootPath, "beta", "sub"));
        pane.SelectedEntry!.Value.BranchState.Should().Be(BranchState.Expanded);

        var allPaths = Enumerable.Range(0, pane.EntryCount).Select(i => pane.EntryAt(i).FullPath).ToArray();
        allPaths.Should().Contain(Path.Combine(RootPath, "beta", "sub", "from-beta.txt"));
        allPaths.Should().NotContain(Path.Combine(RootPath, "alpha", "sub", "from-alpha.txt"));
        readCounts.GetValueOrDefault(Path.Combine(RootPath, "alpha", "sub")).Should().Be(0);
        readCounts[Path.Combine(RootPath, "beta", "sub")].Should().Be(1);
    }

    [Fact]
    public async Task Filter_ExpandOnAlreadyExpandedFolderClearsFilterKeepsCursorAndSecondPressEntersFirstChild()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [RootPath] = new([
                new("archive", true),
                new("docs", true),
                new("notes.txt", false),
                new("zebra", true)
            ]),
            [Path.Combine(RootPath, "archive")] = new([new("Report.old", false)]),
            [Path.Combine(RootPath, "docs")] = new([new("readme.md", false)]),
            [Path.Combine(RootPath, "zebra")] = new([new("inner.txt", false)])
        };
        var readCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var posted = new Queue<Action>();
        using var session = new NavigationSession(
            RootPath,
            (path, _) =>
            {
                readCounts[path] = readCounts.GetValueOrDefault(path) + 1;
                return fs[path];
            });
        session.Resize(3); // 1 [..]/filter row + 2 entry rows
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        var pane = session.Left;

        // First test at tree row 0, Top 0: UserNavigationVersion must still bump when clearing filter
        await session.ExecuteAsync(Expand); // archive
        Drain(posted);
        readCounts[Path.Combine(RootPath, "archive")].Should().Be(1);

        session.AppendFilterText("arc");
        var navBefore = pane.UserNavigationVersion;
        await session.ExecuteAsync(Expand);
        Drain(posted);

        pane.IsFilterActive.Should().BeFalse();
        pane.SelectedEntry!.Value.FullPath.Should().Be(Path.Combine(RootPath, "archive"));
        pane.UserNavigationVersion.Should().BeGreaterThan(navBefore);
        readCounts[Path.Combine(RootPath, "archive")].Should().Be(1);
        Names(pane).Should().Contain("Report.old");

        // Second Right enters first child as usual
        await session.ExecuteAsync(Expand);
        pane.SelectedEntry!.Value.FullPath.Should().Be(Path.Combine(RootPath, "archive", "Report.old"));

        // Also test bottom-edge already-expanded folder scrolls its first child into view
        await MoveToPathAsync(session, Path.Combine(RootPath, "zebra"));
        await session.ExecuteAsync(Expand);
        Drain(posted);
        readCounts[Path.Combine(RootPath, "zebra")].Should().Be(1);

        session.AppendFilterText("zeb");
        await session.ExecuteAsync(Expand);
        Drain(posted);

        pane.IsFilterActive.Should().BeFalse();
        pane.SelectedEntry!.Value.FullPath.Should().Be(Path.Combine(RootPath, "zebra"));
        readCounts[Path.Combine(RootPath, "zebra")].Should().Be(1);
        var visibleEntries = Enumerable.Range(pane.Top, Math.Min(2, pane.EntryCount - pane.Top))
            .Select(i => pane.EntryAt(i).FullPath)
            .ToArray();
        visibleEntries.Should().Equal(
            Path.Combine(RootPath, "zebra"),
            Path.Combine(RootPath, "zebra", "inner.txt"));
    }

    [Fact]
    public async Task Filter_ExpandOnLoadingAndEmptyFoldersDoesNotReread()
    {
        var slowStarted = new ManualResetEventSlim(false);
        var slowGate = new ManualResetEventSlim(false);
        var slowPath = Path.Combine(RootPath, "slowDir");
        var emptyPath = Path.Combine(RootPath, "emptyDir");
        var readCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var posted = new Queue<Action>();
        using var session = new NavigationSession(
            RootPath,
            (path, _) =>
            {
                lock (readCounts)
                    readCounts[path] = readCounts.GetValueOrDefault(path) + 1;

                if (path.Equals(RootPath, StringComparison.OrdinalIgnoreCase))
                    return new DirectoryListing([new("emptyDir", true), new("slowDir", true)]);

                if (path.Equals(emptyPath, StringComparison.OrdinalIgnoreCase))
                    return new DirectoryListing([]);

                slowStarted.Set();
                slowGate.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();
                return new DirectoryListing([new("loaded.txt", false)]);
            });
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        var pane = session.Left;

        // Expand emptyDir so it is already known Empty
        await session.ExecuteAsync(Expand);
        Drain(posted);
        pane.SelectedEntry!.Value.BranchState.Should().Be(BranchState.Empty);

        // Filter to emptyDir and press Expand -> clears filter, no re-read
        session.AppendFilterText("emp");
        await session.ExecuteAsync(Expand);
        Drain(posted);
        pane.IsFilterActive.Should().BeFalse();
        pane.SelectedEntry!.Value.FullPath.Should().Be(emptyPath);
        readCounts[emptyPath].Should().Be(1);

        // Start loading slowDir in background, wait until read starts, filter to it, and press Expand -> clears filter, no duplicate read
        await MoveToPathAsync(session, slowPath);
        var loadTask = session.ExecuteAsync(Expand);
        slowStarted.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();
        pane.SelectedEntry!.Value.BranchState.Should().Be(BranchState.Loading);

        session.AppendFilterText("slow");
        await session.ExecuteAsync(Expand);
        pane.IsFilterActive.Should().BeFalse();
        pane.SelectedEntry!.Value.FullPath.Should().Be(slowPath);
        lock (readCounts)
            readCounts[slowPath].Should().Be(1);

        // Complete slowDir read and verify its child appears in the full tree
        slowGate.Set();
        await loadTask;
        Drain(posted);
        pane.SelectedEntry!.Value.FullPath.Should().Be(slowPath);
        pane.SelectedEntry!.Value.BranchState.Should().Be(BranchState.Expanded);
        Names(pane).Should().Contain("loaded.txt");
    }

    [Fact]
    public async Task Filter_ExpandOnFailingFolderShowsErrorInFullTreeWithFilterCleared()
    {
        var lockedPath = Path.Combine(RootPath, "locked");
        var posted = new Queue<Action>();
        using var session = new NavigationSession(
            RootPath,
            (path, _) => path.Equals(lockedPath, StringComparison.OrdinalIgnoreCase)
                ? DirectoryListing.Failure(DirectoryReadError.AccessDenied)
                : new DirectoryListing([new("locked", true), new("notes.txt", false)]));
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        var pane = session.Left;
        session.AppendFilterText("loc");
        pane.SelectedEntry!.Value.FullPath.Should().Be(lockedPath);

        await session.ExecuteAsync(Expand);
        Drain(posted);

        pane.IsFilterActive.Should().BeFalse();
        pane.SelectedEntry!.Value.FullPath.Should().Be(lockedPath);
        pane.SelectedEntry!.Value.BranchState.Should().Be(BranchState.Collapsed);
        pane.SelectedEntry!.Value.BranchError.Should().Be(DirectoryReadError.AccessDenied);
    }

    [Fact]
    public async Task Filter_ExpandAtZeroMatchesKeepsQueryAndPerformsNoRead()
    {
        var readCalls = 0;
        var posted = new Queue<Action>();
        using var session = new NavigationSession(
            RootPath,
            (_, _) =>
            {
                readCalls++;
                return new DirectoryListing([new("docs", true), new("notes.txt", false)]);
            });
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        var pane = session.Left;
        readCalls = 0;

        session.AppendFilterText("zzz");
        var viewBefore = pane.ViewVersion;
        await session.ExecuteAsync(Expand);
        Drain(posted);

        pane.IsFilterActive.Should().BeTrue();
        pane.FilterQuery.Should().Be("zzz");
        pane.Cursor.Should().BeNull();
        pane.ViewVersion.Should().Be(viewBefore);
        readCalls.Should().Be(0);
    }

    [Fact]
    public async Task Filter_ResizeTallerPullsContextParentBackIntoView()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [RootPath] = new([new("src", true)]),
            [Path.Combine(RootPath, "src")] = new([
                new("rep1.txt", false),
                new("rep2.txt", false),
                new("rep3.txt", false),
                new("rep4.txt", false)
            ])
        };
        var posted = new Queue<Action>();
        using var session = new NavigationSession(RootPath, (path, _) => fs[path]);
        session.Resize(2); // 1 filter row + 1 entry row
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        await session.ExecuteAsync(Expand);
        Drain(posted);

        var pane = session.Left;
        session.AppendFilterText("rep");
        pane.Cursor.Should().Be(1);
        pane.Top.Should().Be(1);

        // Growing viewport leaves enough rows below cursor (rep2..rep4), so only context pulling shifts Top to 0
        session.Resize(4); // 1 filter row + 3 entry rows
        pane.Cursor.Should().Be(1);
        pane.Top.Should().Be(0);
        pane.EntryAt(pane.Top).Entry.Name.Should().Be("src");
    }

    [Fact]
    public async Task Filter_RootSwitchReleasesCachedVisibleMarkNames()
    {
        var weakName = await PopulateAndSwitchRootAsync();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        weakName.IsAlive.Should().BeFalse();

        static async Task<WeakReference> PopulateAndSwitchRootAsync()
        {
            var uniqueName = string.Create(null, $"marked-{Guid.NewGuid():N}.txt");
            var weak = new WeakReference(uniqueName);
            var posted = new Queue<Action>();
            using var session = new NavigationSession(
                RootPath,
                (path, _) => path.Equals(RootPath, StringComparison.OrdinalIgnoreCase)
                    ? new DirectoryListing([new(uniqueName, false)])
                    : new DirectoryListing([new("other.txt", false)]));
            session.Resize(10);
            await session.StartAsync(posted.Enqueue, () => { });
            Drain(posted);

            await session.ExecuteAsync(MarkAll);
            session.Left.MarkCount.Should().Be(1);
            session.Left.HiddenMarkCount.Should().Be(0);
            uniqueName = null!;

            var target = Path.Combine(RootPath, "sub");
            var openReq = session.Left.OpenPath(target);
            openReq.Complete(new DirectoryListing([new("other.txt", false)]));
            session.Left.MarkCount.Should().Be(0);
            session.Left.HiddenMarkCount.Should().Be(0);
            session.Left.CaptureHiddenMarkIds().Should().BeNull();
            return weak;
        }
    }

    [Fact]
    public async Task Filter_ZeroMatchTypoCorrectionReusesProjectionDictionary()
    {
        var entries = new DirectoryEntry[10_000];
        for (var i = 0; i < entries.Length; i++)
            entries[i] = new($"report-{i:D6}.txt", false);

        var posted = new Queue<Action>();
        using var session = new NavigationSession(RootPath, (_, _) => new DirectoryListing([.. entries]));
        session.Resize(20);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        // Warm up r -> rx (0 matches) -> Backspace -> r
        session.AppendFilterText("r");
        session.AppendFilterText("x");
        session.Left.FilterMatchCount.Should().Be(0);
        session.DeleteFilterGrapheme();
        session.Left.FilterMatchCount.Should().Be(entries.Length);

        // Second cycle must reuse _treeToProjection capacity instead of reallocating dictionary
        session.AppendFilterText("x");
        var before = GC.GetAllocatedBytesForCurrentThread();
        session.DeleteFilterGrapheme();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        session.Left.FilterMatchCount.Should().Be(entries.Length);
        allocated.Should().BeLessThan(150_000);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Filter_EditAndBackspaceDuringPendingOpenWorkForBothOutcomes(bool failOpen)
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [RootPath] = new([new("folder", true), new("file.txt", false)]),
            [Path.Combine(RootPath, "folder")] = failOpen
                ? DirectoryListing.Failure(DirectoryReadError.AccessDenied)
                : new DirectoryListing([new("inside.txt", false)])
        };
        var gate = new ManualResetEventSlim(false);
        var started = new ManualResetEventSlim(false);
        var posted = new Queue<Action>();
        using var session = new NavigationSession(
            RootPath,
            (path, _) =>
            {
                if (path.Equals(Path.Combine(RootPath, "folder"), StringComparison.OrdinalIgnoreCase))
                {
                    started.Set();
                    gate.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();
                }

                return fs[path];
            });
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        var pane = session.Left;
        await session.ExecuteAsync(Home);
        pane.IsParentSelected.Should().BeTrue();

        session.AppendFilterText("f");
        var openTask = session.ExecuteAsync(Open);
        started.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();
        pane.LoadingPath.Should().Be(Path.Combine(RootPath, "folder"));

        // Append and delete characters while open is pending
        session.AppendFilterText("i").Should().BeTrue();
        pane.FilterQuery.Should().Be("fi");
        session.DeleteFilterGrapheme().Should().BeTrue();
        pane.FilterQuery.Should().Be("f");
        session.DeleteFilterGrapheme().Should().BeTrue();
        pane.IsFilterActive.Should().BeFalse();

        gate.Set();
        await openTask;
        Drain(posted);

        if (failOpen)
        {
            pane.Path.Should().Be(RootPath);
            pane.OpenError.Should().Be(DirectoryReadError.AccessDenied);
            pane.IsParentSelected.Should().BeTrue();
            pane.Cursor.Should().BeNull();
        }
        else
        {
            pane.Path.Should().Be(Path.Combine(RootPath, "folder"));
            pane.IsFilterActive.Should().BeFalse();
            pane.SelectedEntry!.Value.Entry.Name.Should().Be("inside.txt");
        }
    }

    private static string[] Names(DirectoryPane pane) =>
        Enumerable.Range(0, pane.EntryCount).Select(i => pane.EntryAt(i).Entry.Name).ToArray();

    private static async Task MoveToPathAsync(NavigationSession session, string fullPath)
    {
        await session.ExecuteAsync(Home);
        if (session.Active.IsParentSelected)
            await session.ExecuteAsync(Down);

        for (var i = 0; i < session.Active.EntryCount + 2; i++)
        {
            if (session.Active.SelectedEntry?.FullPath.Equals(fullPath, StringComparison.OrdinalIgnoreCase) == true)
                return;
            await session.ExecuteAsync(Down);
        }

        throw new InvalidOperationException($"Could not locate '{fullPath}' in pane.");
    }

    private static void Drain(Queue<Action> posted)
    {
        while (posted.Count > 0)
            posted.Dequeue()();
    }
}
