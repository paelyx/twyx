using System.Collections.Concurrent;
using System.Collections.Immutable;
using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Navigation.Loading;
using Xunit;

namespace Paelyx.Twyx.Host.Tests.Application.Navigation;

public class EntryClipboardCopyTests
{
    [Theory]
    [InlineData(@"C:\Мои отчёты", "Итог.v2.XLSX", false, @"C:\Мои отчёты\Итог.v2.XLSX", "Итог.v2.XLSX")]
    [InlineData(@"\\server\share", "Проект 1.0", true, @"\\server\share\Проект 1.0", "Проект 1.0")]
    [InlineData(@"C:\Work", "README", false, @"C:\Work\README", "README")]
    [InlineData(@"C:\Work", ".gitignore", false, @"C:\Work\.gitignore", ".gitignore")]
    public async Task CaptureTarget_ReturnsExactPathOrNameInBothPanesWithoutMutatingState(
        string root,
        string entryName,
        bool isDirectory,
        string expectedFullPath,
        string expectedName)
    {
        foreach (var switchToRight in new[] { false, true })
        {
            using var session = new NavigationSession(root, (_, _) => new DirectoryListing([new(entryName, isDirectory)]));
            session.Resize(10);
            var posted = new Queue<Action>();
            await session.StartAsync(posted.Enqueue, () => { });
            while (posted.Count > 0) posted.Dequeue()();

            if (switchToRight)
                await session.ExecuteAsync(NavigationCommand.SwitchPane);

            var activeBefore = session.Active;
            var cursorBefore = activeBefore.Cursor;
            var topBefore = activeBefore.Top;
            var filterBefore = activeBefore.FilterQuery;
            var marksBefore = activeBefore.MarkCount;

            var pathRequest = EntryClipboardCopy.CaptureTarget(session, ClipboardCopyKind.FullPath);
            var nameRequest = EntryClipboardCopy.CaptureTarget(session, ClipboardCopyKind.Name);

            pathRequest.Should().Be(new ClipboardCopyRequest(ClipboardCopyKind.FullPath, expectedFullPath));
            nameRequest.Should().Be(new ClipboardCopyRequest(ClipboardCopyKind.Name, expectedName));

            session.Active.Should().BeSameAs(activeBefore);
            activeBefore.Cursor.Should().Be(cursorBefore);
            activeBefore.Top.Should().Be(topBefore);
            activeBefore.FilterQuery.Should().Be(filterBefore);
            activeBefore.MarkCount.Should().Be(marksBefore);
        }
    }

    [Fact]
    public async Task CaptureTarget_IgnoresVisibleAndHiddenMarksInBothPanes()
    {
        var tree = new Dictionary<string, ImmutableArray<DirectoryEntry>>(StringComparer.OrdinalIgnoreCase)
        {
            [@"C:\Root"] = [new("folder", true), new("alpha.txt", false), new("beta.txt", false)],
            [@"C:\Root\folder"] = [new("nested.txt", false)]
        };

        using var session = new NavigationSession(@"C:\Root", (path, _) =>
            tree.TryGetValue(path, out var entries) ? new DirectoryListing(entries) : new DirectoryListing([]));
        session.Resize(10);
        var posted = new Queue<Action>();
        await StartAndDrainAsync(session, posted);

        // Expand folder, mark nested.txt, collapse folder so it becomes a hidden mark.
        await session.ExecuteAsync(NavigationCommand.Expand);
        Drain(posted);
        await session.ExecuteAsync(NavigationCommand.Down);
        await session.ExecuteAsync(NavigationCommand.ToggleMark);
        await session.ExecuteAsync(NavigationCommand.Up);
        await session.ExecuteAsync(NavigationCommand.Collapse);
        session.Active.HiddenMarkCount.Should().Be(1);

        // Also mark alpha.txt visibly and move cursor to beta.txt.
        await session.ExecuteAsync(NavigationCommand.Down);
        await session.ExecuteAsync(NavigationCommand.ToggleMark);
        await session.ExecuteAsync(NavigationCommand.Down);
        session.Active.MarkCount.Should().Be(2);

        // Mark an item in the right pane as well.
        await session.ExecuteAsync(NavigationCommand.SwitchPane);
        await session.ExecuteAsync(NavigationCommand.ToggleMark);
        await session.ExecuteAsync(NavigationCommand.SwitchPane);

        session.Active.SelectedEntry!.Value.Entry.Name.Should().Be("beta.txt");
        EntryClipboardCopy.CaptureTarget(session, ClipboardCopyKind.FullPath)
            .Should().Be(new ClipboardCopyRequest(ClipboardCopyKind.FullPath, @"C:\Root\beta.txt"));
        EntryClipboardCopy.CaptureTarget(session, ClipboardCopyKind.Name)
            .Should().Be(new ClipboardCopyRequest(ClipboardCopyKind.Name, "beta.txt"));

        // Marks remain untouched.
        session.Left.MarkCount.Should().Be(2);
        session.Left.HiddenMarkCount.Should().Be(1);
        session.Right.MarkCount.Should().Be(1);
    }

