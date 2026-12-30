using System.Collections.Concurrent;
using FluentAssertions;
using Paelyx.Twyx.Application.Favorites;
using Paelyx.Twyx.Application.Navigation;
using Xunit;
using static Paelyx.Twyx.Application.Navigation.NavigationCommand;

namespace Paelyx.Twyx.Host.Tests.Application.Favorites;

public class FavoritesTests
{
    private const string Root = @"C:\work";

    [Fact]
    public async Task CaptureTarget_CoversFoldersFilesBranchesFiltersParentEmptyAndIgnoresMarks()
    {
        var pending = new Queue<Action>();
        var files = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [Root] = new([new("src", true), new("empty", true), new("root.txt", false)]),
            [Root + @"\src"] = new([new("a.cs", false), new("sub", true)]),
            [Root + @"\empty"] = new([]),
            [Root + @"\src\sub"] = new([new("deep.txt", false)])
        };
        using var session = new NavigationSession(Root, (path, _) =>
            files.TryGetValue(path, out var listing) ? listing : DirectoryListing.Failure(DirectoryReadError.ReadFailed));
        session.Resize(10);
        await session.StartAsync(pending.Enqueue, () => { });
        pending.Dequeue()();

        // Mark everything to prove marks are ignored.
        await session.ExecuteAsync(MarkAll);
        session.Active.MarkCount.Should().Be(3);

        // [..] row -> active directory
        await session.ExecuteAsync(Home);
        session.Active.IsParentSelected.Should().BeTrue();
        FavoriteTargetResolver.CaptureTarget(session).Should().Be(Root);

        // Folder row (empty comes first alphabetically) -> FullPath
        await session.ExecuteAsync(Down);
        session.Active.SelectedEntry!.Value.Entry.Name.Should().Be("empty");
        FavoriteTargetResolver.CaptureTarget(session).Should().Be(Root + @"\empty");

        // Folder row (src) -> FullPath
        await session.ExecuteAsync(Down);
        session.Active.SelectedEntry!.Value.Entry.Name.Should().Be("src");
        FavoriteTargetResolver.CaptureTarget(session).Should().Be(Root + @"\src");

        // Expanded folder row -> still FullPath
        await session.ExecuteAsync(Expand);
        pending.Dequeue()();
        FavoriteTargetResolver.CaptureTarget(session).Should().Be(Root + @"\src");

        // Nested folder (sub) comes before file (a.cs) -> FullPath
        await session.ExecuteAsync(Down);
        session.Active.SelectedEntry!.Value.Entry.Name.Should().Be("sub");
        FavoriteTargetResolver.CaptureTarget(session).Should().Be(Root + @"\src\sub");

        // Nested file row (C:\work\src\a.cs) -> ParentPath (C:\work\src)
        await session.ExecuteAsync(Down);
        session.Active.SelectedEntry!.Value.Entry.Name.Should().Be("a.cs");
        FavoriteTargetResolver.CaptureTarget(session).Should().Be(Root + @"\src");
        FavoriteTargetResolver.GetDefaultName(FavoriteTargetResolver.CaptureTarget(session)!).Should().Be("src");

        // Filter direct match on file inside nested branch -> ParentPath
        session.AppendFilterText("a.c");
        session.Active.IsContextEntry(session.Active.Cursor!.Value).Should().BeFalse();
        FavoriteTargetResolver.CaptureTarget(session).Should().Be(Root + @"\src");

        // Filter with zero matches -> null
        session.AppendFilterText("zzz");
        session.Active.FilterMatchCount.Should().Be(0);
        FavoriteTargetResolver.CaptureTarget(session).Should().BeNull();

        // Clear filter and enter empty directory -> Active.Path
        session.ClearFilter();
        await session.ExecuteAsync(Home);
        await session.ExecuteAsync(Down); // empty
        await session.ExecuteAsync(Open);
        // While loading -> null
        FavoriteTargetResolver.CaptureTarget(session).Should().BeNull();
        pending.Dequeue()();
        session.Active.Path.Should().Be(Root + @"\empty");
        session.Active.EntryCount.Should().Be(0);
        FavoriteTargetResolver.CaptureTarget(session).Should().Be(Root + @"\empty");

        // Empty directory with active filter -> null (zero matches)
        session.AppendFilterText("x");
        FavoriteTargetResolver.CaptureTarget(session).Should().BeNull();
        session.ClearFilter();

