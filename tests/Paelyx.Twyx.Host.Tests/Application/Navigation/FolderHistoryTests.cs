using System.Collections.Concurrent;
using FluentAssertions;
using Paelyx.Twyx.Application.Favorites;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Navigation.Loading;
using Paelyx.Twyx.Application.Navigation.Refresh;
using Paelyx.Twyx.Application.Navigation.Sorting;
using Paelyx.Twyx.Application.Paths;
using Paelyx.Twyx.Host.Tests.Infrastructure;
using Xunit;
using static Paelyx.Twyx.Application.Navigation.NavigationCommand;

namespace Paelyx.Twyx.Host.Tests.Application.Navigation;

public sealed class FolderHistoryTests
{
    private const string RootA = @"C:\A";
    private const string RootB = @"C:\A\B";
    private const string RootC = @"C:\A\B\C";
    private const string RootD = @"C:\A\B\D";

    [Fact]
    public void Model_TracksNavigationBranchesBoundariesRepeatsAndCapacity()
    {
        var history = new FolderHistory(capacity: 3);
        history.HasEntries.Should().BeFalse();
        history.TryStep(-1, null, out _, out _).Should().BeFalse();
        history.TryStep(1, null, out _, out _).Should().BeFalse();

        history.Reset(RootA);
        history.RecordVisit(new FolderHistoryEntry(RootA, "B", true, false, 1, 0), RootB);
        history.RecordVisit(new FolderHistoryEntry(RootB, "C", true, false, 2, 1), RootC);
        CountBackSteps(history).Should().Be(2);

        // Back -> Back -> Forward => B
        history.TryStep(-1, null, out var bId, out var bEntry).Should().BeTrue();
        bEntry.Path.Should().Be(RootB);
        bEntry.SelectedName.Should().Be("C");
        history.CompleteStep(bId, new FolderHistoryEntry(RootC, "c.txt", false, false, 0, 0)).Should().BeTrue();

        history.TryStep(-1, null, out var aId, out var aEntry).Should().BeTrue();
        aEntry.Path.Should().Be(RootA);
        history.CompleteStep(aId, new FolderHistoryEntry(RootB, "x", false, false, 4, 2)).Should().BeTrue();
        history.TryStep(-1, null, out _, out _).Should().BeFalse();

        history.TryStep(1, null, out var fwdBId, out var fwdB).Should().BeTrue();
        fwdB.Path.Should().Be(RootB);
        fwdB.SelectedName.Should().Be("x");
        fwdB.Cursor.Should().Be(4);
        fwdB.Top.Should().Be(2);
        history.CompleteStep(fwdBId, new FolderHistoryEntry(RootA, "B", true, false, 1, 0)).Should().BeTrue();

        // Visiting D from B discards C and evicts oldest A because capacity is 3 -> [B, D]
        history.RecordVisit(new FolderHistoryEntry(RootB, "D", true, false, 0, 0), RootD);
        history.TryStep(1, null, out _, out _).Should().BeFalse();
        history.TryStep(-1, null, out var backToB, out var backB).Should().BeTrue();
        backB.Path.Should().Be(RootB);
        history.CompleteStep(backToB, FolderHistoryEntry.ForPath(RootD)).Should().BeTrue();

        // Same root ignoring drive case does not record or truncate forward.
        history.RecordVisit(FolderHistoryEntry.ForPath(RootB), @"c:\A\B\");
        history.TryStep(1, null, out _, out var stillD).Should().BeTrue();
        stillD.Path.Should().Be(RootD);

        // Exact folder casing distinguishes different roots.
        history.RecordVisit(FolderHistoryEntry.ForPath(RootB), @"C:\a\B");
        CountBackSteps(history).Should().Be(2);
        history.TryStep(1, null, out _, out _).Should().BeFalse();

        // Capacity eviction drops oldest entries when pushing past limit.
        history.RecordVisit(FolderHistoryEntry.ForPath(@"C:\a\B"), @"C:\E");
        CountBackSteps(history).Should().Be(2);
        history.TryStep(-1, null, out var prev1, out var prev1Entry).Should().BeTrue();
        prev1Entry.Path.Should().Be(@"C:\a\B");
        history.CompleteStep(prev1, FolderHistoryEntry.ForPath(@"C:\E")).Should().BeTrue();
        history.TryStep(-1, null, out var prev2, out var prev2Entry).Should().BeTrue();
        prev2Entry.Path.Should().Be(RootB);
        history.CompleteStep(prev2, FolderHistoryEntry.ForPath(@"C:\a\B")).Should().BeTrue();
        history.TryStep(-1, null, out _, out _).Should().BeFalse();
    }

    [Fact]
    public async Task History_AllowsIndependentRepeatedVisitsAB_AAndRespectsLimit100()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.Ordinal)
        {
            [RootA] = new([new("B", true), new("first.txt", false), new("second.txt", false)]),
            [RootB] = new([new("b.txt", false)])
        };
        var posted = new Queue<Action>();
        using var session = new NavigationSession(RootA, (path, _) => fs[path]);
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        // Leave A at first.txt -> B
        await session.ExecuteAsync(Down); // first.txt
        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be("first.txt");
        await session.ExecuteAsync(Up); // B
        // Enter B via GoToPath so we keep cursor on first.txt in A!
        using var navSession = new NavigationSession(RootA, (path, _) => fs[path], probe: (_, _) => new(PathTarget.Directory));
        navSession.Resize(10);
        await navSession.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        await navSession.ExecuteAsync(Down); // first.txt
        using (var go1 = navSession.TryBeginGoToPath()!)
        {
            await go1.SubmitAsync(RootB, err => err.Should().BeNull());
            Drain(posted);
        }

        // From B go back to A via GoToPath and select second.txt
        using (var go2 = navSession.TryBeginGoToPath()!)
        {
            await go2.SubmitAsync(RootA, err => err.Should().BeNull());
            Drain(posted);
        }
        await navSession.ExecuteAsync(Down); // first.txt
        await navSession.ExecuteAsync(Down); // second.txt

