using System.Text;
using System.Text.Json;
using FluentAssertions;
using Paelyx.Twyx.Application.Favorites;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.FileSystem.Favorites;
using Paelyx.Twyx.FileSystem.Navigation;
using Paelyx.Twyx.Host.Settings;
using Paelyx.Twyx.IntegrationTests.Infrastructure;
using Xunit;

namespace Paelyx.Twyx.IntegrationTests.Favorites;

public class FavoritesIntegrationTests
{
    [Fact]
    public void Store_MissingFileDoesNotCreateAndRoundTripsAcrossRestartWithoutTouchingDiskFolders()
    {
        using var temp = new TempTestDirectory();
        var configDir = Path.Combine(temp.RootPath, "config");
        var favoritesPath = Path.Combine(configDir, JsonFavoritesStore.DefaultFileName);
        var folderA = Directory.CreateDirectory(Path.Combine(temp.RootPath, "a", "temp")).FullName;
        var folderB = Directory.CreateDirectory(Path.Combine(temp.RootPath, "b", "temp")).FullName;
        var notePath = Path.Combine(folderA, "note.txt");
        File.WriteAllText(notePath, "keep me");

        var firstStore = new JsonFavoritesStore(favoritesPath);
        var initialLoad = firstStore.Load();
        initialLoad.Error.Should().BeNull();
        initialLoad.Favorites.Should().BeEmpty();
        File.Exists(favoritesPath).Should().BeFalse();

        // Add two folders sharing the same default name, rename first to Cyrillic with colon, then remove second.
        var list = FavoriteListState.Add([], folderA).Favorites;
        list = FavoriteListState.Add(list, folderB).Favorites;
        list = FavoriteListState.Rename(list, folderA, "Проект: Временные файлы").Favorites;
        var saveInitial = firstStore.Save(list, initialLoad.Version);
        saveInitial.Succeeded.Should().BeTrue();

        // Verify JSON schema on disk.
        using (var doc = JsonDocument.Parse(File.ReadAllText(favoritesPath, Encoding.UTF8)))
        {
            doc.RootElement.GetProperty("schemaVersion").GetInt32().Should().Be(1);
            var arr = doc.RootElement.GetProperty("favorites");
            arr.GetArrayLength().Should().Be(2);
            arr[0].GetProperty("name").GetString().Should().Be("Проект: Временные файлы");
            arr[0].GetProperty("path").GetString().Should().Be(folderA);
            arr[1].GetProperty("name").GetString().Should().Be("temp");
            arr[1].GetProperty("path").GetString().Should().Be(folderB);
        }

        // Simulate restart with a brand new store instance.
        var restartedStore = new JsonFavoritesStore(favoritesPath);
        var reloaded = restartedStore.Load();
        reloaded.Error.Should().BeNull();
        reloaded.Favorites.Should().Equal(
            new Favorite("Проект: Временные файлы", folderA),
            new Favorite("temp", folderB));

        var afterRemove = FavoriteListState.Remove(reloaded.Favorites!, folderA);
        restartedStore.Save(afterRemove.Favorites, reloaded.Version).Succeeded.Should().BeTrue();

        // Original folders and files remain completely intact.
        Directory.Exists(folderA).Should().BeTrue();
        Directory.Exists(folderB).Should().BeTrue();
        File.ReadAllText(notePath).Should().Be("keep me");
    }