    [Fact]
    public async Task CaptureTarget_HandlesIdenticalNamesInDifferentBranchesAndDirectFilterMatches()
    {
        var tree = new Dictionary<string, ImmutableArray<DirectoryEntry>>(StringComparer.OrdinalIgnoreCase)
        {
            [@"C:\Root"] = [new("one", true), new("two", true)],
            [@"C:\Root\one"] = [new("notes.txt", false)],
            [@"C:\Root\two"] = [new("notes.txt", false)]
        };

        using var session = new NavigationSession(@"C:\Root", (path, _) =>
            tree.TryGetValue(path, out var entries) ? new DirectoryListing(entries) : new DirectoryListing([]));
        session.Resize(20);
        var posted = new Queue<Action>();
        await StartAndDrainAsync(session, posted);

        // Expand both branches.
        await session.ExecuteAsync(NavigationCommand.Expand);
        Drain(posted);
        await session.ExecuteAsync(NavigationCommand.Down);
        await session.ExecuteAsync(NavigationCommand.Down);
        await session.ExecuteAsync(NavigationCommand.Expand);
        Drain(posted);

        // Filter to direct matches named "notes.txt".
        session.AppendFilterText("notes");
        session.Active.IsFilterActive.Should().BeTrue();

        // First match is inside "one".
        EntryClipboardCopy.CaptureTarget(session, ClipboardCopyKind.FullPath)
            .Should().Be(new ClipboardCopyRequest(ClipboardCopyKind.FullPath, @"C:\Root\one\notes.txt"));
        EntryClipboardCopy.CaptureTarget(session, ClipboardCopyKind.Name)
            .Should().Be(new ClipboardCopyRequest(ClipboardCopyKind.Name, "notes.txt"));

        // Move to second match inside "two".
        await session.ExecuteAsync(NavigationCommand.Down);
        EntryClipboardCopy.CaptureTarget(session, ClipboardCopyKind.FullPath)
            .Should().Be(new ClipboardCopyRequest(ClipboardCopyKind.FullPath, @"C:\Root\two\notes.txt"));
        EntryClipboardCopy.CaptureTarget(session, ClipboardCopyKind.Name)
            .Should().Be(new ClipboardCopyRequest(ClipboardCopyKind.Name, "notes.txt"));
    }