        // Root file -> ParentPath (root)
        await session.ExecuteAsync(Parent);
        pending.Dequeue()();
        await session.ExecuteAsync(End);
        session.Active.SelectedEntry!.Value.Entry.Name.Should().Be("root.txt");
        FavoriteTargetResolver.CaptureTarget(session).Should().Be(Root);
    }

    [Fact]
    public async Task CaptureTarget_ReturnsNullOnRootReadErrorAndContextAncestor()
    {
        var pending = new Queue<Action>();
        using var failedRoot = new NavigationSession(@"C:\broken", (_, _) => DirectoryListing.Failure(DirectoryReadError.AccessDenied));
        await failedRoot.StartAsync(pending.Enqueue, () => { });
        pending.Dequeue()();
        FavoriteTargetResolver.CaptureTarget(failedRoot).Should().BeNull();

        var pending2 = new Queue<Action>();
        using var branchSession = new NavigationSession(Root, (path, _) => path switch
        {
            Root => new DirectoryListing([new("src", true)]),
            Root + @"\src" => new DirectoryListing([new("target.txt", false)]),
            _ => DirectoryListing.Failure(DirectoryReadError.ReadFailed)
        });
        await branchSession.StartAsync(pending2.Enqueue, () => { });
        pending2.Dequeue()();
        await branchSession.ExecuteAsync(Expand);
        pending2.Dequeue()();
        branchSession.AppendFilterText("target");
        // Row 0 is the dimmed context ancestor ("src"), which is not eligible for entry operations.
        branchSession.Active.IsContextEntry(0).Should().BeTrue();
        branchSession.Active.IsEntryEligible(0).Should().BeFalse();
        FavoriteTargetResolver.CaptureTarget(branchSession).Should().Be(Root + @"\src");
        // Moving cursor off eligible match (simulate ineligible state by verifying no match returns null).
        branchSession.AppendFilterText("!");
        branchSession.Active.IsReadyForEntryOperation.Should().BeFalse();
        FavoriteTargetResolver.CaptureTarget(branchSession).Should().BeNull();
    }

    [Theory]
    [InlineData(@"C:\", @"C:\")]
    [InlineData(@"c:/", @"C:\")]
    [InlineData(@"\\server\share\", "share")]
    [InlineData(@"\\server\share", "share")]
    [InlineData(@"C:\My Folder", "My Folder")]
    [InlineData(@"C:\build.\test ", "test ")]
    [InlineData(@"C:\.github", ".github")]
    [InlineData(@"C:\Проект\Временные файлы", "Временные файлы")]
    public void GetDefaultName_PreservesCaseSpacesDotsUnicodeAndHandlesRoots(string path, string expectedName)
    {
        FavoriteTargetResolver.TryCanonicalizePath(path, out var canonical).Should().BeTrue();
        FavoriteTargetResolver.GetDefaultName(canonical).Should().Be(expectedName);
    }

    [Fact]
    public void ListState_AllowsDuplicateNamesRejectsEquivalentPathsAndSupportsRenameAndRemoveByPath()
    {
        var initial = Array.Empty<Favorite>();

        var first = FavoriteListState.Add(initial, @"C:\temp");
        first.Changed.Should().BeTrue();
        first.Error.Should().BeNull();
        first.Favorites.Should().Equal(new Favorite("temp", @"C:\temp"));

        // Different path with the same default name is allowed without numbering.
        var second = FavoriteListState.Add(first.Favorites, @"D:\temp");
        second.Changed.Should().BeTrue();
        second.Favorites.Should().Equal(new Favorite("temp", @"C:\temp"), new Favorite("temp", @"D:\temp"));

        // Rename first entry to a custom Unicode name containing Windows-forbidden filename characters.
        var renamed = FavoriteListState.Rename(second.Favorites, @"c:/TEMP/", "Проект: сборки *?<>|\"/\\");
        renamed.Changed.Should().BeTrue();
        renamed.Error.Should().BeNull();
        renamed.Favorites[0].Should().Be(new Favorite("Проект: сборки *?<>|\"/\\", @"C:\temp"));
        renamed.Favorites[1].Should().Be(new Favorite("temp", @"D:\temp"));

        // Equivalent paths are still rejected after renaming and keep position & custom name.
        foreach (var equivalent in new[] { @"c:\TEMP", @"C:/temp/", @"C:\temp\.\nested\..", @"C:\other\..\temp\" })
        {
            var dup = FavoriteListState.Add(renamed.Favorites, equivalent);
            dup.Changed.Should().BeFalse();
            dup.Error.Should().Be(FavoriteError.AlreadyExists);
            FavoriteListState.FindIndexByPath(dup.Favorites, equivalent).Should().Be(0);
            dup.Favorites.Should().Equal(renamed.Favorites);
        }

        // Giving D:\temp the exact same custom name is allowed.
        var sameCustomName = FavoriteListState.Rename(renamed.Favorites, @"D:\temp", "Проект: сборки *?<>|\"/\\");
        sameCustomName.Changed.Should().BeTrue();
        sameCustomName.Favorites.Select(f => f.Name).Should().Equal("Проект: сборки *?<>|\"/\\", "Проект: сборки *?<>|\"/\\");

        // Confirming unchanged name requires no write.
        var unchanged = FavoriteListState.Rename(sameCustomName.Favorites, @"D:\temp", "Проект: сборки *?<>|\"/\\");
        unchanged.Changed.Should().BeFalse();
        unchanged.Error.Should().BeNull();

        // Case-only change IS a rename.
        var caseRenamed = FavoriteListState.Rename(sameCustomName.Favorites, @"D:\temp", "проект: сборки *?<>|\"/\\");
        caseRenamed.Changed.Should().BeTrue();
        caseRenamed.Favorites[1].Name.Should().Be("проект: сборки *?<>|\"/\\");

        // Remove targets only the specified path.
        var removed = FavoriteListState.Remove(caseRenamed.Favorites, @"C:\temp");
        removed.Changed.Should().BeTrue();
        removed.Favorites.Should().Equal(caseRenamed.Favorites[1]);
    }

    [Theory]
    [InlineData(@"\\server\share\", @"\\server\share")]
    [InlineData(@"//server/share/./a/..", @"\\server\share")]
    [InlineData(@"c:/", @"C:\")]
    [InlineData(@"C:\a\..", @"C:\")]
    public void ListState_TreatsEquivalentRootsAndUncPathsAsEqual(string left, string right)
    {
        var added = FavoriteListState.Add([], left);
        added.Changed.Should().BeTrue();
        FavoriteListState.FindIndexByPath(added.Favorites, right).Should().Be(0);

        var duplicate = FavoriteListState.Add(added.Favorites, right);
        duplicate.Changed.Should().BeFalse();
        duplicate.Error.Should().Be(FavoriteError.AlreadyExists);
    }

    [Theory]
    [InlineData("foo\u2028bar", "foo bar")]
    [InlineData("foo\u2029bar", "foo bar")]
    [InlineData("foo\u0085bar", "foo bar")]
    [InlineData("\u00A0", @"C:\parent\" + "\u00A0")]
    public void Add_SanitizesUnsafeDirectoryNamesIntoValidSingleLineLabelsAndPreservesPath(string segment, string expectedName)
    {
        var path = $@"C:\parent\{segment}";
        var added = FavoriteListState.Add([], path);

        added.Changed.Should().BeTrue();
        added.Error.Should().BeNull();
        added.Favorites.Should().Equal(new Favorite(expectedName, path));
        FavoriteNameValidator.Validate(added.Favorites.Single().Name).Should().BeNull();
    }

    [Theory]
    [InlineData("", FavoriteError.EmptyName)]
    [InlineData("   \t ", FavoriteError.EmptyName)]
    [InlineData("line1\nline2", FavoriteError.MultilineName)]
    [InlineData("line1\rline2", FavoriteError.MultilineName)]
    [InlineData("line1\u2028line2", FavoriteError.MultilineName)]
    [InlineData("line1\u2029line2", FavoriteError.MultilineName)]
    [InlineData("line1\u0085line2", FavoriteError.MultilineName)]
    public void NameValidator_RejectsEmptyWhitespaceAndMultilineNames(string name, FavoriteError expected)
    {
        FavoriteNameValidator.Validate(name).Should().Be(expected);
    }

    [Fact]
    public async Task Runner_SerializesAddThenLoadSkipsNoOpWritesPreservesOnErrorAndDrainsOnDispose()
    {
        var store = new FakeFavoritesStore();
        using var posted = new BlockingCollection<Action>();
        var runner = new FavoritesRunner(store, posted.Add);

        var outcomes = new List<(string Command, FavoriteMutationOutcome Result)>();
        Action<FavoriteMutationOutcome> Record(string command) => result => outcomes.Add((command, result));

        runner.EnqueueAdd(@"C:\temp", Record("Add"));
        runner.EnqueueLoad(Record("Load"));
        runner.EnqueueAdd(@"c:/TEMP/", Record("Duplicate"));
        runner.EnqueueRename(@"C:\temp", "temp", Record("Unchanged"));
        runner.EnqueueRename(@"C:\temp", "Custom", Record("Rename"));
        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
        {
            while (outcomes.Count < 5)
                posted.Take(cts.Token)();
        }

        store.LoadCalls.Should().Be(3);
        store.SaveCalls.Should().Be(2);
        outcomes.Select(o => (o.Command, o.Result.Changed, o.Result.Error)).Should().Equal(
            ("Add", true, (FavoriteError?)null),
            ("Load", false, (FavoriteError?)null),
            ("Duplicate", false, (FavoriteError?)FavoriteError.AlreadyExists),
            ("Unchanged", false, (FavoriteError?)null),
            ("Rename", true, (FavoriteError?)null));
        outcomes[1].Result.Favorites.Should().Equal(new Favorite("temp", @"C:\temp"));
        outcomes[4].Result.Favorites.Should().Equal(new Favorite("Custom", @"C:\temp"));

        // Save error preserves prior in-memory snapshot.
        store.NextSaveResult = new(FavoriteError.IoError, "Disk full");
        runner.EnqueueRename(@"C:\temp", "Lost", Record("Lost"));
        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
            posted.Take(cts.Token)();
        outcomes[^1].Result.Error.Should().Be(FavoriteError.IoError);
        outcomes[^1].Result.Favorites.Should().Equal(new Favorite("Custom", @"C:\temp"));

        // DetachUi blocks UI callbacks while Dispose waits for accepted write to finish.
        using var gate = new ManualResetEventSlim();
        using var started = new ManualResetEventSlim();
        store.NextSaveResult = new FavoriteStoreSaveResult();
        store.OnSave = () =>
        {
            started.Set();
            gate.Wait(TimeSpan.FromSeconds(5));
        };
        var detachedCallbackInvoked = false;
        runner.EnqueueAdd(@"D:\second", _ => detachedCallbackInvoked = true);
        started.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();
        runner.DetachUi();
        var disposeTask = Task.Run(runner.Dispose);
        disposeTask.IsCompleted.Should().BeFalse();
        gate.Set();
        await disposeTask.WaitAsync(TimeSpan.FromSeconds(5));
        detachedCallbackInvoked.Should().BeFalse();
        posted.Should().BeEmpty();
        store.Saved.Should().Equal(new Favorite("Custom", @"C:\temp"), new Favorite("second", @"D:\second"));
    }

    [Fact]
    public async Task Runner_FirstAddOfExistingPathReadsOnceAndKeepsCustomName()
    {
        var existing = new Favorite("Custom", @"C:\work");
        var store = new FakeFavoritesStore { Saved = [existing] };
        using var runner = new FavoritesRunner(store, action => action());
        var done = new TaskCompletionSource<FavoriteMutationOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);

        runner.EnqueueAdd(@"c:/WORK/", done.SetResult);
        var outcome = await done.Task.WaitAsync(TimeSpan.FromSeconds(5));

        outcome.Error.Should().Be(FavoriteError.AlreadyExists);
        outcome.Favorites.Should().Equal(existing);
        store.LoadCalls.Should().Be(1);
        store.SaveCalls.Should().Be(0);
    }

    [Fact]
    public async Task Runner_DisposeCancelsStandaloneLoadButDrainsQueuedAddIncludingItsOwnRead()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new FakeFavoritesStore
        {
            Saved = [new Favorite("Existing", @"C:\work")],
            OnLoad = token =>
            {
                if (!token.CanBeCanceled)
                    return;

                started.TrySetResult();
                token.WaitHandle.WaitOne(TimeSpan.FromSeconds(5));
                token.ThrowIfCancellationRequested();
            }
        };
        using var posted = new BlockingCollection<Action>();
        using var runner = new FavoritesRunner(store, posted.Add);
        runner.EnqueueLoad(_ => { }).Should().BeTrue();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        runner.EnqueueAdd(@"C:\new", _ => { }).Should().BeTrue();

        runner.DetachUi();
        await Task.Run(runner.Dispose).WaitAsync(TimeSpan.FromSeconds(2));

        posted.Should().BeEmpty();
        store.LoadCalls.Should().Be(2);
        store.SaveCalls.Should().Be(1);
        store.Saved.Should().Equal(new Favorite("Existing", @"C:\work"), new Favorite("new", @"C:\new"));
    }

    [Fact]
    public async Task Runner_CorruptLoadNeverOverwritesStoreAndAllowsRetry()
    {
        var store = new FakeFavoritesStore
        {
            NextLoadResult = new(null, FavoriteError.CorruptData, "Bad JSON")
        };
        var outcomes = new List<FavoriteMutationOutcome>();
        using var runner = new FavoritesRunner(store, action => action());

        var firstDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        runner.EnqueueAdd(@"C:\temp", outcome =>
        {
            outcomes.Add(outcome);
            firstDone.SetResult();
        });
        await firstDone.Task.WaitAsync(TimeSpan.FromSeconds(5));
        outcomes.Single().Error.Should().Be(FavoriteError.CorruptData);
        store.SaveCalls.Should().Be(0);

        // User fixes the file externally and retries via Load.
        store.NextLoadResult = null;
        var retryDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        runner.EnqueueLoad(outcome =>
        {
            outcomes.Add(outcome);
            retryDone.SetResult();
        });
        await retryDone.Task.WaitAsync(TimeSpan.FromSeconds(5));
        outcomes[^1].Error.Should().BeNull();
        outcomes[^1].Favorites.Should().BeEmpty();
    }

    [Fact]
    public async Task Runner_ConflictReturnsErrorPreservesStateAndForcesReloadOnNextOperation()
    {
        var store = new FakeFavoritesStore { Version = "v1" };
        using var runner = new FavoritesRunner(store, action => action());

        var firstDone = new TaskCompletionSource<FavoriteMutationOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        runner.EnqueueAdd(@"C:\left", firstDone.SetResult);
        var first = await firstDone.Task.WaitAsync(TimeSpan.FromSeconds(5));
        first.Changed.Should().BeTrue();
        store.LastExpectedVersion.Should().Be("v1");

        // Simulate another session modifying the store concurrently.
        store.NextSaveResult = new(FavoriteError.Conflict, "Modified elsewhere");
        store.Saved = [new Favorite("left", @"C:\left"), new Favorite("other", @"C:\other")];
        store.Version = "v3";
        var conflictDone = new TaskCompletionSource<FavoriteMutationOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        runner.EnqueueAdd(@"C:\right", conflictDone.SetResult);
        var conflict = await conflictDone.Task.WaitAsync(TimeSpan.FromSeconds(5));
        conflict.Error.Should().Be(FavoriteError.Conflict);
        conflict.Changed.Should().BeFalse();
        conflict.Favorites.Should().Equal(new Favorite("left", @"C:\left"));

        // The next mutation must pick up the external entry and its version without an explicit reload.
        store.NextSaveResult = new FavoriteStoreSaveResult();
        var renameDone = new TaskCompletionSource<FavoriteMutationOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        runner.EnqueueRename(@"C:\other", "Updated", renameDone.SetResult);
        var renamed = await renameDone.Task.WaitAsync(TimeSpan.FromSeconds(5));
        renamed.Favorites.Should().Equal(new Favorite("left", @"C:\left"), new Favorite("Updated", @"C:\other"));
        store.LastExpectedVersion.Should().Be("v3");
    }

    private sealed class FakeFavoritesStore : IFavoritesStore
    {
        public int LoadCalls { get; private set; }
        public int SaveCalls { get; private set; }
        public Favorite[] Saved { get; set; } = [];
        public string Version { get; set; } = "v0";
        public string? LastExpectedVersion { get; private set; }
        public FavoriteStoreLoadResult? NextLoadResult { get; set; }
        public FavoriteStoreSaveResult NextSaveResult { get; set; } = new();
        public Action<CancellationToken>? OnLoad { get; set; }
        public Action? OnSave { get; set; }

        public FavoriteStoreLoadResult Load(CancellationToken cancellationToken = default)
        {
            LoadCalls++;
            OnLoad?.Invoke(cancellationToken);
            return NextLoadResult ?? new(Saved, null, Version: Version);
        }

        public FavoriteStoreSaveResult Save(IReadOnlyList<Favorite> favorites, string? expectedVersion)
        {
            SaveCalls++;
            LastExpectedVersion = expectedVersion;
            OnSave?.Invoke();
            if (!NextSaveResult.Succeeded)
                return NextSaveResult;

            Saved = [.. favorites];
            Version = $"v{SaveCalls}";
            return new(Version: Version);
        }
    }
}