    [Fact]
    public void ConfigResolution_FollowsPrecedenceSurvivesBrokenSettingsAndResetLeavesFavoritesUntouched()
    {
        using var temp = new TempTestDirectory();
        var appDir = Directory.CreateDirectory(Path.Combine(temp.RootPath, "app")).FullName;
        var overrideDir = Directory.CreateDirectory(Path.Combine(temp.RootPath, "override")).FullName;
        var appDataDir = Directory.CreateDirectory(Path.Combine(temp.RootPath, "appdata")).FullName;

        // 1. Portable marker takes precedence over invalid TWYX_CONFIG_DIR.
        File.WriteAllText(Path.Combine(appDir, "portable"), "");
        File.WriteAllText(Path.Combine(appDir, "settings.json"), "{ broken settings");
        var portableEnv = SettingsPathEnvironment.ForTest(appDir, "relative\\bad", appDataDir);
        var portableLoaded = SettingsLoader.LoadWithConfigDirectory(portableEnv);
        portableLoaded.ConfigDirectory.Should().Be(appDir);
        portableLoaded.PathError.Should().BeNull();
        portableLoaded.Settings.Warning.Should().NotBeNull();

        // Even with broken settings.json, favorites.json beside it works normally.
        var portableFavPath = Path.Combine(appDir, JsonFavoritesStore.DefaultFileName);
        var favStore = new JsonFavoritesStore(portableFavPath);
        favStore.Save([new Favorite("Portable", appDir)], expectedVersion: null).Succeeded.Should().BeTrue();
        var favBytesBefore = File.ReadAllBytes(portableFavPath);

        // --reset-keybindings must not open or modify favorites.json.
        File.WriteAllText(Path.Combine(appDir, "settings.json"), """{ "schemaVersion": 1, "keybindings": { "copy": "F9" } }""");
        var reset = KeybindingsResetter.Reset(portableEnv);
        reset.Succeeded.Should().BeTrue();
        File.ReadAllBytes(portableFavPath).Should().Equal(favBytesBefore);

        // 2. Without portable marker, TWYX_CONFIG_DIR selects override directory.
        File.Delete(Path.Combine(appDir, "portable"));
        var overrideEnv = SettingsPathEnvironment.ForTest(appDir, overrideDir, appDataDir);
        SettingsLoader.LoadWithConfigDirectory(overrideEnv).ConfigDirectory.Should().Be(overrideDir);

        // 3. Without marker or override, %APPDATA%\Paelyx\Twyx is used.
        var profileEnv = SettingsPathEnvironment.ForTest(appDir, null, appDataDir);
        SettingsLoader.LoadWithConfigDirectory(profileEnv).ConfigDirectory
            .Should().Be(Path.Combine(appDataDir, "Paelyx", "Twyx"));

        // 4. Invalid TWYX_CONFIG_DIR yields PathError without falling back to profile.
        var badEnv = SettingsPathEnvironment.ForTest(appDir, "relative\\path", appDataDir);
        var badLoaded = SettingsLoader.LoadWithConfigDirectory(badEnv);
        badLoaded.ConfigDirectory.Should().BeNull();
        badLoaded.PathError.Should().Contain("TWYX_CONFIG_DIR");
        new UnavailableFavoritesStore(badLoaded.PathError!).Load().Error.Should().Be(FavoriteError.PathResolutionFailed);
    }

    [Theory]
    [InlineData("{ broken json", FavoriteError.CorruptData)]
    [InlineData("""{ "schemaVersion": 2, "favorites": [] }""", FavoriteError.UnsupportedSchemaVersion)]
    [InlineData("""{ "schemaVersion": 1, "favorites": [], "favorites": [] }""", FavoriteError.CorruptData)]
    [InlineData("""{ "schemaVersion": 1, "favorites": [{ "name": "   ", "path": "C:\\temp" }] }""", FavoriteError.CorruptData)]
    [InlineData("""{ "schemaVersion": 1, "favorites": [{ "name": "ok", "path": "relative\\path" }] }""", FavoriteError.CorruptData)]
    public void Store_RejectsCorruptOrUnsupportedFileAndPreservesOriginalBytes(string json, FavoriteError expectedError)
    {
        using var temp = new TempTestDirectory();
        var path = Path.Combine(temp.RootPath, JsonFavoritesStore.DefaultFileName);
        var originalBytes = Encoding.UTF8.GetBytes(json);
        File.WriteAllBytes(path, originalBytes);

        var store = new JsonFavoritesStore(path);
        var result = store.Load();

        result.Error.Should().Be(expectedError);
        result.Favorites.Should().BeNull();
        File.ReadAllBytes(path).Should().Equal(originalBytes);
        Directory.GetFiles(temp.RootPath).Should().Equal(path);
    }