    [Fact]
    public async Task CaptureTarget_ReturnsNullOnParentEmptyErrorContextAndLoading()
    {
        // Parent row [..].
        using var parentSession = new NavigationSession(@"C:\Work\Sub", (_, _) => new DirectoryListing([new("doc.txt", false)]));
        parentSession.Resize(10);
        await StartAndDrainAsync(parentSession);
        await parentSession.ExecuteAsync(NavigationCommand.Home);
        parentSession.Active.IsParentSelected.Should().BeTrue();
        EntryClipboardCopy.CaptureTarget(parentSession, ClipboardCopyKind.FullPath).Should().BeNull();
        EntryClipboardCopy.CaptureTarget(parentSession, ClipboardCopyKind.Name).Should().BeNull();

        // Empty directory.
        using var emptySession = new NavigationSession(@"C:\Empty", (_, _) => new DirectoryListing([]));
        emptySession.Resize(10);
        await StartAndDrainAsync(emptySession);
        EntryClipboardCopy.CaptureTarget(emptySession, ClipboardCopyKind.FullPath).Should().BeNull();
        EntryClipboardCopy.CaptureTarget(emptySession, ClipboardCopyKind.Name).Should().BeNull();

        // Error directory.
        using var errorSession = new NavigationSession(@"C:\Denied", (_, _) => DirectoryListing.Failure(DirectoryReadError.AccessDenied));
        errorSession.Resize(10);
        await StartAndDrainAsync(errorSession);
        EntryClipboardCopy.CaptureTarget(errorSession, ClipboardCopyKind.FullPath).Should().BeNull();
        EntryClipboardCopy.CaptureTarget(errorSession, ClipboardCopyKind.Name).Should().BeNull();

        // Filter with zero matches.
        using var zeroMatchSession = new NavigationSession(@"C:\Work", (_, _) => new DirectoryListing([new("doc.txt", false)]));
        zeroMatchSession.Resize(10);
        await StartAndDrainAsync(zeroMatchSession);
        zeroMatchSession.AppendFilterText("zzz");
        EntryClipboardCopy.CaptureTarget(zeroMatchSession, ClipboardCopyKind.FullPath).Should().BeNull();
        EntryClipboardCopy.CaptureTarget(zeroMatchSession, ClipboardCopyKind.Name).Should().BeNull();

        // Context ancestor row exists in filtered projection and is never eligible.
        var branchTree = new Dictionary<string, ImmutableArray<DirectoryEntry>>(StringComparer.OrdinalIgnoreCase)
        {
            [@"C:\Root"] = [new("parent-dir", true)],
            [@"C:\Root\parent-dir"] = [new("child.txt", false)]
        };
        using var branchSession = new NavigationSession(@"C:\Root", (path, _) =>
            branchTree.TryGetValue(path, out var entries) ? new DirectoryListing(entries) : new DirectoryListing([]));
        branchSession.Resize(10);
        var branchPosted = new Queue<Action>();
        await StartAndDrainAsync(branchSession, branchPosted);
        await branchSession.ExecuteAsync(NavigationCommand.Expand);
        Drain(branchPosted);
        branchSession.AppendFilterText("child");
        branchSession.Active.IsContextEntry(0).Should().BeTrue();
        branchSession.Active.IsEntryEligible(0).Should().BeFalse();
        branchSession.Active.Cursor.Should().Be(1);
        EntryClipboardCopy.CaptureTarget(branchSession, ClipboardCopyKind.FullPath)
            .Should().Be(new ClipboardCopyRequest(ClipboardCopyKind.FullPath, @"C:\Root\parent-dir\child.txt"));

        // Loading state (before initial read completes).
        using var loadingSession = new NavigationSession(@"C:\Loading", (_, _) => new DirectoryListing([new("doc.txt", false)]));
        loadingSession.Resize(10);
        EntryClipboardCopy.CaptureTarget(loadingSession, ClipboardCopyKind.FullPath).Should().BeNull();
        EntryClipboardCopy.CaptureTarget(loadingSession, ClipboardCopyKind.Name).Should().BeNull();
    }

    [Fact]
    public async Task Runner_SerializesRapidRequestsPreservesCapturedTextAndHandlesErrors()
    {
        var writer = new FakeClipboardWriter("initial");
        var outcomes = new ConcurrentQueue<ClipboardCopyOutcome>();
        var posted = new BlockingCollection<Action>();
        var gateFirst = new ManualResetEventSlim();
        var startedFirst = new ManualResetEventSlim();
        var callCount = 0;

        writer.OnWrite = text =>
        {
            var idx = Interlocked.Increment(ref callCount);
            if (idx == 1)
            {
                startedFirst.Set();
                gateFirst.Wait(TimeSpan.FromSeconds(5));
                return ClipboardWriteResult.Success;
            }

            if (idx == 2)
                return ClipboardWriteResult.Busy;

            if (idx == 3)
                throw new InvalidOperationException("boom");

            return ClipboardWriteResult.Success;
        };

        using var runner = new ClipboardCopyRunner(writer, posted.Add, outcomes.Enqueue);

        // Enqueue four rapid requests while the first write is blocked.
        runner.Enqueue(new ClipboardCopyRequest(ClipboardCopyKind.FullPath, @"C:\First.txt")).Should().BeTrue();
        startedFirst.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();
        runner.Enqueue(new ClipboardCopyRequest(ClipboardCopyKind.Name, "Second.txt")).Should().BeTrue();
        runner.Enqueue(new ClipboardCopyRequest(ClipboardCopyKind.FullPath, @"C:\Third.txt")).Should().BeTrue();
        runner.Enqueue(new ClipboardCopyRequest(ClipboardCopyKind.Name, "Final.txt")).Should().BeTrue();

        // Release first write and drain all 4 posted completions.
        gateFirst.Set();
        for (var i = 0; i < 4; i++)
        {
            posted.TryTake(out var callback, TimeSpan.FromSeconds(5)).Should().BeTrue();
            callback!();
        }

        writer.WriteCount.Should().Be(4);
        writer.Writes.Should().Equal(@"C:\First.txt", "Second.txt", @"C:\Third.txt", "Final.txt");
        writer.CurrentText.Should().Be("Final.txt");
        outcomes.Should().Equal(
            new ClipboardCopyOutcome(ClipboardCopyKind.FullPath, ClipboardWriteResult.Success),
            new ClipboardCopyOutcome(ClipboardCopyKind.Name, ClipboardWriteResult.Busy),
            new ClipboardCopyOutcome(ClipboardCopyKind.FullPath, ClipboardWriteResult.Unavailable),
            new ClipboardCopyOutcome(ClipboardCopyKind.Name, ClipboardWriteResult.Success));
    }