        // Go back to B (saves second.txt on latest A)
        await navSession.ExecuteAsync(HistoryBack);
        Drain(posted);
        navSession.Left.Path.Should().Be(RootB);

        // Back again -> first A with first.txt
        await navSession.ExecuteAsync(HistoryBack);
        Drain(posted);
        navSession.Left.Path.Should().Be(RootA);
        navSession.Left.SelectedEntry!.Value.Entry.Name.Should().Be("first.txt");

        // Forward -> B -> Forward -> second A with second.txt
        await navSession.ExecuteAsync(HistoryForward);
        Drain(posted);
        await navSession.ExecuteAsync(HistoryForward);
        Drain(posted);
        navSession.Left.Path.Should().Be(RootA);
        navSession.Left.SelectedEntry!.Value.Entry.Name.Should().Be("second.txt");
    }

    [Fact]
    public async Task History_Enforces100VisitLimitIncludingCurrent()
    {
        var paths = Enumerable.Range(0, 105).Select(i => $@"C:\dir-{i:000}").ToArray();
        var posted = new Queue<Action>();
        using var session = new NavigationSession(paths[0], (_, _) => new DirectoryListing([new("f.txt", false)]),
            probe: (_, _) => new(PathTarget.Directory));
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        for (var i = 1; i < paths.Length; i++)
        {
            using var go = session.TryBeginGoToPath()!;
            await go.SubmitAsync(paths[i], err => err.Should().BeNull());
            Drain(posted);
        }

        var backCount = 0;
        while (true)
        {
            var before = session.Left.Path;
            await session.ExecuteAsync(HistoryBack);
            if (posted.Count == 0)
                break;
            Drain(posted);
            session.Left.Path.Should().NotBe(before);
            backCount++;
        }

        // 100 visits total including current -> 99 steps back, oldest surviving is dir-005.
        backCount.Should().Be(99);
        session.Left.Path.Should().Be(paths[5]);
    }

    [Fact]
    public async Task History_BoundaryIsCompleteNoOpWithoutClearingErrorOrRedrawing()
    {
        var reads = 0;
        var redraws = 0;
        var posted = new Queue<Action>();
        using var session = new NavigationSession(RootA, (path, _) =>
        {
            reads++;
            return path == RootA
                ? new DirectoryListing([new("denied", true)])
                : DirectoryListing.Failure(DirectoryReadError.AccessDenied);
        });
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => redraws++);
        Drain(posted);

        await session.ExecuteAsync(Open);
        Drain(posted);
        session.Left.OpenError.Should().Be(DirectoryReadError.AccessDenied);

        reads = 0;
        var redrawsBefore = redraws;
        var contentBefore = session.Left.ContentVersion;
        var navBefore = session.Left.UserNavigationVersion;

        await session.ExecuteAsync(HistoryBack);
        await session.ExecuteAsync(HistoryForward);

        reads.Should().Be(0);
        redraws.Should().Be(redrawsBefore);
        session.Left.ContentVersion.Should().Be(contentBefore);
        session.Left.UserNavigationVersion.Should().Be(navBefore);
        session.Left.OpenError.Should().Be(DirectoryReadError.AccessDenied);
    }

    [Fact]
    public async Task History_IsIndependentPerPaneAndTabAndSurvivesFirstPinAndCloseLastTab()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.Ordinal)
        {
            [RootA] = new([new("B", true)]),
            [RootB] = new([new("C", true)]),
            [RootC] = new([new("file.txt", false)])
        };
        var posted = new Queue<Action>();
        using var session = new NavigationSession(RootA, (path, _) => fs[path]);
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        // Shared initial start -> Left and Right histories are independent.
        await session.ExecuteAsync(Open); // Left: A -> B
        Drain(posted);
        session.Left.Path.Should().Be(RootB);
        session.Right.Path.Should().Be(RootA);

        // First pin keeps the exact pane and its history.
        await session.ExecuteAsync(PinTab);
        await session.ExecuteAsync(HistoryBack);
        Drain(posted);
        session.Left.Path.Should().Be(RootA);
        await session.ExecuteAsync(HistoryForward);
        Drain(posted);
        session.Left.Path.Should().Be(RootB);

        // Second tab gets a fresh empty history even at the same path B.
        await session.ExecuteAsync(PinTab);
        Drain(posted);
        session.Left.Path.Should().Be(RootB);
        await session.ExecuteAsync(HistoryBack);
        posted.Should().BeEmpty();
        session.Left.Path.Should().Be(RootB);

        // Switch back to tab 1 -> history still has B <- A.
        await session.ExecuteAsync(PreviousTab);
        session.Left.Path.Should().Be(RootB);
        await session.ExecuteAsync(HistoryBack);
        Drain(posted);
        session.Left.Path.Should().Be(RootA);

        // Close tab 2, then close last tab -> remaining pane keeps its history.
        await session.ExecuteAsync(NextTab);
        await session.ExecuteAsync(CloseTab);
        session.Left.Path.Should().Be(RootA);
        await session.ExecuteAsync(CloseTab);
        await session.ExecuteAsync(HistoryForward);
        Drain(posted);
        session.Left.Path.Should().Be(RootB);

        // Right pane never got Left's history.
        await session.ExecuteAsync(SwitchPane);
        await session.ExecuteAsync(HistoryBack);
        posted.Should().BeEmpty();
        session.Right.Path.Should().Be(RootA);
    }

    [Fact]
    public async Task History_RestoredLazyTabHasIndependentHistory()
    {
        var snapshot = new TabSnapshot(
            [PaneTab.TryCreate(RootA)!, PaneTab.TryCreate(RootA)!],
            []);
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.Ordinal)
        {
            [RootA] = new([new("B", true)]),
            [RootB] = new([new("file.txt", false)])
        };
        var posted = new Queue<Action>();
        using var session = new NavigationSession(RootA, (path, _) => fs[path], tabs: snapshot);
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        await session.ExecuteAsync(Open); // Tab 1: A -> B
        Drain(posted);
        session.Left.Path.Should().Be(RootB);

        // Lazily activate Tab 2 (also rooted at A) -> independent history!
        await session.ExecuteAsync(NextTab);
        Drain(posted);
        session.Left.Path.Should().Be(RootA);
        await session.ExecuteAsync(HistoryBack);
        posted.Should().BeEmpty();
        await session.ExecuteAsync(HistoryForward);
        posted.Should().BeEmpty();
    }

    [Fact]
    public async Task History_TracksAllNavigationSourcesAndIgnoresNonTransitions()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [@"C:\"] = new([new("A", true)]),
            [RootA] = new([new("B", true), new("doc.txt", false)]),
            [RootB] = new([new("C", true)]),
            [RootC] = new([new("file.txt", false)]),
            [@"D:\"] = new([new("fav", true)]),
            [@"D:\fav"] = new([new("inside.txt", false)])
        };
        var drives = new DriveListing([new('C', @"C:\"), new('D', @"D:\")]);
        var launcher = new FakeFileLauncher();
        var posted = new ConcurrentQueue<Action>();
        var drivesPublished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var session = new NavigationSession(
            RootA,
            (path, _) => fs[path],
            readDrives: _ => drives,
            probe: (path, _) => new(fs.ContainsKey(path) ? PathTarget.Directory : PathTarget.File),
            fileLauncher: launcher);
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () =>
        {
            if (session.DriveBar.HasLoaded)
                drivesPublished.TrySetResult();
        });
        Drain(posted);

        // Pin A so GoToTabHome can be tested later.
        await session.ExecuteAsync(PinTab);

        // Non-transitions: launch file, expand, collapse, sort, cursor move, filter, refresh.
        await session.ExecuteAsync(Down); // doc.txt
        await session.ExecuteAsync(Open);
        launcher.Calls.Should().ContainSingle();
        await session.ExecuteAsync(Up); // B
        await session.ExecuteAsync(Expand);
        Drain(posted);
        await session.ExecuteAsync(Collapse);
        await session.ExecuteAsync(SortBySize);
        Drain(posted);
        session.AppendFilterText("doc");
        session.ClearFilter();
        await session.RefreshPaneAsync(session.Left);
        Drain(posted);
        await session.ExecuteAsync(HistoryBack);
        posted.Should().BeEmpty();

        // Enter: A -> B
        await session.ExecuteAsync(Open);
        Drain(posted);
        session.Left.Path.Should().Be(RootB);

        // Parent: B -> A
        await session.ExecuteAsync(Parent);
        Drain(posted);
        session.Left.Path.Should().Be(RootA);

        // Drive: A -> D:\ (wait for drive loader publication before confirming).
        await session.BeginDriveSelectionAsync(PaneSide.Left);
        while (!session.DriveBar.HasLoaded)
        {
            if (posted.TryDequeue(out var action))
                action();
            else
                await Task.Delay(5);
        }
        Drain(posted);
        await session.ConfirmDriveLetterAsync('D');
        Drain(posted);
        session.Left.Path.Should().Be(@"D:\");

        // Favorite (SubmitDirectoryAsync): D:\ -> D:\fav
        using (var fav = session.TryBeginGoToPath()!)
        {
            await fav.SubmitDirectoryAsync(@"D:\fav", err => err.Should().BeNull());
            Drain(posted);
        }
        session.Left.Path.Should().Be(@"D:\fav");

        // Tab home: D:\fav -> A
        await session.ExecuteAsync(GoToTabHome);
        Drain(posted);
        session.Left.Path.Should().Be(RootA);

        // Open in opposite pane: select B (SortBySize put folders after files), affects only Right pane.
        while (session.Left.SelectedEntry is not { Entry.IsDirectory: true })
            await session.ExecuteAsync(Down);
        await session.ExecuteAsync(OpenInRightPane); // opens B in Right
        Drain(posted);
        session.Right.Path.Should().Be(RootB);
        session.Left.Path.Should().Be(RootA);

        // Verify Right pane history is [A, B], Left pane history is [A, B, A, D:\, D:\fav, A].
        await session.ExecuteAsync(SwitchPane);
        await session.ExecuteAsync(HistoryBack);
        Drain(posted);
        session.Right.Path.Should().Be(RootA);
        await session.ExecuteAsync(HistoryBack);
        posted.Should().BeEmpty();

        await session.ExecuteAsync(SwitchPane);
        string[] expectedLeft = [@"D:\fav", @"D:\", RootA, RootB, RootA];
        foreach (var expected in expectedLeft)
        {
            await session.ExecuteAsync(HistoryBack);
            Drain(posted);
            session.Left.Path.Should().Be(expected);
        }
        await session.ExecuteAsync(HistoryBack);
        posted.Should().BeEmpty();
    }

    [Fact]
    public async Task History_RestoresExactEntryAndTopAndHandlesResizeSortFilterAndMissingEntries()
    {
        var entries = Enumerable.Range(0, 40)
            .Select(i => new DirectoryEntry($"item-{i:00}.txt", IsDirectory: false, SizeBytes: 40 - i));
        var aEntries = entries.Prepend(new DirectoryEntry("sub", true));
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.Ordinal)
        {
            [RootA] = new([.. aEntries]),
            [Path.Combine(RootA, "sub")] = new([new("inside.txt", false)])
        };
        var posted = new Queue<Action>();
        using var session = new NavigationSession(RootA, (path, _) => fs[path],
            probe: (_, _) => new(PathTarget.Directory));
        session.Resize(6); // 1 row [..] + 5 entries
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        // Scroll deep into A and leave via GoToPath.
        for (var i = 0; i < 20; i++)
            await session.ExecuteAsync(Down);
        var savedName = session.Left.SelectedEntry!.Value.Entry.Name;
        var savedTop = session.Left.Top;
        savedTop.Should().BePositive();

        using (var go = session.TryBeginGoToPath()!)
        {
            await go.SubmitAsync(Path.Combine(RootA, "sub"), err => err.Should().BeNull());
            Drain(posted);
        }

        // Change sort order while in sub, then resize smaller before going back.
        await session.ExecuteAsync(SortBySize);
        Drain(posted);
        session.Resize(4); // 1 row [..] + 3 entries

        await session.ExecuteAsync(HistoryBack);
        Drain(posted);

        // Exact item still selected even after sort order changed, and Top is clamped cleanly.
        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be(savedName);
        session.Left.Cursor!.Value.Should().BeInRange(session.Left.Top, session.Left.Top + 2);

        // Navigate back to sub with [..] selected, then return.
        await session.ExecuteAsync(HistoryForward);
        Drain(posted);
        await session.ExecuteAsync(Home);
        session.Left.IsParentSelected.Should().BeTrue();
        await session.ExecuteAsync(HistoryBack);
        Drain(posted);
        await session.ExecuteAsync(HistoryForward);
        Drain(posted);
        session.Left.IsParentSelected.Should().BeTrue();

        // Remove saved item and replace list with shorter list -> clamps to nearest valid index.
        await session.ExecuteAsync(HistoryBack);
        Drain(posted);
        fs[RootA] = new([new("only-0.txt", false), new("only-1.txt", false)]);
        await session.ExecuteAsync(HistoryForward);
        Drain(posted);
        await session.ExecuteAsync(HistoryBack);
        Drain(posted);
        session.Left.Cursor.Should().Be(1);

        // Empty folder restores standard [..] selection.
        fs[RootA] = new([]);
        await session.ExecuteAsync(HistoryForward);
        Drain(posted);
        await session.ExecuteAsync(HistoryBack);
        Drain(posted);
        session.Left.EntryCount.Should().Be(0);
        session.Left.IsParentSelected.Should().BeTrue();
    }

    [Fact]
    public async Task History_RestoresExactNameAndTypeWhenCaseVariantsOrReplacementExist()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.Ordinal)
        {
            [RootA] = new([new("report", true), new("report", false), new("Report", false)]),
            [RootB] = new([new("b.txt", false)])
        };
        var posted = new Queue<Action>();
        using var session = new NavigationSession(RootA, (path, _) => fs[path],
            probe: (_, _) => new(PathTarget.Directory));
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        // Select lowercase file "report".
        while (session.Left.SelectedEntry is not { Entry: { IsDirectory: false, Name: "report" } })
            await session.ExecuteAsync(Down);

        using (var go = session.TryBeginGoToPath()!)
        {
            await go.SubmitAsync(RootB, err => err.Should().BeNull());
            Drain(posted);
        }

        // Go back -> exact lowercase file "report" is selected.
        await session.ExecuteAsync(HistoryBack);
        Drain(posted);
        session.Left.SelectedEntry!.Value.Entry.Should().Be(new DirectoryEntry("report", IsDirectory: false));

        // Now remove the file "report", leaving only dir "report" and file "Report" -> must NOT select the directory.
        await session.ExecuteAsync(HistoryForward);
        Drain(posted);
        fs[RootA] = new([new("report", true), new("Report", false)]);
        await session.ExecuteAsync(HistoryBack);
        Drain(posted);
        session.Left.SelectedEntry!.Value.Entry.Should().NotBe(new DirectoryEntry("report", IsDirectory: false));
    }

    [Fact]
    public async Task History_ExpandedBranchAndEmptyFilterCaptureExpectedTopLevelOrOrigin()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.Ordinal)
        {
            [RootA] = new([new("alpha", true), new("beta", true)]),
            [Path.Combine(RootA, "alpha")] = new([new("nested.txt", false)]),
            [RootB] = new([new("b.txt", false)])
        };
        var posted = new Queue<Action>();
        using var session = new NavigationSession(RootA, (path, _) => fs[path],
            probe: (_, _) => new(PathTarget.Directory));
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        // Expand alpha and focus nested.txt -> leaving records top-level "alpha".
        await session.ExecuteAsync(Expand);
        Drain(posted);
        await session.ExecuteAsync(Down);
        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be("nested.txt");
        using (var go = session.TryBeginGoToPath()!)
        {
            await go.SubmitAsync(RootB, err => err.Should().BeNull());
            Drain(posted);
        }
        await session.ExecuteAsync(HistoryBack);
        Drain(posted);
        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be("alpha");
        session.Left.SelectedEntry!.Value.Depth.Should().Be(0);

        // Filter to zero matches after focusing beta -> leaving saves beta origin, filter cleared on return.
        await session.ExecuteAsync(Down); // beta
        session.AppendFilterText("zzz");
        session.Left.FilterMatchCount.Should().Be(0);
        using (var go = session.TryBeginGoToPath()!)
        {
            await go.SubmitAsync(RootB, err => err.Should().BeNull());
            Drain(posted);
        }
        await session.ExecuteAsync(HistoryBack);
        Drain(posted);
        session.Left.IsFilterActive.Should().BeFalse();
        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be("beta");
    }

    [Fact]
    public async Task History_SkipsUnavailableVisitsInBothDirectionsAndNeverLaunchesReplacementFile()
    {
        const string nestedD = @"C:\A\B\C\D";
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.Ordinal)
        {
            [RootA] = new([new("B", true), new("keep.txt", false)]),
            [RootB] = new([new("C", true)]),
            [RootC] = new([new("D", true)]),
            [nestedD] = new([new("file.txt", false)])
        };
        var unavailable = new HashSet<string>(StringComparer.Ordinal);
        var launcher = new FakeFileLauncher();
        var posted = new Queue<Action>();
        using var session = new NavigationSession(RootA, (path, _) =>
            unavailable.Contains(path) ? DirectoryListing.Failure(DirectoryReadError.AccessDenied) : fs[path],
            fileLauncher: launcher);
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        // Navigate A -> B -> C -> D
        await session.ExecuteAsync(Open); Drain(posted);
        await session.ExecuteAsync(Open); Drain(posted);
        await session.ExecuteAsync(Open); Drain(posted);
        session.Left.Path.Should().Be(nestedD);

        // Make B and C unavailable; keep D with a mark and filter.
        await session.ExecuteAsync(ToggleMark);
        session.AppendFilterText("fi");
        unavailable.Add(RootB);
        unavailable.Add(RootC);

        // Back #1 hits C (denied) -> stays on D with mark/filter/error, removes C.
        await session.ExecuteAsync(HistoryBack);
        Drain(posted);
        session.Left.Path.Should().Be(nestedD);
        session.Left.OpenError.Should().Be(DirectoryReadError.AccessDenied);
        session.Left.MarkCount.Should().Be(1);
        session.Left.IsFilterActive.Should().BeTrue();

        // Back #2 hits B (denied) -> stays on D, removes B.
        await session.ExecuteAsync(HistoryBack);
        Drain(posted);
        session.Left.Path.Should().Be(nestedD);
        session.Left.OpenError.Should().Be(DirectoryReadError.AccessDenied);

        // Back #3 opens A directly!
        await session.ExecuteAsync(HistoryBack);
        Drain(posted);
        session.Left.Path.Should().Be(RootA);
        session.Left.OpenError.Should().BeNull();

        // Now make D unavailable and try Forward -> stays on A with error, removes D.
        unavailable.Add(nestedD);
        await session.ExecuteAsync(HistoryForward);
        Drain(posted);
        session.Left.Path.Should().Be(RootA);
        session.Left.OpenError.Should().Be(DirectoryReadError.AccessDenied);
        await session.ExecuteAsync(HistoryForward);
        posted.Should().BeEmpty();
        launcher.Calls.Should().BeEmpty();
    }

    [Fact]
    public void History_FastDoubleBackCancelsSupersededReadAndReverseStepRestoresCurrentWithoutRead()
    {
        var nav = new DirectoryNavigation(RootA);
        nav.InitialRead.Complete(new([new("B", true)]));
        nav.Execute(Open, 10).ReadRequest!.Complete(new([new("C", true)]));
        nav.Execute(Open, 10).ReadRequest!.Complete(new([new("c.txt", false)]));
        nav.Active.Path.Should().Be(RootC);

        // Back #1 -> B (pending)
        var readB = nav.Execute(HistoryBack, 10).ReadRequest!;
        readB.Path.Should().Be(RootB);
        nav.Active.LoadingPath.Should().Be(RootB);

        // Back #2 -> A (cancels B!)
        var readA = nav.Execute(HistoryBack, 10).ReadRequest!;
        readB.IsCancelled.Should().BeTrue();
        readA.Path.Should().Be(RootA);

        // Late completion of B is ignored and does not modify history.
        readB.Complete(DirectoryListing.Failure(DirectoryReadError.AccessDenied)).Should().BeFalse();

        // Completing A makes Forward lead to B (not removed!).
        readA.Complete(new([new("B", true)])).Should().BeTrue();
        nav.Active.Path.Should().Be(RootA);
        var forwardToB = nav.Execute(HistoryForward, 10).ReadRequest!;
        forwardToB.Path.Should().Be(RootB);
        forwardToB.Complete(new([new("C", true)])).Should().BeTrue();
        nav.Active.Path.Should().Be(RootB);

        // Reverse step back to still-visible current position cancels pending read without re-reading.
        var pendingBack = nav.Execute(HistoryBack, 10).ReadRequest!;
        var reverse = nav.Execute(HistoryForward, 10);
        pendingBack.IsCancelled.Should().BeTrue();
        reverse.ReadRequest.Should().BeNull();
        nav.Active.LoadingPath.Should().BeNull();
        nav.Active.Path.Should().Be(RootB);
    }

    [Fact]
    public void History_StartupErrorAndHiddenInitialReadDoNotBecomePredecessor()
    {
        // 1. Startup error -> first successful open has no predecessor.
        var navError = new DirectoryNavigation(RootA);
        navError.InitialRead.Complete(DirectoryListing.Failure(DirectoryReadError.AccessDenied));
        navError.Active.Path.Should().Be(RootA);
        navError.Active.OpenError.Should().BeNull();
        navError.Active.ReadError.Should().Be(DirectoryReadError.AccessDenied);

        navError.Active.OpenPath(RootB).Complete(new([new("ok.txt", false)]));
        navError.Active.Path.Should().Be(RootB);
        navError.Execute(HistoryBack, 10).ReadRequest.Should().BeNull();

        // 2. Hidden intermediate initial read superseded by B does not become predecessor when B succeeds.
        // InitialRead is shared with Right, so Right accepts it while Left ignores it and has no predecessor.
        var navHidden = new DirectoryNavigation(RootA);
        var openB = navHidden.Left.OpenPath(RootB);
        navHidden.InitialRead.Complete(new([new("hidden.txt", false)]));
        openB.Complete(new([new("b.txt", false)])).Should().BeTrue();
        navHidden.Left.Path.Should().Be(RootB);
        navHidden.Execute(HistoryBack, 10).ReadRequest.Should().BeNull();

        // 3. When B fails after hidden initial read populated tree, restored A becomes anchor.
        var navRestored = new DirectoryNavigation(RootA);
        var failB = navRestored.Left.OpenPath(RootB);
        navRestored.InitialRead.Complete(new([new("a.txt", false)]));
        failB.Complete(DirectoryListing.Failure(DirectoryReadError.AccessDenied)).Should().BeTrue();
        navRestored.Left.Path.Should().Be(RootA);
        navRestored.Left.OpenPath(RootC).Complete(new([new("c.txt", false)]));
        navRestored.Execute(HistoryBack, 10).ReadRequest!.Path.Should().Be(RootA);
    }

    [Fact]
    public void History_RedirectAndDeletionDuringReadAndServiceRootChangesBehaveProperly()
    {
        var nav = new DirectoryNavigation(RootA);
        nav.InitialRead.Complete(new([new("B", true)]));
        nav.Execute(Open, 10).ReadRequest!.Complete(new([new("b.txt", false)]));

        // Service rename of current root updates current path without adding a visit.
        var renameB = new PathRewriteIndex([new PathRename(RootB, @"C:\A\B2")]);
        nav.Active.ApplyPathRewrites(renameB).Should().BeTrue();
        nav.Active.Path.Should().Be(@"C:\A\B2");

        // Back goes to A, and Forward goes to renamed B2!
        nav.Execute(HistoryBack, 10).ReadRequest!.Complete(new([new("B2", true)]));
        nav.Active.Path.Should().Be(RootA);
        var fwd = nav.Execute(HistoryForward, 10).ReadRequest!;
        fwd.Path.Should().Be(@"C:\A\B2");

        // Redirect while Forward is pending updates target path.
        var redirectScope = new RefreshScope(new OperationRefreshPlan(
            [@"C:\A"],
            RenamedPath: new PathRename(@"C:\A\B2", @"C:\A\B3")));
        var redirected = nav.Active.PrepareSilentRefresh(redirectScope, _ => { }).Should().ContainSingle().Subject;
        redirected.Path.Should().Be(@"C:\A\B3");
        redirected.Complete(new([new("inside.txt", false)])).Should().BeTrue();
        nav.Active.Path.Should().Be(@"C:\A\B3");

        // Confirmed deletion of target during pending read rejects stale success and removes only that visit.
        nav.Execute(HistoryBack, 10).ReadRequest!.Complete(new([new("B3", true)]));
        var staleFwd = nav.Execute(HistoryForward, 10).ReadRequest!;
        var deleteScope = new RefreshScope(new OperationRefreshPlan([@"C:\A"], DeletedPath: @"C:\A\B3"));
        nav.Active.PrepareSilentRefresh(deleteScope, _ => { });
        staleFwd.Complete(new([new("stale.txt", false)])).Should().BeTrue();
        nav.Active.Path.Should().Be(RootA);
        nav.Active.OpenError.Should().Be(DirectoryReadError.ReadFailed);
        nav.Execute(HistoryForward, 10).ReadRequest.Should().BeNull();
    }

    [Fact]
    public async Task History_SecondPaneRemainsResponsiveDuringSlowHistoryRead()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.Ordinal)
        {
            [RootA] = new([new("B", true), new("a1.txt", false), new("a2.txt", false)]),
            [RootB] = new([new("b.txt", false)])
        };
        var slowBack = false;
        var posted = new Queue<Action>();
        using var session = new NavigationSession(RootA, (path, _) =>
        {
            if (slowBack && path == RootA)
            {
                started.SetResult();
                release.Wait(TimeSpan.FromSeconds(5));
            }

            return fs[path];
        });
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        await session.ExecuteAsync(Open);
        Drain(posted);
        slowBack = true;

        var backTask = session.ExecuteAsync(HistoryBack);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await session.ExecuteAsync(SwitchPane);
            await session.ExecuteAsync(Down);
            session.Right.SelectedEntry!.Value.Entry.Name.Should().Be("a1.txt");
            release.Set();
            await backTask.WaitAsync(TimeSpan.FromSeconds(5));
            Drain(posted);
            session.Left.Path.Should().Be(RootA);
            session.Right.SelectedEntry!.Value.Entry.Name.Should().Be("a1.txt");
        }
        finally
        {
            release.Set();
        }
    }

    [Fact]
    public async Task History_FallbackAncestorReadSyncsCurrentPathWithoutAddingVisit()
    {
        var nav = new DirectoryNavigation(RootB);
        nav.InitialRead.Complete(new([new("b.txt", false)]));
        var deleteScope = new RefreshScope(new OperationRefreshPlan([RootA], DeletedPath: RootB));
        var fallback = nav.Active.PrepareSilentRefresh(deleteScope, _ => { }).Should().ContainSingle().Subject;
        fallback.Path.Should().Be(RootA);
        fallback.Complete(new([new("a.txt", false)])).Should().BeTrue();
        nav.Active.Path.Should().Be(RootA);
        nav.Execute(HistoryBack, 10).ReadRequest.Should().BeNull();
    }

    [Fact]
    public void History_CancelOnCloseTabDriveHomeOrApplyPathDoesNotMutateHistory()
    {
        var nav = new DirectoryNavigation(RootA);
        nav.InitialRead.Complete(new([new("B", true)]));
        nav.Execute(PinTab, 10); // pin home at A
        nav.Execute(Open, 10).ReadRequest!.Complete(new([new("b.txt", false)])); // move to B

        var pendingBack = nav.Execute(HistoryBack, 10).ReadRequest!;
        nav.Execute(GoToTabHome, 10).ReadRequest!.Complete(new([new("home.txt", false)]));
        pendingBack.IsCancelled.Should().BeTrue();
        pendingBack.Complete(DirectoryListing.Failure(DirectoryReadError.AccessDenied)).Should().BeFalse();
        nav.Active.Path.Should().Be(RootA);
        // History is [A, B, A]; Back goes to B.
        nav.Execute(HistoryBack, 10).ReadRequest!.Path.Should().Be(RootB);

        var pending2 = nav.Execute(HistoryBack, 10).ReadRequest!;
        nav.Active.ApplyPath(RootC, new([new("c.txt", false)]), null);
        pending2.IsCancelled.Should().BeTrue();
        pending2.Complete(DirectoryListing.Failure(DirectoryReadError.AccessDenied)).Should().BeFalse();
        nav.Active.Path.Should().Be(RootC);
        nav.Execute(HistoryBack, 10).ReadRequest!.Path.Should().Be(RootA);
    }

    [Theory]
    [InlineData(@"c:\A", @"C:\A", true)]
    [InlineData(@"c:\A\sub", @"C:\A", true)]
    [InlineData(@"C:\a\sub", @"C:\A", false)]
    public void History_InvalidatesTargetAndAncestorDeletionRegardlessOfDriveCaseAndKeepsFolderCase(
        string visitPath, string deletedPath, bool shouldInvalidate)
    {
        var nav = new DirectoryNavigation(visitPath);
        nav.InitialRead.Complete(new([new("next", true)]));
        var nextPath = Path.Combine(visitPath, "next");
        nav.Execute(Open, 10).ReadRequest!.Complete(new([new("file.txt", false)]));

        var backReq = nav.Execute(HistoryBack, 10).ReadRequest!;
        backReq.Path.Should().Be(visitPath);

        var deleteScope = new RefreshScope(new OperationRefreshPlan([@"C:\"], DeletedPath: deletedPath));
        nav.Active.PrepareSilentRefresh(deleteScope, _ => { });
        backReq.Complete(new([new("stale.txt", false)])).Should().BeTrue();

        if (shouldInvalidate)
        {
            nav.Active.Path.Should().Be(nextPath);
            nav.Active.OpenError.Should().Be(DirectoryReadError.ReadFailed);
            nav.Execute(HistoryBack, 10).ReadRequest.Should().BeNull();
        }
        else
        {
            nav.Active.Path.Should().Be(visitPath);
            nav.Active.OpenError.Should().BeNull();
        }
    }

    [Fact]
    public void History_RenameOfLeavingFolderOrSharedAncestorDuringReadUpdatesHistory()
    {
        // 1. Renaming leaving folder B -> NewB while Back to A is pending updates forward entry to NewB.
        var nav = new DirectoryNavigation(RootA);
        nav.InitialRead.Complete(new([new("B", true)]));
        nav.Execute(Open, 10).ReadRequest!.Complete(new([new("b.txt", false)]));
        var backA = nav.Execute(HistoryBack, 10).ReadRequest!;
        var renameB = new RefreshScope(new OperationRefreshPlan([RootA], RenamedPath: new PathRename(RootB, @"C:\A\NewB")));
        nav.Active.PrepareSilentRefresh(renameB, _ => { });
        backA.Complete(new([new("NewB", true)])).Should().BeTrue();
        nav.Active.Path.Should().Be(RootA);
        nav.Execute(HistoryForward, 10).ReadRequest!.Path.Should().Be(@"C:\A\NewB");

        // 2. Renaming shared ancestor C:\P -> C:\P2 while moving from C:\P\B to C:\P\A updates leaving entry to C:\P2\B.
        var navShared = new DirectoryNavigation(@"C:\P\B");
        navShared.InitialRead.Complete(new([new("b.txt", false)]));
        var openA = navShared.Active.OpenPath(@"C:\P\A");
        var renameParent = new RefreshScope(new OperationRefreshPlan([@"C:\"], RenamedPath: new PathRename(@"C:\P", @"C:\P2")));
        var redirectedA = navShared.Active.PrepareSilentRefresh(renameParent, _ => { }).Should().ContainSingle().Subject;
        redirectedA.Path.Should().Be(@"C:\P2\A");
        redirectedA.Complete(new([new("a.txt", false)])).Should().BeTrue();
        navShared.Active.Path.Should().Be(@"C:\P2\A");
        navShared.Execute(HistoryBack, 10).ReadRequest!.Path.Should().Be(@"C:\P2\B");
    }

    [Fact]
    public async Task History_RefreshAfterStartupErrorCreatesAnchorAndNormalRefreshPreservesForward()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.Ordinal)
        {
            [RootA] = new([new("B", true)]),
            [RootB] = new([new("C", true)]),
            [RootC] = new([new("c.txt", false)])
        };
        var failA = true;
        var posted = new Queue<Action>();
        using var session = new NavigationSession(RootA, (path, _) =>
            failA && path == RootA ? DirectoryListing.Failure(DirectoryReadError.AccessDenied) : fs[path]);
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        session.Left.ReadError.Should().Be(DirectoryReadError.AccessDenied);
        failA = false;
        await session.RefreshPaneAsync(session.Left);
        Drain(posted);
        session.Left.ReadError.Should().BeNull();
        await session.ExecuteAsync(Down); // select child B after recovery from [..]

        await session.ExecuteAsync(Open); // A -> B
        Drain(posted);
        session.Left.Path.Should().Be(RootB);
        await session.ExecuteAsync(Open); // B -> C
        Drain(posted);
        session.Left.Path.Should().Be(RootC);

        // Back goes C -> B, refresh on B preserves Forward to C, Back again reaches A!
        await session.ExecuteAsync(HistoryBack);
        Drain(posted);
        session.Left.Path.Should().Be(RootB);
        await session.RefreshPaneAsync(session.Left);
        Drain(posted);
        await session.ExecuteAsync(HistoryForward);
        Drain(posted);
        session.Left.Path.Should().Be(RootC);

        await session.ExecuteAsync(HistoryBack);
        Drain(posted);
        await session.ExecuteAsync(HistoryBack);
        Drain(posted);
        session.Left.Path.Should().Be(RootA);
    }

    [Fact]
    public async Task History_QueuedResortAfterCloseTabOrDriveChangeDoesNotMutateHistory()
    {
        var listA = new DirectoryListing([
            new("alpha.txt", false, SizeBytes: 10),
            new("mid.txt", false, SizeBytes: 50),
            new("zeta.txt", false, SizeBytes: 30)
        ]);
        var listB = new DirectoryListing([new("b.txt", false)]);
        var listD = new DirectoryListing([new("d.txt", false)]);
        var posted = new ConcurrentQueue<Action>();
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [RootA] = listA,
            [RootB] = listB,
            [@"D:\"] = listD
        };
        var drives = new DriveListing([new('C', @"C:\"), new('D', @"D:\")]);

        // 1. Control case without cancellation: re-sort resolves selected item at new sorted index.
        using (var control = new NavigationSession(RootA, (path, _) => fs[path], probe: (_, _) => new(PathTarget.Directory)))
        {
            control.Resize(10);
            await control.StartAsync(posted.Enqueue, () => { });
            Drain(posted);
            await control.ExecuteAsync(Down); // mid.txt (index 1 under Name Asc)
            using (var go = control.TryBeginGoToPath()!)
            {
                await go.SubmitAsync(RootB, err => err.Should().BeNull());
                Drain(posted);
            }
            var backTask = control.ExecuteAsync(HistoryBack);
            // Queue finished read, then change sort to Size Desc before applying read!
            while (posted.IsEmpty)
                await Task.Delay(5);
            await backTask;
            await control.ExecuteAsync(SortBySize);
            // Drain queued read (schedules re-sort) and then re-sort result.
            Drain(posted);
            await Task.Delay(50);
            Drain(posted);
            control.Left.Path.Should().Be(RootA);
            control.Left.SelectedEntry!.Value.Entry.Name.Should().Be("mid.txt");
            control.Left.Cursor.Should().Be(0); // Largest file (50 bytes) is index 0 under Size Desc!
        }

        // 2. Close tab with sibling open after re-sort is queued -> closed tab's history result is discarded.
        using (var session = new NavigationSession(RootA, (path, _) => fs[path], readDrives: _ => drives, probe: (_, _) => new(PathTarget.Directory)))
        {
            session.Resize(10);
            await session.StartAsync(posted.Enqueue, () => { });
            Drain(posted);
            await session.ExecuteAsync(PinTab); // Tab 1 at A
            using (var go = session.TryBeginGoToPath()!)
            {
                await go.SubmitAsync(RootB, err => err.Should().BeNull());
                Drain(posted);
            }
            await session.ExecuteAsync(PinTab); // Tab 2 at B
            Drain(posted);
            await session.ExecuteAsync(PreviousTab); // Back on Tab 1 (currently B)
            var backTask = session.ExecuteAsync(HistoryBack);
            await backTask;
            await session.ExecuteAsync(SortBySize);
            // Close Tab 1 while its HistoryBack read/re-sort is still queued; Tab 2 stays active on B.
            await session.ExecuteAsync(CloseTab);
            Drain(posted);
            session.Left.Path.Should().Be(RootB);
            await session.ExecuteAsync(HistoryBack);
            posted.Should().BeEmpty();
        }

        // 3. Open drive while HistoryBack re-sort is queued -> drive wins and stale re-sort is discarded.
        using (var session = new NavigationSession(RootA, (path, _) => fs[path], readDrives: _ => drives, probe: (_, _) => new(PathTarget.Directory)))
        {
            session.Resize(10);
            await session.StartAsync(posted.Enqueue, () => { });
            while (!session.DriveBar.HasLoaded)
            {
                if (posted.TryDequeue(out var a)) a();
                else await Task.Delay(5);
            }
            Drain(posted);
            using (var go = session.TryBeginGoToPath()!)
            {
                await go.SubmitAsync(RootB, err => err.Should().BeNull());
                Drain(posted);
            }
            await session.ExecuteAsync(HistoryBack);
            await session.ExecuteAsync(SortBySize);
            await session.BeginDriveSelectionAsync(PaneSide.Left);
            Drain(posted);
            await session.ConfirmDriveLetterAsync('D');
            Drain(posted);
            session.Left.Path.Should().Be(@"D:\");
            await session.ExecuteAsync(HistoryBack);
            Drain(posted);
            session.Left.Path.Should().Be(RootB);
        }
    }

    [Fact]
    public async Task History_UnchangedLongListRestoresExactTopInBothDirections()
    {
        var entries = Enumerable.Range(0, 50)
            .Select(i => new DirectoryEntry($"item-{i:00}.txt", false))
            .ToArray();
        var otherEntries = Enumerable.Range(0, 50)
            .Select(i => new DirectoryEntry($"other-{i:00}.txt", false))
            .ToArray();
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.Ordinal)
        {
            [RootA] = new([.. entries]),
            [RootB] = new([.. otherEntries])
        };
        var posted = new Queue<Action>();
        using var session = new NavigationSession(RootA, (path, _) => fs[path], probe: (_, _) => new(PathTarget.Directory));
        session.Resize(6); // [..] + 5 visible entries
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        // Position in A at item-25 with an exact non-boundary Top.
        for (var i = 0; i <= 25; i++)
            await session.ExecuteAsync(Down);
        await session.ExecuteAsync(Up); // scroll stays pinned while moving inside viewport
        var expectedACursor = session.Left.Cursor;
        var expectedATop = session.Left.Top;
        expectedATop.Should().BePositive();

        using (var go = session.TryBeginGoToPath()!)
        {
            await go.SubmitAsync(RootB, err => err.Should().BeNull());
            Drain(posted);
        }

        // Position in B at other-30 with an exact non-boundary Top.
        for (var i = 0; i <= 30; i++)
            await session.ExecuteAsync(Down);
        await session.ExecuteAsync(Up);
        await session.ExecuteAsync(Up);
        var expectedBCursor = session.Left.Cursor;
        var expectedBTop = session.Left.Top;
        expectedBTop.Should().BePositive();

        await session.ExecuteAsync(HistoryBack);
        Drain(posted);
        session.Left.Cursor.Should().Be(expectedACursor);
        session.Left.Top.Should().Be(expectedATop);

        await session.ExecuteAsync(HistoryForward);
        Drain(posted);
        session.Left.Cursor.Should().Be(expectedBCursor);
        session.Left.Top.Should().Be(expectedBTop);
    }

    private static int CountBackSteps(FolderHistory history)
    {
        var steps = 0;
        var fromId = history.CurrentVisitId;
        while (history.TryStep(-1, fromId, out var nextId, out _))
        {
            steps++;
            fromId = nextId;
        }
        return steps;
    }

    private static void Drain(ConcurrentQueue<Action> posted)
    {
        while (posted.TryDequeue(out var action))
            action();
    }

    private static void Drain(Queue<Action> posted)
    {
        while (posted.Count > 0)
            posted.Dequeue()();
    }

    private sealed class FakeFileLauncher : IFileLauncher
    {
        public List<string> Calls { get; } = [];

        public FileLaunchResult Open(string fullPath)
        {
            Calls.Add(fullPath);
            return FileLaunchResult.Success;
        }
    }
}