    [Fact]
    public void Store_InvalidUtf8AndReplaceFailurePreserveOriginalFileAndCleanTemp()
    {
        using var temp = new TempTestDirectory();
        var path = Path.Combine(temp.RootPath, JsonFavoritesStore.DefaultFileName);
        byte[] badUtf8 = [0x7B, 0xFF, 0xFE, 0x7D];
        File.WriteAllBytes(path, badUtf8);

        var invalidResult = new JsonFavoritesStore(path).Load();
        invalidResult.Error.Should().Be(FavoriteError.CorruptData);
        File.ReadAllBytes(path).Should().Equal(badUtf8);

        var validStore = new JsonFavoritesStore(path);
        var original = new[] { new Favorite("Initial", temp.RootPath) };
        var saved = validStore.Save(original, expectedVersion: null);
        saved.Succeeded.Should().BeTrue();
        var validBytes = File.ReadAllBytes(path);

        var failingStore = new JsonFavoritesStore(
            path,
            replaceExistingFile: (_, _) => throw new IOException("Simulated replace failure"));
        var saveResult = failingStore.Save([new Favorite("Updated", temp.RootPath)], saved.Version);
        saveResult.Succeeded.Should().BeFalse();
        saveResult.Error.Should().Be(FavoriteError.IoError);
        File.ReadAllBytes(path).Should().Equal(validBytes);
        Directory.GetFiles(temp.RootPath).Should().BeEquivalentTo(path, path + ".lock");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Save_OverlappingWritesViaRegularAndExtendedPathsPreventLostUpdates(bool extendedFirst)
    {
        using var temp = new TempTestDirectory();
        var regularPath = Path.Combine(temp.RootPath, JsonFavoritesStore.DefaultFileName);
        var extendedPath = @"\\?\" + Path.GetFullPath(regularPath);
        var pathA = extendedFirst ? extendedPath : regularPath;
        var pathB = extendedFirst ? regularPath : extendedPath;

        var folder = Directory.CreateDirectory(Path.Combine(temp.RootPath, "work")).FullName;
        var seed = new JsonFavoritesStore(regularPath).Save([new Favorite("Initial", folder)], expectedVersion: null);
        seed.Succeeded.Should().BeTrue();

        var enteredReplace = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blockedWriter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseReplace = new ManualResetEventSlim();
        var storeA = new JsonFavoritesStore(
            pathA,
            replaceExistingFile: (src, dst) =>
            {
                enteredReplace.SetResult();
                if (!releaseReplace.Wait(TimeSpan.FromSeconds(10)))
                    throw new TimeoutException("Timed out waiting to release the first writer.");
                File.Replace(src, dst, destinationBackupFileName: null, ignoreMetadataErrors: true);
            });
        var storeB = CreateStoreObservingLockContention(pathB, blockedWriter);

        var loadedA = storeA.Load();
        var loadedB = storeB.Load();
        loadedA.Version.Should().Be(loadedB.Version);

        var taskA = Task.Run(() => storeA.Save([new Favorite("RenameA", folder)], loadedA.Version));
        var taskB = Task.Run(async () =>
        {
            await enteredReplace.Task.WaitAsync(TimeSpan.FromSeconds(5));
            return storeB.Save([new Favorite("RenameB", folder)], loadedB.Version);
        });
        try
        {
            // B must actually encounter A's exclusive lock through the alternate spelling.
            await blockedWriter.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            releaseReplace.Set();
            await Task.WhenAll(taskA, taskB);
        }

        var resultA = await taskA;
        var resultB = await taskB;

        resultA.Succeeded.Should().BeTrue();
        resultB.Succeeded.Should().BeFalse();
        resultB.Error.Should().Be(FavoriteError.Conflict);
        new JsonFavoritesStore(regularPath).Load().Favorites.Should().Equal(new Favorite("RenameA", folder));
    }

    [Fact]
    public async Task Runner_CancelsActiveAndQueuedLoadsWhileLockRemainsHeld()
    {
        using var temp = new TempTestDirectory();
        var path = Path.Combine(temp.RootPath, JsonFavoritesStore.DefaultFileName);
        using var held = File.Open(path + ".lock", FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        using var first = new CancellationTokenSource();
        using var second = new CancellationTokenSource();
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = CreateStoreObservingLockContention(path, blocked);
        var callbacks = 0;
        Task worker = Task.CompletedTask;
        using var runner = new FavoritesRunner(store, action => action(), work => worker = Task.Run(work));

        runner.EnqueueLoad(_ => callbacks++, first.Token).Should().BeTrue();
        await blocked.Task.WaitAsync(TimeSpan.FromSeconds(5));
        runner.EnqueueLoad(_ => callbacks++, second.Token).Should().BeTrue();
        second.Cancel();
        first.Cancel();

        // The worker must finish before the lock timeout, without relying on runner disposal.
        await worker.WaitAsync(TimeSpan.FromSeconds(2));
        callbacks.Should().Be(0);
    }

    [Fact]
    public async Task Runners_AddRevalidatesStaleCacheAfterExternalDeleteAndPreservesRealDuplicate()
    {
        using var temp = new TempTestDirectory();
        var path = Path.Combine(temp.RootPath, JsonFavoritesStore.DefaultFileName);
        var folder = Directory.CreateDirectory(Path.Combine(temp.RootPath, "work")).FullName;

        using var sessionA = new FavoritesRunner(new JsonFavoritesStore(path), a => a());
        using var sessionB = new FavoritesRunner(new JsonFavoritesStore(path), a => a());

        // Seed [folder] via A, rename to custom name, then verify duplicate preserves custom name without overwriting.
        (await RunAsync(cb => sessionA.EnqueueAdd(folder, cb))).Changed.Should().BeTrue();
        (await RunAsync(cb => sessionA.EnqueueRename(folder, "Custom", cb))).Changed.Should().BeTrue();
        var beforeDup = File.ReadAllBytes(path);
        var realDup = await RunAsync(cb => sessionA.EnqueueAdd(folder, cb));
        realDup.Error.Should().Be(FavoriteError.AlreadyExists);
        realDup.Favorites.Should().Equal(new Favorite("Custom", folder));
        File.ReadAllBytes(path).Should().Equal(beforeDup);

        // Session B deletes the entry; session A's next Add must revalidate instead of returning AlreadyExists.
        (await RunAsync(cb => sessionB.EnqueueLoad(cb))).Favorites.Should().Equal(new Favorite("Custom", folder));
        (await RunAsync(cb => sessionB.EnqueueRemove(folder, cb))).Changed.Should().BeTrue();
        new JsonFavoritesStore(path).Load().Favorites.Should().BeEmpty();

        var readded = await RunAsync(cb => sessionA.EnqueueAdd(folder, cb));
        readded.Error.Should().BeNull();
        readded.Changed.Should().BeTrue();
        readded.Favorites.Should().Equal(new Favorite("work", folder));

        // Simulate restart: the re-added entry must actually be on disk.
        var restarted = new JsonFavoritesStore(path).Load();
        restarted.Error.Should().BeNull();
        restarted.Favorites.Should().Equal(new Favorite("work", folder));
    }

    [Fact]
    public async Task Runners_ConcurrentSessionsDetectConflictsOnAddRenameAndRemoveWithoutLosingData()
    {
        using var temp = new TempTestDirectory();
        var path = Path.Combine(temp.RootPath, JsonFavoritesStore.DefaultFileName);
        var left = Directory.CreateDirectory(Path.Combine(temp.RootPath, "left")).FullName;
        var right = Directory.CreateDirectory(Path.Combine(temp.RootPath, "right")).FullName;

        using var sessionA = new FavoritesRunner(new JsonFavoritesStore(path), a => a());
        using var sessionB = new FavoritesRunner(new JsonFavoritesStore(path), a => a());

        // Both load empty file state ("absent").
        (await RunAsync(cb => sessionA.EnqueueLoad(cb))).Favorites.Should().BeEmpty();
        (await RunAsync(cb => sessionB.EnqueueLoad(cb))).Favorites.Should().BeEmpty();

        // Add + Add: session A commits, session B gets Conflict and leaves file intact.
        (await RunAsync(cb => sessionA.EnqueueAdd(left, cb))).Changed.Should().BeTrue();
        var addConflict = await RunAsync(cb => sessionB.EnqueueAdd(right, cb));
        addConflict.Error.Should().Be(FavoriteError.Conflict);
        new JsonFavoritesStore(path).Load().Favorites.Should().Equal(new Favorite("left", left));

        // After reload, session B sees "left" and adds "right" cleanly.
        (await RunAsync(cb => sessionB.EnqueueLoad(cb))).Favorites.Should().Equal(new Favorite("left", left));
        (await RunAsync(cb => sessionB.EnqueueAdd(right, cb))).Changed.Should().BeTrue();

        // Rename + Rename: both load [left, right], A renames left, B gets Conflict.
        (await RunAsync(cb => sessionA.EnqueueLoad(cb))).Favorites.Should().HaveCount(2);
        (await RunAsync(cb => sessionB.EnqueueLoad(cb))).Favorites.Should().HaveCount(2);
        (await RunAsync(cb => sessionA.EnqueueRename(left, "LeftRenamed", cb))).Changed.Should().BeTrue();
        var renameConflict = await RunAsync(cb => sessionB.EnqueueRename(left, "StaleRename", cb));
        renameConflict.Error.Should().Be(FavoriteError.Conflict);
        new JsonFavoritesStore(path).Load().Favorites.Should().Equal(
            new Favorite("LeftRenamed", left),
            new Favorite("right", right));

        // Remove + stale Rename: A deletes "right", B must not resurrect it.
        (await RunAsync(cb => sessionB.EnqueueLoad(cb))).Favorites.Should().HaveCount(2);
        (await RunAsync(cb => sessionA.EnqueueRemove(right, cb))).Changed.Should().BeTrue();
        var resurrectAttempt = await RunAsync(cb => sessionB.EnqueueRename(right, "Resurrected", cb));
        resurrectAttempt.Error.Should().Be(FavoriteError.Conflict);
        new JsonFavoritesStore(path).Load().Favorites.Should().Equal(new Favorite("LeftRenamed", left));
    }

    [Fact]
    public void Store_AddingDirectoryWithLineSeparatorKeepsListReadableAcrossRestart()
    {
        using var temp = new TempTestDirectory();
        var path = Path.Combine(temp.RootPath, JsonFavoritesStore.DefaultFileName);
        var existingDir = Directory.CreateDirectory(Path.Combine(temp.RootPath, "existing")).FullName;
        var unicodeDir = Directory.CreateDirectory(Path.Combine(temp.RootPath, "foo\u2028bar")).FullName;

        var store = new JsonFavoritesStore(path);
        var initial = store.Load();
        var list = FavoriteListState.Add([], existingDir).Favorites;
        var added = FavoriteListState.Add(list, unicodeDir);
        added.Changed.Should().BeTrue();
        added.Error.Should().BeNull();
        added.Favorites.Should().Equal(new Favorite("existing", existingDir), new Favorite("foo bar", unicodeDir));
        store.Save(added.Favorites, initial.Version).Succeeded.Should().BeTrue();

        var reloaded = new JsonFavoritesStore(path).Load();
        reloaded.Error.Should().BeNull();
        reloaded.Favorites.Should().Equal(
            new Favorite("existing", existingDir),
            new Favorite("foo bar", unicodeDir));
    }

    [Fact]
    public void Store_RejectsDuplicateEquivalentPathsPreservingBytesAndAllowsDuplicateNames()
    {
        using var temp = new TempTestDirectory();
        var path = Path.Combine(temp.RootPath, JsonFavoritesStore.DefaultFileName);
        const string duplicateJson = """
            {
              "schemaVersion": 1,
              "favorites": [
                { "name": "First", "path": "C:\\work" },
                { "name": "Second", "path": "c:/Work/" }
              ]
            }
            """;
        var originalBytes = Encoding.UTF8.GetBytes(duplicateJson);
        File.WriteAllBytes(path, originalBytes);

        var dupResult = new JsonFavoritesStore(path).Load();
        dupResult.Error.Should().Be(FavoriteError.CorruptData);
        dupResult.Detail.Should().ContainAll("1", "2");
        File.ReadAllBytes(path).Should().Equal(originalBytes);

        const string duplicateNamesJson = """
            {
              "schemaVersion": 1,
              "favorites": [
                { "name": "temp", "path": "C:\\work" },
                { "name": "temp", "path": "D:\\work" }
              ]
            }
            """;
        File.WriteAllText(path, duplicateNamesJson, Encoding.UTF8);
        var okResult = new JsonFavoritesStore(path).Load();
        okResult.Error.Should().BeNull();
        okResult.Favorites.Should().Equal(
            new Favorite("temp", @"C:\work"),
            new Favorite("temp", @"D:\work"));
    }

    private static JsonFavoritesStore CreateStoreObservingLockContention(string path, TaskCompletionSource blocked)
    {
        const int sharingViolation = unchecked((int)0x80070020);
        return new JsonFavoritesStore(path, openLockFile: (lockPath, mode, access, share) =>
        {
            try
            {
                return File.Open(lockPath, mode, access, share);
            }
            catch (IOException ex) when (ex.HResult == sharingViolation)
            {
                blocked.TrySetResult();
                throw;
            }
        });
    }

    private static async Task<FavoriteMutationOutcome> RunAsync(Func<Action<FavoriteMutationOutcome>, bool> enqueue)
    {
        var tcs = new TaskCompletionSource<FavoriteMutationOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        enqueue(tcs.SetResult).Should().BeTrue();
        return await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task SubmitDirectory_WithRealFileSystemOpensFolderAndRejectsFileAndMissingPath()
    {
        using var temp = new TempTestDirectory();
        var start = Directory.CreateDirectory(Path.Combine(temp.RootPath, "start")).FullName;
        var targetDir = Directory.CreateDirectory(Path.Combine(temp.RootPath, "target")).FullName;
        File.WriteAllText(Path.Combine(targetDir, "hello.txt"), "data");
        var filePath = Path.Combine(temp.RootPath, "not-a-dir.txt");
        File.WriteAllText(filePath, "data");
        var missingPath = Path.Combine(temp.RootPath, "missing");

        using var session = new NavigationSession(start, DirectoryReader.Read, probe: DirectoryReader.Probe);
        await session.StartAsync(action => action(), () => { });
        using var navigation = session.TryBeginGoToPath()!;

        PathNavigationError? fileErr = null;
        await navigation.SubmitDirectoryAsync(filePath, e => fileErr = e);
        fileErr.Should().Be(PathNavigationError.NotADirectory);
        session.Active.Path.Should().Be(start);

        PathNavigationError? missingErr = null;
        await navigation.SubmitDirectoryAsync(missingPath, e => missingErr = e);
        missingErr.Should().Be(PathNavigationError.NotFound);
        session.Active.Path.Should().Be(start);

        PathNavigationError? okErr = null;
        await navigation.SubmitDirectoryAsync(targetDir, e => okErr = e);
        okErr.Should().BeNull();
        session.Active.Path.Should().Be(targetDir);
        session.Active.SelectedEntry!.Value.Entry.Name.Should().Be("hello.txt");
    }
}