    [Fact]
    public void Runner_DisposeDropsQueuedRequestsAndSuppressesLateCompletion()
    {
        var started = new ManualResetEventSlim();
        var release = new ManualResetEventSlim();
        var writer = new FakeClipboardWriter("original")
        {
            OnWrite = _ =>
            {
                started.Set();
                release.Wait(TimeSpan.FromSeconds(5));
                return ClipboardWriteResult.Success;
            }
        };
        var posted = new ConcurrentQueue<Action>();
        var completed = 0;

        var runner = new ClipboardCopyRunner(writer, posted.Enqueue, _ => completed++);
        runner.Enqueue(new ClipboardCopyRequest(ClipboardCopyKind.FullPath, @"C:\One.txt")).Should().BeTrue();
        started.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();
        runner.Enqueue(new ClipboardCopyRequest(ClipboardCopyKind.Name, "Two.txt")).Should().BeTrue();

        runner.Dispose();
        release.Set();

        // Subsequent enqueues are ignored.
        runner.Enqueue(new ClipboardCopyRequest(ClipboardCopyKind.Name, "Three.txt")).Should().BeFalse();

        // Drain anything posted (should be empty).
        while (posted.TryDequeue(out var callback))
            callback();

        completed.Should().Be(0);
        writer.WriteCount.Should().Be(1);
    }

    [Fact]
    public async Task CaptureTarget_PreservesFullUnclippedName()
    {
        var longName = "VeryLongFileName_" + new string('x', 200) + ".backup.tar.gz";
        using var session = new NavigationSession(@"C:\Work", (_, _) => new DirectoryListing([new(longName, false)]));
        session.Resize(10);
        await StartAndDrainAsync(session);

        EntryClipboardCopy.CaptureTarget(session, ClipboardCopyKind.Name)
            .Should().Be(new ClipboardCopyRequest(ClipboardCopyKind.Name, longName));
        EntryClipboardCopy.CaptureTarget(session, ClipboardCopyKind.FullPath)
            .Should().Be(new ClipboardCopyRequest(ClipboardCopyKind.FullPath, $@"C:\Work\{longName}"));
    }

    private static async Task StartAndDrainAsync(NavigationSession session, Queue<Action>? posted = null)
    {
        posted ??= new Queue<Action>();
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);
    }

    private static void Drain(Queue<Action> posted)
    {
        while (posted.Count > 0)
            posted.Dequeue()();
    }

    private sealed class FakeClipboardWriter(string initial) : IClipboardWriter
    {
        public string CurrentText { get; private set; } = initial;
        public int WriteCount { get; private set; }
        public List<string> Writes { get; } = [];
        public Func<string, ClipboardWriteResult>? OnWrite { get; set; }

        public ClipboardWriteResult WriteText(string text)
        {
            WriteCount++;
            Writes.Add(text);
            var result = OnWrite?.Invoke(text) ?? ClipboardWriteResult.Success;
            if (result == ClipboardWriteResult.Success)
                CurrentText = text;
            return result;
        }
    }
}
